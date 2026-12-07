using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// A 2D sprite viewer over the game's <c>chara_*</c> textures.
    ///
    /// A 2D idol is layered: <c>chara_&lt;id&gt;_&lt;costume&gt;_base</c> is the
    /// body, each <c>..._face_&lt;nn&gt;</c> is a 128x128 expression drawn over the
    /// head, and an optional <c>..._hair</c> sits between them. The layers are
    /// drawn separately -- no readback, no composited texture -- on a canvas the
    /// size of the base, which runs from 256x512 to 1024x640 across idols, so a
    /// wide pose stays sharp.
    ///
    /// The face placement comes from <c>chara_face_position</c>: one row per
    /// chara and pose, where the pose is the costume number. The row gives the
    /// face centre as an offset from the horizontal centre of the base, counted
    /// up from its bottom edge. Only three face costumes lack a row of their
    /// own; those fall back to pose 0, and a chara with no row at all has its
    /// face centred.
    ///
    /// Textures are decoded on demand and kept in a small cache. An evicted
    /// bundle is released with <see cref="BundleHost.Unload"/>, never with
    /// <c>UnloadAll</c>, because the host is shared with the 3D viewer.
    /// </summary>
    public sealed class SpriteViewer : IDisposable
    {
        const string Prefix = "chara_";
        const string Suffix = ".unity3d";

        /// <summary>Bundles kept decoded; enough to flip back and forth.</summary>
        const int CacheLimit = 12;

        /// <summary>Face top on a 256x512 canvas when the master has no row.</summary>
        const int CentredFaceY = 96;

        static readonly List<string> None = new List<string>();

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly MasterLabels _labels;

        readonly List<string> _charaIds = new List<string>();
        readonly Dictionary<string, List<string>> _costumes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        readonly Dictionary<string, List<string>> _faces = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _hair = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<int, Dictionary<int, Vector2Int>> _facePositions = new Dictionary<int, Dictionary<int, Vector2Int>>();

        readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        readonly List<string> _recent = new List<string>();
        readonly HashSet<string> _absent = new HashSet<string>(StringComparer.Ordinal);

        int _charaAt = -1;
        int _costumeAt;
        int _faceAt;
        int _charaNumber = -1;
        int _costumeNumber = -1;

        string _baseName;
        string _faceName;
        string _hairName;
        string _faceVariant;

        Texture2D _baseTex;
        Texture2D _faceTex;
        Texture2D _hairTex;

        string _status = "sprite viewer";
        bool _disposed;

        Vector2 _charaScroll;
        Vector2 _costumeScroll;
        bool _scrollCharaToCurrent;
        bool _scrollCostumeToCurrent;

        public SpriteViewer(BundleIndex index, BundleHost host, MasterLabels labels)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _labels = labels;

            BuildCatalog();
            LoadFacePositions(Path.Combine(ViewerPaths.Data, "master", "tables", "chara_face_position.json"));

            Debug.Log($"[sprite] {_charaIds.Count} idols, " +
                      $"{_costumes.Values.Sum(c => c.Count)} costumes, " +
                      $"{_faces.Values.Sum(f => f.Count)} faces, " +
                      $"{_facePositions.Count} face positions");
        }

        public bool Visible { get; set; }
        public string Status => _status;
        public int CharaCount => _charaIds.Count;

        /// <summary>Shows one idol; the id may be "2", "002" or a bundle name.</summary>
        public void Open(string charaId)
        {
            Visible = true;

            string id = NormalizeId(charaId);
            int at = id != null ? _charaIds.IndexOf(id) : -1;
            if (at < 0)
            {
                _status = $"no sprite for chara {charaId}";
                Debug.Log("[sprite] " + _status);
                return;
            }

            _charaAt = at;
            _costumeAt = 0;
            _faceAt = 0;
            _scrollCharaToCurrent = true;
            _scrollCostumeToCurrent = true;
            Load();
        }

        public void NextChara(int step)
        {
            if (_charaIds.Count == 0) return;

            int from = _charaAt < 0 ? (step > 0 ? -1 : 0) : _charaAt;
            _charaAt = Wrap(from + step, _charaIds.Count);
            _costumeAt = 0;
            _faceAt = 0;
            _scrollCharaToCurrent = true;
            _scrollCostumeToCurrent = true;
            Load();
        }

        public void NextCostume(int step)
        {
            var costumes = CurrentCostumes();
            if (costumes.Count == 0) return;

            _costumeAt = Wrap(_costumeAt + step, costumes.Count);
            _faceAt = 0;
            _scrollCostumeToCurrent = true;
            Load();
        }

        public void NextFace(int step)
        {
            var faces = CurrentFaces();
            if (faces.Count == 0) return;

            _faceAt = Wrap(_faceAt + step, faces.Count);
            Load();
        }

        /// <summary>Keyboard while open: arrows walk, F cycles faces, Esc closes.</summary>
        public void Tick()
        {
            if (!Visible || _disposed) return;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Visible = false;
                return;
            }
            if (Input.GetKeyDown(KeyCode.LeftArrow)) NextChara(-1);
            if (Input.GetKeyDown(KeyCode.RightArrow)) NextChara(1);
            if (Input.GetKeyDown(KeyCode.UpArrow)) NextCostume(1);
            if (Input.GetKeyDown(KeyCode.DownArrow)) NextCostume(-1);
            if (Input.GetKeyDown(KeyCode.F)) NextFace(1);
        }

        public void Draw()
        {
            if (!Visible || _disposed) return;

            GUI.color = new Color(0.05f, 0.06f, 0.09f, 0.96f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.color = new Color(0, 0, 0, 0.72f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, 32), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(12, 5, Screen.width - 124, 22), _status);
            if (GUI.Button(new Rect(Screen.width - 98f, 4f, 88f, 24f), "← Back (Esc)", UiTheme.Button))
            {
                Visible = false;
                return;
            }

            const float charaWidth = 210f;
            const float costumeWidth = 96f;
            float top = 36f;
            float height = Screen.height - top - 32f - 8f;

            DrawCharaList(new Rect(8f, top, charaWidth, height));
            DrawCostumeList(new Rect(8f + charaWidth + 6f, top, costumeWidth, height));

            float left = 8f + charaWidth + costumeWidth + 18f;
            DrawSprite(new Rect(left, top, Screen.width - left - 8f, height));

            GUI.color = new Color(0, 0, 0, 0.55f);
            GUI.DrawTexture(new Rect(0, Screen.height - 24, Screen.width, 24), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(12, Screen.height - 21, Screen.width - 24, 20),
                "←/→ idol · ↑/↓ costume · F face · Esc close");
        }

        /// <summary>
        /// The catalogue: one entry per <c>chara_&lt;id&gt;_&lt;costume&gt;_base</c>
        /// bundle, with that costume's faces and hair collected alongside. The
        /// <c>_s</c> and <c>_hq</c> variants and the meetup sprites do not match
        /// the four-part shape and are skipped.
        /// </summary>
        void BuildCatalog()
        {
            foreach (string name in _index.Names)
            {
                if (!name.StartsWith(Prefix, StringComparison.Ordinal) ||
                    !name.EndsWith(Suffix, StringComparison.Ordinal)) continue;
                if (_index.TryGet(name, out var info) && !info.Present) continue;

                string stem = name.Substring(0, name.Length - Suffix.Length);
                string[] parts = stem.Split('_');
                if (parts.Length < 4 || parts[0] != "chara") continue;
                if (!IsNumber(parts[1]) || !IsNumber(parts[2])) continue;

                string id = parts[1];
                string costume = parts[2];

                if (parts.Length == 4 && parts[3] == "base")
                {
                    if (!_costumes.TryGetValue(id, out var costumes))
                        _costumes[id] = costumes = new List<string>();
                    if (!costumes.Contains(costume)) costumes.Add(costume);
                }
                else if (parts.Length == 5 && parts[3] == "face" && IsNumber(parts[4]))
                {
                    string key = GroupKey(id, costume);
                    if (!_faces.TryGetValue(key, out var faces))
                        _faces[key] = faces = new List<string>();
                    if (!faces.Contains(parts[4])) faces.Add(parts[4]);
                }
                else if ((parts.Length == 4 || parts.Length == 5) && parts[3] == "hair")
                {
                    string key = GroupKey(id, costume);
                    if (!_hair.TryGetValue(key, out string best) || string.CompareOrdinal(name, best) < 0)
                        _hair[key] = name;
                }
            }

            foreach (var costumes in _costumes.Values) costumes.Sort(StringComparer.Ordinal);
            foreach (var faces in _faces.Values) faces.Sort(StringComparer.Ordinal);
            _charaIds.AddRange(_costumes.Keys.OrderBy(id => id, StringComparer.Ordinal));
        }

        /// <summary>
        /// Reads the master's <c>chara_face_position</c> table, which the dumper
        /// writes as one flat JSON object per row. Keyed by chara, then pose;
        /// the pose is the costume number.
        /// </summary>
        void LoadFacePositions(string path)
        {
            if (!File.Exists(path))
            {
                Debug.Log("[sprite] no " + path + "; faces are centred");
                return;
            }

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[sprite] " + path + ": " + e.Message);
                return;
            }

            int at = 0;
            while ((at = text.IndexOf('{', at)) >= 0)
            {
                int end = text.IndexOf('}', at);
                if (end < 0) break;
                string row = text.Substring(at + 1, end - at - 1);
                at = end + 1;

                if (!TryField(row, "chara_id", out int charaId) ||
                    !TryField(row, "pose", out int pose) ||
                    !TryField(row, "position_x", out int x) ||
                    !TryField(row, "position_y", out int y)) continue;

                if (!_facePositions.TryGetValue(charaId, out var poses))
                    _facePositions[charaId] = poses = new Dictionary<int, Vector2Int>();
                poses[pose] = new Vector2Int(x, y);
            }

            Debug.Log($"[sprite] {_facePositions.Count} chara face positions from {path}");
        }

        /// <summary>Selects the current chara/costume/face and decodes its layers.</summary>
        void Load()
        {
            if (_charaAt < 0 || _charaAt >= _charaIds.Count) return;

            string id = _charaIds[_charaAt];
            var costumes = CurrentCostumes();
            if (costumes.Count == 0) return;

            _costumeAt = Wrap(_costumeAt, costumes.Count);
            string costume = costumes[_costumeAt];
            var faces = CurrentFaces();
            _faceAt = faces.Count > 0 ? Wrap(_faceAt, faces.Count) : 0;

            _baseName = Prefix + id + "_" + costume + "_base" + Suffix;
            _faceVariant = faces.Count > 0 ? faces[_faceAt] : null;
            _faceName = _faceVariant != null
                ? Prefix + id + "_" + costume + "_face_" + _faceVariant + Suffix
                : null;
            _hairName = _hair.TryGetValue(GroupKey(id, costume), out string hair) ? hair : null;

            _charaNumber = int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int chara) ? chara : -1;
            _costumeNumber = int.TryParse(costume, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pose) ? pose : -1;

            _baseTex = TextureOf(_baseName);
            _faceTex = TextureOf(_faceName);
            _hairTex = TextureOf(_hairName);

            _status = Describe(id, costume, faces.Count);
            Debug.Log("[sprite] " + _status);
        }

        string Describe(string id, string costume, int faceCount)
        {
            string name = _labels?.IdolName(id);
            var text = new StringBuilder();
            text.Append(name != null ? name + "  " + id : id);
            text.Append($"  ·  costume {costume}  [{_costumeAt + 1}/{_costumes[id].Count}]");
            text.Append(faceCount > 0
                ? $"  ·  face {_faceVariant}  [{_faceAt + 1}/{faceCount}]"
                : "  ·  no face textures");

            if (_baseTex == null)
            {
                text.Append("  ·  no base texture");
            }
            else
            {
                text.Append($"  ·  {_baseTex.width}x{_baseTex.height}");
                if (_faceTex != null)
                {
                    text.Append($"+{_faceTex.width}x{_faceTex.height}");
                    text.Append(FacePositionSource());
                }
            }

            text.Append($"  ·  {_charaAt + 1}/{_charaIds.Count}");
            return text.ToString();
        }

        /// <summary>Which master row placed the face, for the status line.</summary>
        string FacePositionSource()
        {
            if (_charaNumber < 0 || !_facePositions.TryGetValue(_charaNumber, out var poses))
                return "  ·  face centred";

            if (_costumeNumber >= 0 && poses.ContainsKey(_costumeNumber))
                return $"  ·  face pose {_costumeNumber}";
            if (poses.ContainsKey(0))
                return "  ·  face pose 0 (fallback)";
            return "  ·  face centred";
        }

        /// <summary>
        /// The face's top-left within the canvas, in pixels from the canvas's
        /// top-left. The master row puts the face centre at
        /// (<c>width/2 + x</c>, <c>y</c>) with the origin at the bottom-left,
        /// which is where the game's own 2D sprites draw it.
        /// </summary>
        Vector2 FaceOffset(float canvasWidth, float canvasHeight, float faceWidth, float faceHeight)
        {
            if (_charaNumber >= 0 && _costumeNumber >= 0 &&
                _facePositions.TryGetValue(_charaNumber, out var poses) &&
                (poses.TryGetValue(_costumeNumber, out Vector2Int position) ||
                 poses.TryGetValue(0, out position)))
            {
                return new Vector2(canvasWidth * 0.5f + position.x - faceWidth * 0.5f,
                                   canvasHeight - position.y - faceHeight * 0.5f);
            }

            return new Vector2((canvasWidth - faceWidth) * 0.5f, CentredFaceY);
        }

        /// <summary>
        /// One decoded texture, cached. Evicting calls
        /// <see cref="BundleHost.Unload"/> so the decoded pixels go with it;
        /// the three bundles of the current selection are never evicted.
        /// </summary>
        Texture2D TextureOf(string bundle)
        {
            if (string.IsNullOrEmpty(bundle)) return null;

            if (_textures.TryGetValue(bundle, out Texture2D cached))
            {
                Touch(bundle);
                return cached;
            }
            if (_absent.Contains(bundle)) return null;

            Texture2D texture = null;
            try
            {
                var decoded = _host.Textures(bundle);
                if (decoded != null && decoded.Count > 0) texture = decoded[0];
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[sprite] {bundle}: {e.Message}");
            }

            if (texture == null)
            {
                _absent.Add(bundle);
                return null;
            }

            _textures[bundle] = texture;
            _recent.Add(bundle);
            Trim();
            return texture;
        }

        void Touch(string bundle)
        {
            int at = _recent.IndexOf(bundle);
            if (at < 0 || at == _recent.Count - 1) return;
            _recent.RemoveAt(at);
            _recent.Add(bundle);
        }

        void Trim()
        {
            while (_recent.Count > CacheLimit)
            {
                int victim = -1;
                for (int i = 0; i < _recent.Count; i++)
                {
                    string name = _recent[i];
                    if (name != _baseName && name != _faceName && name != _hairName)
                    {
                        victim = i;
                        break;
                    }
                }
                if (victim < 0) return;

                string bundle = _recent[victim];
                _recent.RemoveAt(victim);
                _textures.Remove(bundle);
                _host.Unload(bundle);
            }
        }

        List<string> CurrentCostumes()
        {
            if (_charaAt < 0 || _charaAt >= _charaIds.Count) return None;
            return _costumes.TryGetValue(_charaIds[_charaAt], out var costumes) ? costumes : None;
        }

        List<string> CurrentFaces()
        {
            if (_charaAt < 0 || _charaAt >= _charaIds.Count) return None;

            var costumes = CurrentCostumes();
            if (costumes.Count == 0) return None;

            string costume = costumes[Wrap(_costumeAt, costumes.Count)];
            return _faces.TryGetValue(GroupKey(_charaIds[_charaAt], costume), out var faces) ? faces : None;
        }

        void DrawCharaList(Rect area)
        {
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            var view = new Rect(area.x + 4f, area.y + 4f, area.width - 8f, area.height - 26f);
            const float rowHeight = 22f;
            var content = new Rect(0f, 0f, view.width - 20f, Mathf.Max(1f, _charaIds.Count * rowHeight));

            _charaScroll = GUI.BeginScrollView(view, _charaScroll, content);
            if (_scrollCharaToCurrent)
            {
                _charaScroll.y = Mathf.Max(0f, _charaAt * rowHeight - view.height * 0.5f);
                _scrollCharaToCurrent = false;
            }

            for (int i = 0; i < _charaIds.Count; i++)
            {
                var row = new Rect(0f, i * rowHeight, content.width, rowHeight);
                if (i == _charaAt)
                {
                    GUI.color = new Color(0.25f, 0.5f, 0.9f, 0.6f);
                    GUI.DrawTexture(row, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                }

                string id = _charaIds[i];
                string name = _labels?.IdolName(id);
                int costumes = _costumes[id].Count;
                string label = name != null ? $"{name}  {id}  ({costumes})" : $"{id}  ({costumes})";
                GUI.Label(new Rect(row.x + 4f, row.y, row.width - 4f, row.height), label);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    _charaAt = i;
                    _costumeAt = 0;
                    _faceAt = 0;
                    _scrollCostumeToCurrent = true;
                    Load();
                }
            }
            GUI.EndScrollView();

            GUI.Label(new Rect(area.x + 6f, area.yMax - 22f, area.width - 12f, 18f),
                $"{_charaIds.Count} idols");
        }

        void DrawCostumeList(Rect area)
        {
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            var costumes = CurrentCostumes();
            string charaId = _charaAt >= 0 && _charaAt < _charaIds.Count ? _charaIds[_charaAt] : null;

            var view = new Rect(area.x + 4f, area.y + 4f, area.width - 8f, area.height - 26f);
            const float rowHeight = 22f;
            var content = new Rect(0f, 0f, view.width - 20f, Mathf.Max(1f, costumes.Count * rowHeight));

            _costumeScroll = GUI.BeginScrollView(view, _costumeScroll, content);
            if (_scrollCostumeToCurrent)
            {
                _costumeScroll.y = Mathf.Max(0f, _costumeAt * rowHeight - view.height * 0.5f);
                _scrollCostumeToCurrent = false;
            }

            for (int i = 0; i < costumes.Count; i++)
            {
                var row = new Rect(0f, i * rowHeight, content.width, rowHeight);
                if (i == _costumeAt)
                {
                    GUI.color = new Color(0.25f, 0.5f, 0.9f, 0.6f);
                    GUI.DrawTexture(row, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                }

                int faces = charaId != null &&
                            _faces.TryGetValue(GroupKey(charaId, costumes[i]), out var list)
                    ? list.Count : 0;
                string label = faces > 0 ? $"{costumes[i]}  ({faces})" : costumes[i];
                GUI.Label(new Rect(row.x + 4f, row.y, row.width - 4f, row.height), label);
                if (GUI.Button(row, GUIContent.none, GUIStyle.none))
                {
                    _costumeAt = i;
                    _faceAt = 0;
                    Load();
                }
            }
            GUI.EndScrollView();

            GUI.Label(new Rect(area.x + 6f, area.yMax - 22f, area.width - 12f, 18f),
                $"{costumes.Count} costumes");
        }

        void DrawSprite(Rect area)
        {
            GUI.color = new Color(0.10f, 0.11f, 0.14f, 0.9f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            var faces = CurrentFaces();
            float strip = faces.Count > 0 ? 28f : 0f;
            var view = new Rect(area.x + 10f, area.y + 10f, area.width - 20f, area.height - 20f - strip);

            if (_baseTex == null)
            {
                GUI.Label(new Rect(view.x, view.y + 8f, view.width, 22f),
                    _baseName != null ? "no texture for " + _baseName : "no sprite open");
                DrawFaceStrip(area, faces);
                return;
            }

            float scale = Mathf.Min(view.width / _baseTex.width, view.height / _baseTex.height);
            float width = _baseTex.width * scale;
            float height = _baseTex.height * scale;
            var canvas = new Rect(view.x + (view.width - width) * 0.5f,
                                  view.y + (view.height - height) * 0.5f,
                                  width, height);

            GUI.DrawTexture(canvas, _baseTex, ScaleMode.StretchToFill, true);

            if (_hairTex != null)
            {
                var hair = new Rect(canvas.x, canvas.y, _hairTex.width * scale, _hairTex.height * scale);
                GUI.DrawTexture(hair, _hairTex, ScaleMode.StretchToFill, true);
            }

            if (_faceTex != null)
            {
                Vector2 at = FaceOffset(_baseTex.width, _baseTex.height, _faceTex.width, _faceTex.height);
                var face = new Rect(canvas.x + at.x * scale, canvas.y + at.y * scale,
                                    _faceTex.width * scale, _faceTex.height * scale);
                GUI.DrawTexture(face, _faceTex, ScaleMode.StretchToFill, true);
            }

            DrawFaceStrip(area, faces);
        }

        void DrawFaceStrip(Rect area, List<string> faces)
        {
            if (faces.Count == 0) return;

            float y = area.yMax - 26f;
            GUI.Label(new Rect(area.x + 10f, y, 36f, 20f), "face");

            float room = area.width - 58f;
            float step = Mathf.Min(38f, room / faces.Count);
            float button = Mathf.Max(8f, Mathf.Min(34f, step - 4f));

            for (int i = 0; i < faces.Count; i++)
            {
                var rect = new Rect(area.x + 48f + i * step, y, button, 20f);
                if (i == _faceAt)
                {
                    GUI.color = new Color(0.25f, 0.5f, 0.9f, 0.6f);
                    GUI.DrawTexture(rect, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                }

                GUI.Label(rect, faces[i]);
                if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                {
                    _faceAt = i;
                    Load();
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Visible = false;

            // These textures belong to bundles this viewer asked for; releasing
            // them one by one leaves everything else the host holds alone.
            foreach (string bundle in _recent) _host.Unload(bundle);
            _recent.Clear();
            _textures.Clear();
            _absent.Clear();

            _baseTex = null;
            _faceTex = null;
            _hairTex = null;
        }

        static string GroupKey(string id, string costume) => id + "_" + costume;

        static int Wrap(int value, int count)
        {
            if (count <= 0) return 0;
            return ((value % count) + count) % count;
        }

        static bool IsNumber(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value)
                if (c < '0' || c > '9') return false;
            return true;
        }

        /// <summary>"2", "002" and "chara_002_00_base" all name chara 002.</summary>
        static string NormalizeId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;

            var digits = new StringBuilder(3);
            foreach (char c in id.Trim())
            {
                if (c >= '0' && c <= '9') digits.Append(c);
                else if (digits.Length > 0) break;
            }
            if (digits.Length == 0) return null;

            while (digits.Length < 3) digits.Insert(0, '0');
            return digits.ToString();
        }

        /// <summary>Value of one <c>"key": number</c> field in a flat JSON row.</summary>
        static bool TryField(string row, string key, out int value)
        {
            value = 0;
            int at = row.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (at < 0) return false;
            at = row.IndexOf(':', at + key.Length + 2);
            if (at < 0) return false;

            at++;
            while (at < row.Length && (row[at] == ' ' || row[at] == '\t')) at++;
            int start = at;
            if (at < row.Length && (row[at] == '-' || row[at] == '+')) at++;
            while (at < row.Length && row[at] >= '0' && row[at] <= '9') at++;
            if (at == start) return false;

            return int.TryParse(row.Substring(start, at - start), NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out value);
        }
    }
}
