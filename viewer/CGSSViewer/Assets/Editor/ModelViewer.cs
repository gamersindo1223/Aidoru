using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// 3D preview of an idol straight out of the game's bundles.
    ///
    /// A character is assembled from two bundles, the way the game does it: the
    /// body bundle (<c>3d_md_body&lt;id&gt;_a_b_c</c>) carries the full 108-bone
    /// skeleton and the body mesh, and the head bundle
    /// (<c>3d_chara_head_&lt;id&gt;_&lt;hair&gt;</c>) carries the face, hair and
    /// its own partial skeleton. The head's meshes are rebound by bone name onto
    /// the body skeleton, so the body drives everything.
    ///
    /// Materials are rebuilt around a built-in shader with the bundle's own
    /// texture: Cygames' shaders are present and load, but they expect the
    /// game's own lighting and camera setup to look right.
    ///
    /// Rendering goes through <see cref="PreviewRenderUtility"/>. Drag to orbit,
    /// scroll to zoom.
    /// </summary>
    public sealed class ModelViewer : EditorWindow
    {
        const string CharacterPrefix = "3d_chara_head_";
        const int RenderSize = 1024;
        const float CameraFov = 26f;

        BundleIndex _index;
        BundleHost _host;
        string _error;

        string _search = "";
        List<string> _names = new List<string>();
        bool _namesStale = true;
        Vector2 _listScroll;

        string _current;
        PreviewRenderUtility _preview;
        GameObject _instance;
        Texture2D[] _textures = Array.Empty<Texture2D>();
        readonly List<Material> _owned = new List<Material>();

        float _yaw = 160f;
        float _pitch = 8f;
        float _distance = 1f;
        Vector3 _pivot;
        bool _autoPicked;

        [MenuItem("CGSS/Model Viewer %#m")]
        public static void Open()
        {
            var w = GetWindow<ModelViewer>(false, "CGSS Models", true);
            w.minSize = new Vector2(760, 460);
            w.Show();
            w.Focus();
            Debug.Log("[models] window opened");
        }

        /// <summary>
        /// Opens on a real model instead of an empty pane, and leaves a PNG
        /// behind so the render is inspectable without a screenshot.
        ///
        /// Called from OnGUI rather than <c>EditorApplication.delayCall</c>: a
        /// callback queued from <c>-executeMethod</c> is dropped when the editor
        /// reloads its domain during startup, and the window then stays empty.
        /// </summary>
        void LoadFirst()
        {
            _autoPicked = true;
            EnsureIndex();
            if (_namesStale) RebuildNames();
            if (_current != null || _names.Count == 0) return;

            Load(_names[0]);
            if (_instance != null) SavePng();
        }

        void EnsureIndex()
        {
            if (_index != null || _error != null) return;
            try
            {
                _index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                _host = new BundleHost(_index);
                Debug.Log($"[models] index {_index.Count:N0} bundles");
            }
            catch (Exception e)
            {
                _error = e.Message;
                Debug.LogException(e);
            }
        }

        void EnsurePreview()
        {
            if (_preview != null) return;

            _preview = new PreviewRenderUtility();
            _preview.camera.clearFlags = CameraClearFlags.SolidColor;
            _preview.camera.backgroundColor = new Color(0.08f, 0.16f, 0.35f);
            _preview.camera.fieldOfView = CameraFov;
            _preview.camera.nearClipPlane = 0.02f;
            _preview.camera.farClipPlane = 200f;

            if (_preview.lights != null && _preview.lights.Length > 0)
            {
                _preview.lights[0].intensity = 1.15f;
                _preview.lights[0].transform.rotation = Quaternion.Euler(35f, -25f, 0f);
            }
            if (_preview.lights != null && _preview.lights.Length > 1)
            {
                _preview.lights[1].intensity = 0.45f;
                _preview.lights[1].transform.rotation = Quaternion.Euler(15f, 150f, 0f);
            }
        }

        void ClearModel()
        {
            _instance = null;
            _textures = Array.Empty<Texture2D>();

            _preview?.Cleanup();
            _preview = null;

            // The rebuilt materials are not owned by the preview scene, so they
            // go by hand.
            foreach (var material in _owned)
                if (material != null) DestroyImmediate(material);
            _owned.Clear();
        }

        void RebuildNames()
        {
            _namesStale = false;
            _names.Clear();
            if (_index == null) return;

            string needle = _search.Trim();
            foreach (var name in _index.Names)
            {
                if (!name.StartsWith(CharacterPrefix, StringComparison.Ordinal) || App.ModelVariant.IsChibi(name)) continue;
                if (name.Contains("_flare") || name.Contains("_hq")) continue;
                if (needle.Length > 0 && name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!_index.TryGet(name, out var info) || !info.Present) continue;
                _names.Add(name);
            }
            _names.Sort(StringComparer.Ordinal);
        }

        void Load(string name)
        {
            if (name == _current) return;
            ClearModel();
            try
            {
                var headBundle = _host.Load(name);
                var headAssets = headBundle.LoadAllAssets();
                var headPrefab = headAssets.OfType<GameObject>().FirstOrDefault();
                if (headPrefab == null)
                {
                    _error = $"{name}: no GameObject inside";
                    return;
                }

                _textures = headAssets.OfType<Texture2D>().ToArray();

                // AddSingleGO takes ownership of whatever it is handed rather
                // than copying it, and Cleanup then destroys it. Handing it the
                // prefab asset would put the asset itself in the preview scene
                // and then delete it out of the bundle, so take a copy first.
                var head = Instantiate(headPrefab);
                head.name = headPrefab.name;
                RemapMaterials(head, _textures, null);

                var root = head;
                string charaId = CharaIdOf(name);
                int headRenderers = head.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length;

                if (charaId != null)
                {
                    string bodyName = FindBody(charaId);
                    if (bodyName != null)
                    {
                        var body = AttachBody(head, bodyName, charaId);
                        if (body != null) root = body;
                    }
                    else
                    {
                        Debug.Log($"[models] {charaId}: no body bundle, showing the head alone");
                    }
                }

                Frame(root);
                EnsurePreview();
                _preview.AddSingleGO(root);
                _instance = root;
                _current = name;

                var renderers = root.GetComponentsInChildren<Renderer>(true);
                int triangles = renderers.OfType<SkinnedMeshRenderer>()
                    .Where(s => s.sharedMesh != null)
                    .Sum(s => s.sharedMesh.triangles.Length / 3);
                Debug.Log($"[models] {name}: {headAssets.Length} assets, head renderers {headRenderers}, " +
                          $"{renderers.Length} total, {triangles:N0} triangles, {_textures.Length} head textures");
            }
            catch (Exception e)
            {
                _error = $"{name}: {e.Message}";
                Debug.LogException(e);
            }
        }

        /// <summary>"3d_chara_head_0020_9001.unity3d" -> "0020".</summary>
        static string CharaIdOf(string headName)
        {
            var parts = headName.Split('_');
            return parts.Length > 3 && parts[3].Length >= 3 ? parts[3] : null;
        }

        /// <summary>
        /// The body bundle for a character: the plain variant, not the <c>_hq</c>
        /// or <c>_flare</c> copies, which hold the same rig at other detail
        /// levels. Characters without a body bundle show as heads only.
        /// </summary>
        string FindBody(string charaId)
        {
            string stem = "3d_md_body" + charaId + "_";
            string best = null;
            foreach (var name in _index.Names)
            {
                if (!name.StartsWith(stem, StringComparison.Ordinal) || App.ModelVariant.IsChibi(name)) continue;
                if (name.Contains("_flare") || name.Contains("_hq")) continue;
                if (!_index.TryGet(name, out var info) || !info.Present) continue;
                if (best == null || string.CompareOrdinal(name, best) < 0) best = name;
            }
            return best;
        }

        /// <summary>
        /// Instantiates the body and hangs the head off the body's skeleton.
        ///
        /// The two rigs are complementary rather than overlapping: the body
        /// carries the body bones plus <c>Head</c>/<c>Neck</c>, the head bundle
        /// carries the face and hair bones plus its own <c>Head</c>/<c>Neck</c>
        /// stubs, and only those three names are shared. So the head keeps its
        /// own hierarchy -- its skinned meshes stay bound to its own face and
        /// hair bones -- and the whole thing is positioned so the head's stub
        /// <c>Head</c> bone lands exactly on the body's.
        /// </summary>
        GameObject AttachBody(GameObject head, string bodyName, string charaId)
        {
            var bodyBundle = _host.Load(bodyName);
            var bodyAssets = bodyBundle.LoadAllAssets();
            var bodyPrefab = bodyAssets.OfType<GameObject>().FirstOrDefault();
            if (bodyPrefab == null)
            {
                Debug.Log($"[models] {bodyName}: no GameObject");
                return null;
            }

            var body = Instantiate(bodyPrefab);
            body.name = bodyPrefab.name;

            var bodyTextures = bodyAssets.OfType<Texture2D>().ToList();
            Texture bodyTexture = LoadBodyTexture(bodyName, bodyTextures);
            RemapMaterials(body, bodyTextures, bodyTexture);

            Transform bodyHead = FindBone(body, "Head");
            Transform bodyNeck = FindBone(body, "Neck") ?? bodyHead;
            Transform headHead = FindBone(head, "Head");

            if (bodyNeck != null && headHead != null)
            {
                head.transform.SetParent(bodyNeck, true);

                // Rigid offset that carries the head's own Head bone onto the
                // body's, applied to the whole head hierarchy at once.
                var from = Matrix4x4.TRS(headHead.position, headHead.rotation, Vector3.one);
                var to = Matrix4x4.TRS(bodyHead.position, bodyHead.rotation, Vector3.one);
                var moved = to * from.inverse * head.transform.localToWorldMatrix;

                head.transform.position = moved.GetColumn(3);
                head.transform.rotation = moved.rotation;

                Debug.Log($"[models] {bodyName}: head hung on '{bodyNeck.name}', " +
                          $"stub-head vs body-head rotation {Quaternion.Angle(from.rotation, to.rotation):F1} deg, " +
                          $"head bones {head.GetComponentsInChildren<Transform>(true).Length}");
            }
            else
            {
                head.transform.SetParent(body.transform, true);
                Debug.Log($"[models] {bodyName}: no Head/Neck bone, head parented to the root");
            }

            Debug.Log($"[models] {bodyName}: {bodyAssets.Length} assets, " +
                      $"{body.GetComponentsInChildren<Transform>(true).Length} bones, " +
                      $"body texture {(bodyTexture != null ? bodyTexture.name : "none")}");
            return body;
        }

        /// <summary>First transform with this exact name, at any depth.</summary>
        static Transform FindBone(GameObject root, string name)
        {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                if (transform.name == name) return transform;
            return null;
        }

        /// <summary>
        /// The body's texture lives in its own bundle,
        /// <c>3d_tx_body&lt;id&gt;_a_b_c</c>, named after the mesh bundle.
        /// </summary>
        Texture LoadBodyTexture(string bodyName, List<Texture2D> textures)
        {
            string stem = bodyName.Replace("3d_md_body", "3d_tx_body").Replace(".unity3d", "");
            if (_index.TryGet(stem + ".unity3d", out var info) && info.Present)
            {
                try
                {
                    var assets = _host.Load(stem + ".unity3d").LoadAllAssets();
                    var texture = assets.OfType<Texture2D>().FirstOrDefault();
                    if (texture != null)
                    {
                        textures.Add(texture);
                        return texture;
                    }
                }
                catch (Exception e)
                {
                    Debug.Log($"[models] {stem}: texture load failed, {e.Message}");
                }
            }
            return textures
                .OrderByDescending(t => (long)t.width * t.height)
                .FirstOrDefault();
        }

        void RemapMaterials(GameObject go, IList<Texture2D> textures, Texture preferred)
        {
            foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = MeshOf(renderer);
                int slots = renderer.sharedMaterials.Length;
                if (slots == 0) slots = mesh != null ? Mathf.Max(1, mesh.subMeshCount) : 1;

                var rebuilt = new Material[slots];
                for (int i = 0; i < slots; i++)
                    rebuilt[i] = BuildMaterial(renderer, textures, preferred);
                renderer.sharedMaterials = rebuilt;

                if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
            }
        }

        static Mesh MeshOf(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return skinned.sharedMesh;
            var filter = renderer.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        Material BuildMaterial(Renderer renderer, IList<Texture2D> textures, Texture preferred)
        {
            Texture texture = preferred ?? PickTexture(renderer, textures);

            Shader shader = Shader.Find(LooksTransparent(renderer) ? "Unlit/Transparent" : "Unlit/Texture");
            if (shader == null) shader = Shader.Find("Unlit/Texture");

            var material = new Material(shader) { mainTexture = texture };
            _owned.Add(material);
            return material;
        }

        static bool LooksTransparent(Renderer renderer)
        {
            string name = NameOf(renderer).ToLowerInvariant();
            return name.Contains("cheek") || name.Contains("hair") || name.Contains("eye")
                   || name.Contains("brow") || name.Contains("mouth");
        }

        static string NameOf(Renderer renderer)
        {
            var mesh = MeshOf(renderer);
            return renderer.name + " " + (mesh != null ? mesh.name : "");
        }

        static Texture PickTexture(Renderer renderer, IList<Texture2D> textures)
        {
            if (textures == null || textures.Count == 0) return null;

            string name = NameOf(renderer).ToLowerInvariant();
            if (name.Contains("cheek"))
            {
                var cheek = textures.FirstOrDefault(t => t.name.ToLowerInvariant().Contains("cheek"));
                if (cheek != null) return cheek;
            }

            // Otherwise the biggest map that is not a cheek overlay: for a head
            // bundle that is the face texture itself.
            return textures
                       .Where(t => !t.name.ToLowerInvariant().Contains("cheek"))
                       .OrderByDescending(t => (long)t.width * t.height)
                       .FirstOrDefault()
                   ?? textures[0];
        }

        void Frame(GameObject root)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return;

            // Renderer.bounds is only filled in once a skinned mesh has been
            // rendered at least once, and before that it is a zero-size box at
            // the origin -- which puts the camera inside the model. The mesh's
            // own bounds are there from the moment the bundle loads.
            bool any = false;
            var bounds = new Bounds();
            foreach (var renderer in renderers)
            {
                var mesh = MeshOf(renderer);
                var box = mesh != null
                    ? Transform(renderer.transform.localToWorldMatrix, mesh.bounds)
                    : renderer.bounds;

                if (!any) { bounds = box; any = true; }
                else bounds.Encapsulate(box);
            }
            if (!any) return;

            _pivot = bounds.center;
            float radius = Mathf.Max(bounds.extents.magnitude, 0.02f);

            // Fit the bounding sphere to the vertical field of view. The old
            // fixed multiple of the radius was tuned on a head alone and cut
            // the top of a full body off, because a tall narrow model has a
            // radius close to half its height.
            float halfFov = CameraFov * 0.5f * Mathf.Deg2Rad;
            _distance = radius / Mathf.Sin(halfFov) * 1.05f;

            Debug.Log($"[models] framed {root.name}: centre {_pivot}, radius {radius:F3}, distance {_distance:F3}");
        }

        /// <summary>Bounds in world space, by transforming all eight corners.</summary>
        static Bounds Transform(Matrix4x4 matrix, Bounds local)
        {
            Vector3 centre = matrix.MultiplyPoint3x4(local.center);
            Vector3 extents = local.extents;
            var world = new Bounds(centre, Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(
                    (i & 1) == 0 ? -extents.x : extents.x,
                    (i & 2) == 0 ? -extents.y : extents.y,
                    (i & 4) == 0 ? -extents.z : extents.z);
                world.Encapsulate(matrix.MultiplyPoint3x4(local.center + corner));
            }
            return world;
        }

        void PlaceCamera()
        {
            if (_preview == null) return;
            var camera = _preview.camera;
            var rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            camera.transform.rotation = rotation;
            camera.transform.position = _pivot - rotation * Vector3.forward * _distance;
        }

        void OnDisable()
        {
            ClearModel();
            _host?.Dispose();
            _host = null;
            _index = null;
            _namesStale = true;
        }

        void OnGUI()
        {
            EnsureIndex();

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            string search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.Width(240));
            if (search != _search) { _search = search; _namesStale = true; }
            GUILayout.FlexibleSpace();
            if (_index != null) GUILayout.Label($"{_names.Count:N0} characters", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();

            if (_error != null)
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
                if (GUILayout.Button("Dismiss")) _error = null;
                return;
            }
            if (_index == null) { EditorGUILayout.LabelField("loading index..."); return; }
            if (_namesStale) RebuildNames();

            if (_current == null && !_autoPicked && _names.Count > 0) LoadFirst();

            EditorGUILayout.BeginHorizontal();

            EditorGUILayout.BeginVertical(GUILayout.Width(260));
            _listScroll = EditorGUILayout.BeginScrollView(_listScroll, "box");
            int drawn = 0;
            foreach (string name in _names)
            {
                if (drawn++ >= 600) { EditorGUILayout.LabelField($"+{_names.Count - 600:N0} more — narrow the search"); break; }
                if (GUILayout.Button(name, name == _current ? "selectionRect" : "Label")) Load(name);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            EditorGUILayout.BeginVertical();
            if (_instance == null)
            {
                EditorGUILayout.LabelField("Pick a character on the left.", EditorStyles.centeredGreyMiniLabel);
            }
            else
            {
                EditorGUILayout.LabelField(_current, EditorStyles.boldLabel);

                Rect area = GUILayoutUtility.GetRect(10, 10000, 10, 10000,
                    GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));

                // Keep the render square: the camera renders at 1:1 into a square
                // target, so stretching it to a wide area would distort the model.
                float side = Mathf.Max(1f, Mathf.Min(area.width, area.height));
                var square = new Rect(area.x + (area.width - side) * 0.5f,
                                      area.y + (area.height - side) * 0.5f, side, side);

                if (Event.current.type == EventType.Repaint && _preview != null)
                {
                    PlaceCamera();
                    _preview.BeginPreview(square, GUIStyle.none);
                    _preview.camera.Render();
                    GUI.DrawTexture(square, _preview.EndPreview(), ScaleMode.StretchToFill, false);
                }

                HandleInput(area);

                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Save PNG", GUILayout.Width(90))) SavePng();
                if (GUILayout.Button("Reset view", GUILayout.Width(90))) { _yaw = 160f; _pitch = 8f; }
                EditorGUILayout.LabelField("drag to orbit · scroll to zoom", EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.EndHorizontal();
        }

        void HandleInput(Rect area)
        {
            Event e = Event.current;
            if (!area.Contains(e.mousePosition)) return;

            if (e.type == EventType.MouseDrag && (e.button == 0 || e.button == 2))
            {
                _yaw += e.delta.x * 0.7f;
                _pitch = Mathf.Clamp(_pitch - e.delta.y * 0.7f, -89f, 89f);
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.ScrollWheel)
            {
                _distance = Mathf.Clamp(_distance * (1f + e.delta.y * 0.04f), 0.05f, 100f);
                e.Use();
                Repaint();
            }
        }

        void SavePng()
        {
            if (_instance == null || _preview == null) return;

            PlaceCamera();
            _preview.BeginPreview(new Rect(0, 0, RenderSize, RenderSize), GUIStyle.none);
            _preview.camera.Render();
            Texture shot = _preview.EndPreview();

            string path = ViewerPaths.Root + "/viewer/preview/" +
                          _current.Replace(".unity3d", "") + ".png";
            if (TextureExport.Save(shot, path))
                Debug.Log($"[models] wrote {path} (camera at {_preview.camera.transform.position}, " +
                          $"pivot {_pivot}, distance {_distance:F3})");
        }
    }
}
