using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// A full-screen IMGUI viewer of the game's 3D room and prop bundles.
    ///
    /// The 3D scenery is not in the <c>room_*</c> bundles the name suggests --
    /// those are Spine furniture, icons and thumbnails, and the master's 95
    /// <c>room_set_data</c> rows are 2D furniture collections, not bundles. The
    /// geometry ships as <c>sector3d_location_*</c> (the seven room shells) and
    /// <c>sector3d_furniture_*</c> (the props). A location is split over several
    /// prefabs -- the room, its ground and sky, glass, moving parts -- so every
    /// top-level <c>pf_</c> object is instantiated; the <c>md_</c> twins and the
    /// <c>_reflection</c> copies are duplicates and are skipped, and so are the
    /// particle prefabs, whose shader does not load here.
    /// <c>room_common_set_object_parts*</c> holds one material and one texture
    /// and no geometry at all; it is listed so the set parts can be inspected,
    /// and reports that it has nothing to draw.
    ///
    /// The viewer owns a camera, a light and a 1024x768 RenderTexture on layer
    /// 30, so the main viewer's camera is never touched. Materials are rebuilt
    /// with <see cref="CharacterBuilder.NewMaterial"/>, keeping each source
    /// material's own <c>_MainTex</c> when it has one (the room materials are
    /// ETC2, which <see cref="BundleHost.Textures"/> does not decode, so the
    /// bundle's own Texture2D assets are used). The bundle opened for the
    /// current room is unloaded when the next room is opened; bundles belonging
    /// to the rest of the viewer are left alone
    /// (<see cref="BundleHost.UnloadAll"/> is never called).
    ///
    ///     room.Tick();   // orbit, zoom, keys -- only while Visible
    ///     room.Draw();   // IMGUI, from OnGUI
    /// </summary>
    public sealed class RoomViewer : IDisposable
    {
        const int Layer = 30;
        const int Width = 1024;
        const int Height = 768;
        const float Margin = 10f;
        const float HeaderHeight = 36f;
        const float FooterHeight = 28f;
        const float ListWidth = 268f;
        const float RowHeight = 18f;

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly List<string> _rooms = new List<string>();
        readonly List<GameObject> _instances = new List<GameObject>();
        readonly List<Material> _materials = new List<Material>();

        string _status = "rooms: not loaded";
        string _bundle;
        int _selected = -1;
        bool _visible;
        bool _disposed;

        RenderTexture _target;
        Camera _camera;
        GameObject _cameraObject;
        GameObject _lightObject;
        GameObject _roomRoot;

        Vector3 _pivot;
        float _yaw = 135f;
        float _pitch = 15f;
        float _distance = 10f;
        float _fit = 10f;
        bool _dragging;
        Vector3 _dragFrom;
        Rect _listRect;
        Vector2 _listScroll;
        bool _scrollToSelection;

        bool _styles;
        GUIStyle _titleStyle;
        GUIStyle _headerStyle;
        GUIStyle _rowStyle;
        GUIStyle _rowSelected;
        GUIStyle _smallStyle;
        GUIStyle _hintStyle;
        GUIStyle _centerStyle;

        public RoomViewer(BundleIndex index, BundleHost host)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            Enumerate();
        }

        /// <summary>Bundles in the list: rooms first, then props, then set parts.</summary>
        public int Count => _rooms.Count;

        /// <summary>Whether <see cref="Draw"/> and <see cref="Tick"/> do anything.</summary>
        public bool Visible
        {
            get => _visible;
            set
            {
                if (_visible == value) return;
                _visible = value;
                ApplyVisibility();
            }
        }

        /// <summary>What the last <see cref="Open"/> did, or why it did nothing.</summary>
        public string Status => _status;

        /// <summary>
        /// Shows the room at <paramref name="index"/> (wrapping), rebuilding its
        /// materials and framing the camera. The previous room's objects and
        /// bundle are released first.
        /// </summary>
        public void Open(int index)
        {
            if (_disposed || _rooms.Count == 0) return;

            _selected = ((index % _rooms.Count) + _rooms.Count) % _rooms.Count;
            _scrollToSelection = true;
            EnsureTarget();
            Visible = true;
            ClearRoom();

            string bundle = _rooms[_selected];
            try
            {
                _bundle = bundle;
                var assets = _host.Load(bundle).LoadAllAssets();
                var textures = CollectTextures(bundle, assets);
                var parts = PickParts(assets);

                if (parts.Count == 0)
                {
                    int materials = assets.Count(asset => asset is Material);
                    _status = $"{Label(bundle)} · no GameObject in the bundle · " +
                              $"{materials} material(s) · {textures.Count} texture(s)";
                    Frame(new Bounds(Vector3.zero, Vector3.one));
                    Debug.Log($"[room] {bundle}: {_status}");
                    return;
                }

                var primaryPrefab = Primary(parts, bundle);
                GameObject primary = null;
                int renderers = 0;
                foreach (var prefab in parts)
                {
                    var instance = UnityEngine.Object.Instantiate(prefab, _roomRoot.transform, false);
                    instance.name = prefab.name;
                    SetLayer(instance, Layer);
                    _instances.Add(instance);
                    renderers += Dress(instance, textures);
                    if (prefab == primaryPrefab) primary = instance;
                }

                // Frame the room itself, not its sky dome: the outdoor parts are
                // a hundred times the room's size and would shrink it to a dot.
                Frame(CharacterBuilder.WorldBounds(primary ?? _instances[0]));

                _status = $"{Label(bundle)} · {parts.Count} prefab(s) · {renderers} renderer(s) · " +
                          $"{textures.Count} texture(s)";
                Debug.Log($"[room] {_status}");
            }
            catch (Exception e)
            {
                _status = $"{Label(bundle)}: {e.Message}";
                Debug.Log($"[room] {bundle}: {e}");
            }
        }

        /// <summary>Moves the selection by <paramref name="step"/>, wrapping.</summary>
        public void Next(int step)
        {
            if (_rooms.Count == 0) return;
            Open((_selected < 0 ? 0 : _selected) + step);
        }

        /// <summary>Reads the viewer's keys and mouse; does nothing unless visible.</summary>
        public void Tick()
        {
            if (_disposed || !Visible) return;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Visible = false;
                return;
            }
            if (_rooms.Count == 0) return;

            if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.UpArrow)) Next(-1);
            if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.DownArrow)) Next(1);
            if (Input.GetKeyDown(KeyCode.Home)) Open(0);
            if (Input.GetKeyDown(KeyCode.End)) Open(_rooms.Count - 1);

            bool overList = MouseOverList();
            if (!overList && Input.GetMouseButtonDown(1))
            {
                _dragging = true;
                _dragFrom = Input.mousePosition;
            }
            if (Input.GetMouseButtonUp(1)) _dragging = false;

            if (_dragging)
            {
                Vector3 delta = Input.mousePosition - _dragFrom;
                _dragFrom = Input.mousePosition;
                _yaw += delta.x * 0.4f;
                _pitch = Mathf.Clamp(_pitch - delta.y * 0.4f, -85f, 85f);
                PlaceCamera();
            }

            float wheel = Input.mouseScrollDelta.y;
            if (!overList && Mathf.Abs(wheel) > 0.01f)
            {
                _distance = Mathf.Clamp(_distance * (1f - wheel * 0.12f), _fit * 0.25f, _fit * 4f);
                PlaceCamera();
            }
        }

        /// <summary>Draws the full-screen viewer. Call from OnGUI.</summary>
        public void Draw()
        {
            if (_disposed || !Visible) return;
            EnsureStyles();

            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(0.02f, 0.03f, 0.04f, 0.98f));
            Fill(new Rect(0, 0, Screen.width, HeaderHeight), new Color(0.08f, 0.10f, 0.14f, 1f));
            GUI.Label(new Rect(Margin, 0, 200f, HeaderHeight), "Room viewer", _titleStyle);
            GUI.Label(new Rect(210f, 0, Screen.width - 320f - Margin, HeaderHeight),
                      HeaderText(), _headerStyle);
            if (GUI.Button(new Rect(Screen.width - 96f, 6f, 86f, 24f), "← Back (Esc)", UiTheme.Button))
            {
                Visible = false;
                return;
            }

            var area = new Rect(0, HeaderHeight, Screen.width,
                                Mathf.Max(10f, Screen.height - HeaderHeight - FooterHeight));
            Fill(area, new Color(0.01f, 0.01f, 0.02f, 1f));

            Rect view = Fit(area);
            if (_target != null)
            {
                GUI.DrawTexture(view, _target, ScaleMode.StretchToFill, false);
                Fill(new Rect(view.x, view.y, view.width, 1f), new Color(1f, 1f, 1f, 0.12f));
                Fill(new Rect(view.x, view.yMax - 1f, view.width, 1f), new Color(1f, 1f, 1f, 0.12f));
                Fill(new Rect(view.x, view.y, 1f, view.height), new Color(1f, 1f, 1f, 0.12f));
                Fill(new Rect(view.xMax - 1f, view.y, 1f, view.height), new Color(1f, 1f, 1f, 0.12f));
            }

            if (_instances.Count == 0)
                GUI.Label(view, _status, _centerStyle);

            DrawList(view);
            DrawFooter();
        }

        /// <summary>Releases the room, the bundle, the camera and the RenderTexture.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Visible = false;
            ClearRoom();

            if (_camera != null) _camera.targetTexture = null;
            if (_target != null)
            {
                _target.Release();
                UnityEngine.Object.DestroyImmediate(_target);
                _target = null;
            }
            if (_cameraObject != null) UnityEngine.Object.DestroyImmediate(_cameraObject);
            if (_lightObject != null) UnityEngine.Object.DestroyImmediate(_lightObject);
            if (_roomRoot != null) UnityEngine.Object.DestroyImmediate(_roomRoot);

            _camera = null;
            _cameraObject = null;
            _lightObject = null;
            _roomRoot = null;
        }

        /// <summary>
        /// The list is built from the manifest, not the master: the 3D scenery
        /// bundles are the only ones with prefabs and meshes, and the master's
        /// room tables describe the 2D furniture sets.
        /// </summary>
        void Enumerate()
        {
            var locations = new List<string>();
            var props = new List<string>();
            var parts = new List<string>();

            foreach (string name in _index.Names)
            {
                if (!name.EndsWith(".unity3d", StringComparison.Ordinal)) continue;

                if (name.StartsWith("sector3d_location_", StringComparison.Ordinal))
                {
                    if (name.Contains("_setting") || name.Contains("_thumbnail")) continue;
                    locations.Add(name);
                }
                else if (name.StartsWith("sector3d_furniture_", StringComparison.Ordinal))
                {
                    if (name.Contains("_parameter") || name.Contains("_setting") ||
                        name.Contains("_thumbnail")) continue;
                    props.Add(name);
                }
                else if (name.StartsWith("room_common_set_object_parts", StringComparison.Ordinal))
                {
                    parts.Add(name);
                }
            }

            locations.Sort(StringComparer.Ordinal);
            props.Sort(StringComparer.Ordinal);
            parts.Sort(StringComparer.Ordinal);

            // Rooms first: Open(0) should show a room, not a chair.
            _rooms.AddRange(locations);
            _rooms.AddRange(props);
            _rooms.AddRange(parts);

            _status = $"{_rooms.Count} rooms and props · {locations.Count} locations · " +
                      $"{props.Count} props · {parts.Count} set parts";
            Debug.Log($"[room] {_status}");
        }

        /// <summary>Creates the camera, light and RenderTexture once.</summary>
        void EnsureTarget()
        {
            if (_target != null) return;

            _target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32)
            {
                name = "RoomViewer",
                antiAliasing = 4,
            };
            _target.Create();

            _cameraObject = new GameObject("Room viewer camera");
            _camera = _cameraObject.AddComponent<Camera>();
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.04f, 0.05f, 0.07f);
            _camera.cullingMask = 1 << Layer;
            _camera.fieldOfView = 35f;
            _camera.nearClipPlane = 0.1f;
            _camera.farClipPlane = 1000f;
            _camera.allowHDR = false;
            _camera.targetTexture = _target;
            _camera.enabled = _visible;

            // The room shaders are unlit, but a layer-30 light keeps any
            // renderer that is not rebuilt from being lit by the main scene.
            _lightObject = new GameObject("Room viewer light");
            var light = _lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.cullingMask = 1 << Layer;
            light.intensity = 1f;
            light.transform.rotation = Quaternion.Euler(45f, -30f, 0f);

            _roomRoot = new GameObject("Room viewer room");
            _roomRoot.SetActive(_visible);

            PlaceCamera();
        }

        /// <summary>Releases the current room's objects and the bundle it came from.</summary>
        void ClearRoom()
        {
            foreach (var instance in _instances)
                if (instance != null) UnityEngine.Object.DestroyImmediate(instance);
            _instances.Clear();

            foreach (var material in _materials)
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
            _materials.Clear();

            if (!string.IsNullOrEmpty(_bundle) && _host.Has(_bundle)) _host.Unload(_bundle);
            _bundle = null;
        }

        void ApplyVisibility()
        {
            if (_camera != null) _camera.enabled = _visible;
            if (_roomRoot != null) _roomRoot.SetActive(_visible);
        }

        /// <summary>
        /// The prefab roots to instantiate: every top-level <c>pf_</c> object
        /// except the reflection copies and the particle systems.
        /// </summary>
        static List<GameObject> PickParts(IEnumerable<UnityEngine.Object> assets)
        {
            var roots = new List<GameObject>();
            foreach (var go in assets.OfType<GameObject>())
            {
                if (go.transform.parent != null) continue;              // a child, not a prefab
                if (go.name.IndexOf("reflection", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                roots.Add(go);
            }

            var parts = roots
                .Where(go => go.name.StartsWith("pf_", StringComparison.Ordinal) &&
                             go.name.IndexOf("particle", StringComparison.OrdinalIgnoreCase) < 0)
                .OrderBy(go => go.name, StringComparer.Ordinal)
                .ToList();
            if (parts.Count > 0) return parts;

            parts = roots
                .Where(go => !go.name.StartsWith("md_", StringComparison.Ordinal))
                .OrderBy(go => go.name, StringComparer.Ordinal)
                .ToList();
            if (parts.Count > 0) return parts;

            roots.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return roots;
        }

        /// <summary>The room prefab, <c>pf_&lt;bundle stem&gt;</c>, or the first part.</summary>
        static GameObject Primary(List<GameObject> parts, string bundle)
        {
            string expected = "pf_" + Stem(bundle);
            foreach (var part in parts)
                if (part.name == expected) return part;
            return parts.Count > 0 ? parts[0] : null;
        }

        static string Stem(string bundle)
        {
            string stem = bundle.EndsWith(".unity3d", StringComparison.Ordinal)
                ? bundle.Substring(0, bundle.Length - ".unity3d".Length)
                : bundle;
            return stem.StartsWith("sector3d_", StringComparison.Ordinal)
                ? stem.Substring("sector3d_".Length)
                : stem;
        }

        static string Label(string bundle)
        {
            string stem = Stem(bundle);
            if (stem.StartsWith("location_", StringComparison.Ordinal))
                return "location " + stem.Substring("location_".Length);
            if (stem.StartsWith("furniture_", StringComparison.Ordinal))
                return "furniture " + stem.Substring("furniture_".Length);
            if (stem.StartsWith("room_common_set_object_parts", StringComparison.Ordinal))
                return "set parts " + stem.Substring("room_common_set_object_parts".Length);
            return stem;
        }

        /// <summary>
        /// The bundle's textures, decoded ones first. The rooms are ETC2, which
        /// <see cref="BundleHost.Textures"/> does not decode, so the bundle's own
        /// Texture2D assets are added after it and Unity decodes those.
        /// </summary>
        List<Texture2D> CollectTextures(string bundle, IEnumerable<UnityEngine.Object> assets)
        {
            var textures = new List<Texture2D>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var texture in _host.Textures(bundle))
                if (texture != null && seen.Add(texture.name)) textures.Add(texture);
            foreach (var texture in assets.OfType<Texture2D>())
                if (texture != null && seen.Add(texture.name)) textures.Add(texture);

            return textures;
        }

        static void SetLayer(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform child in go.transform) SetLayer(child.gameObject, layer);
        }

        /// <summary>Rebuilds every mesh material of <paramref name="root"/>; returns the renderer count.</summary>
        int Dress(GameObject root, IReadOnlyList<Texture2D> textures)
        {
            int count = 0;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                Dress(renderer, textures);
                count++;
            }
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Dress(renderer, textures);
                count++;
            }
            return count;
        }

        void Dress(Renderer renderer, IReadOnlyList<Texture2D> textures)
        {
            var source = renderer.sharedMaterials;
            if (source == null || source.Length == 0)
            {
                renderer.sharedMaterial = Rebuild(null, textures);
                return;
            }

            var rebuilt = new Material[source.Length];
            for (int i = 0; i < source.Length; i++) rebuilt[i] = Rebuild(source[i], textures);
            renderer.sharedMaterials = rebuilt;
        }

        Material Rebuild(Material source, IReadOnlyList<Texture2D> textures)
        {
            var material = CharacterBuilder.NewMaterial(ChooseTexture(source, textures), IsTransparent(source));
            material.name = source != null ? source.name : "room";
            _materials.Add(material);
            return material;
        }

        /// <summary>
        /// The texture the source material itself points at, or the largest one
        /// in the bundle when it has none (mirrors and lights do not).
        /// </summary>
        static Texture ChooseTexture(Material source, IReadOnlyList<Texture2D> textures)
        {
            Texture2D own = null;
            if (source != null)
            {
                own = source.mainTexture as Texture2D;
                if (own == null)
                {
                    foreach (string property in source.GetTexturePropertyNames())
                    {
                        own = source.GetTexture(property) as Texture2D;
                        if (own != null) break;
                    }
                }
            }

            if (own != null)
            {
                // BundleHost's decoded copy wins when it has the same name.
                foreach (var texture in textures)
                    if (texture != null && texture.name == own.name) return texture;
                return own;
            }

            Texture2D largest = null;
            foreach (var texture in textures)
                if (texture != null &&
                    (largest == null || (long)texture.width * texture.height >
                                        (long)largest.width * largest.height))
                    largest = texture;
            return largest;
        }

        static bool IsTransparent(Material source)
        {
            if (source == null) return false;
            string name = source.name.ToLowerInvariant();
            return name.Contains("alp") || name.Contains("shadow") ||
                   name.Contains("glass") || name.Contains("trans");
        }

        void Frame(Bounds bounds)
        {
            _pivot = bounds.center;
            float radius = Mathf.Max(bounds.extents.magnitude, 0.02f);

            // Fit the bounding sphere to the vertical field of view.
            float halfFov = _camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            _fit = radius / Mathf.Sin(halfFov) * 1.05f;
            _distance = _fit;
            _yaw = 135f;                                // three-quarter view
            _pitch = 15f;
            PlaceCamera();
        }

        void PlaceCamera()
        {
            if (_camera == null) return;
            var rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _camera.transform.rotation = rotation;
            _camera.transform.position = _pivot + rotation * Vector3.back * _distance;
        }

        bool MouseOverList()
        {
            if (_listRect.width <= 0f) return false;
            var mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            return _listRect.Contains(mouse);
        }

        static Rect Fit(Rect area)
        {
            float scale = Mathf.Min(area.width / Width, area.height / Height);
            float width = Width * scale;
            float height = Height * scale;
            return new Rect(area.x + (area.width - width) * 0.5f,
                            area.y + (area.height - height) * 0.5f,
                            width, height);
        }

        string HeaderText()
        {
            if (_selected < 0 || _selected >= _rooms.Count) return _status;
            return $"[{_selected + 1}/{_rooms.Count}] {_status}";
        }

        void DrawList(Rect view)
        {
            if (_rooms.Count == 0) return;

            float height = Mathf.Min(view.height - Margin * 2f, 360f);
            _listRect = new Rect(view.x + Margin, view.y + Margin, ListWidth,
                                 Mathf.Max(80f, height));
            Fill(_listRect, new Color(0f, 0f, 0f, 0.62f));

            var inner = new Rect(_listRect.x + 6f, _listRect.y + 6f,
                                 _listRect.width - 12f, _listRect.height - 12f);
            GUI.Label(new Rect(inner.x, inner.y, inner.width, 20f),
                      $"{_rooms.Count} rooms and props", _smallStyle);

            var scrollView = new Rect(inner.x, inner.y + 22f, inner.width, inner.height - 22f);
            var content = new Rect(0, 0, scrollView.width - 16f, _rooms.Count * RowHeight);

            if (_scrollToSelection && _selected >= 0)
            {
                float y = _selected * RowHeight;
                if (y < _listScroll.y) _listScroll.y = y;
                else if (y + RowHeight > _listScroll.y + scrollView.height)
                    _listScroll.y = y + RowHeight - scrollView.height;
                _listScroll.y = Mathf.Max(0f, _listScroll.y);
                _scrollToSelection = false;
            }

            _listScroll = GUI.BeginScrollView(scrollView, _listScroll, content);
            for (int i = 0; i < _rooms.Count; i++)
            {
                var row = new Rect(0, i * RowHeight, content.width, RowHeight);
                if (i == _selected) Fill(row, new Color(0.20f, 0.42f, 0.80f, 0.55f));
                GUI.Label(new Rect(row.x + 4f, row.y, row.width - 4f, row.height),
                          Label(_rooms[i]), i == _selected ? _rowSelected : _rowStyle);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none)) Open(i);
            }
            GUI.EndScrollView();
        }

        void DrawFooter()
        {
            Fill(new Rect(0, Screen.height - FooterHeight, Screen.width, FooterHeight),
                 new Color(0.06f, 0.07f, 0.10f, 1f));
            GUI.Label(new Rect(Margin, Screen.height - FooterHeight,
                               Screen.width - Margin * 2f, FooterHeight),
                      "click a room · ←/→ or ↑/↓ step · right-drag orbit · wheel zoom · Esc close",
                      _hintStyle);
        }

        static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        void EnsureStyles()
        {
            if (_styles) return;
            _styles = true;

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
            };
            _titleStyle.normal.textColor = new Color(0.92f, 0.94f, 0.98f);

            _headerStyle = new GUIStyle(_titleStyle)
            {
                fontSize = 13,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleRight,
            };
            _headerStyle.normal.textColor = new Color(0.72f, 0.76f, 0.84f);

            _rowStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                wordWrap = false,
            };
            _rowStyle.normal.textColor = new Color(0.84f, 0.86f, 0.90f);

            _rowSelected = new GUIStyle(_rowStyle) { fontStyle = FontStyle.Bold };
            _rowSelected.normal.textColor = Color.white;

            _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            _smallStyle.normal.textColor = new Color(0.66f, 0.70f, 0.78f);

            _hintStyle = new GUIStyle(_smallStyle) { alignment = TextAnchor.MiddleLeft };

            _centerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true,
            };
            _centerStyle.normal.textColor = new Color(0.62f, 0.66f, 0.74f);
        }
    }
}
