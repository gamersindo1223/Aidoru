using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// The viewer itself: browse the game's bundle cache, load one, and look at
    /// what is inside it.
    ///
    /// It runs inside the Unity Editor because the game ships Android bundles and
    /// a Windows player refuses any bundle not built for its own platform
    /// ("can't be loaded because it was not built with the right version or build
    /// target"). The Editor loads cross-platform bundles, so this is the only
    /// host that can open the cache as it is.
    /// </summary>
    public sealed class ViewerWindow : EditorWindow
    {
        static readonly string[] Categories =
        {
            "all", "comic_", "card_", "live_", "chara_", "stamp_", "item_",
            "common_", "story_", "event_", "sound_", "movie_",
        };

        BundleIndex _index;
        BundleHost _host;
        string _error;

        int _category = 1; // "comic_": the richest small-content category
        string _search = "";
        List<string> _names = new List<string>();
        bool _namesStale = true;
        Vector2 _listScroll;

        string _current;
        UnityEngine.Object[] _assets = Array.Empty<UnityEngine.Object>();
        Texture2D[] _textures = Array.Empty<Texture2D>();
        int _textureAt;
        Vector2 _detailScroll;
        bool _fit = true;
        bool _autoPicked;

        [MenuItem("CGSS/Viewer %#v")]
        public static void Open()
        {
            // A utility window cannot be docked behind a tab, so launching the
            // project always lands on something visible.
            var w = GetWindow<ViewerWindow>(false, "CGSS Viewer", true);
            w.minSize = new Vector2(760, 460);
            w.Show();
            w.Focus();
            Debug.Log("[viewer] window opened");
        }

        [InitializeOnLoadMethod]
        static void OpenOnFirstLoad()
        {
            // Open once per editor session so launching the project lands on the app.
            if (SessionState.GetBool("CGSSViewer.Opened", false)) return;
            SessionState.SetBool("CGSSViewer.Opened", true);
            EditorApplication.delayCall += Open;
        }

        void EnsureIndex()
        {
            if (_index != null || _error != null) return;
            try
            {
                _index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                _host = new BundleHost(_index);
                Debug.Log($"[viewer] index {_index.Count:N0} bundles from {ViewerPaths.Index}");
            }
            catch (Exception e)
            {
                _error = e.Message;
                Debug.LogException(e);
            }
        }

        void OnDisable()
        {
            ClearCurrent();
            _host?.Dispose();
            _host = null;
            _index = null;
            _namesStale = true;
        }

        void ClearCurrent()
        {
            _textures = Array.Empty<Texture2D>();
            _assets = Array.Empty<UnityEngine.Object>();
            _textureAt = 0;
            if (_current != null) _host?.Unload(_current);
            _current = null;
        }

        /// <summary>Writes the texture being previewed to disk as a PNG.</summary>
        void SavePng(Texture2D tex)
        {
            string dir = ViewerPaths.Root + "/viewer/preview";
            string path = Path.Combine(dir, _current.Replace(".unity3d", "") + ".png");
            if (TextureExport.Save(tex, path))
                Debug.Log($"[viewer] wrote {path} ({tex.width}x{tex.height})");
        }

        void RebuildNames()
        {
            _namesStale = false;
            _names.Clear();
            if (_index == null) return;

            string prefix = Categories[_category];
            bool all = prefix == "all";
            string needle = _search.Trim();

            foreach (var name in _index.Names)
            {
                if (!all && !name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (needle.Length > 0 && name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!_index.TryGet(name, out var info) || !info.Present) continue;
                _names.Add(name);
            }
            _names.Sort(StringComparer.Ordinal);
        }

        void Load(string name)        {
            if (name == _current) return;
            ClearCurrent();
            try
            {
                var bundle = _host.Load(name);
                _assets = bundle.LoadAllAssets();
                _textures = _assets.OfType<Texture2D>()
                    .OrderByDescending(t => (long)t.width * t.height)
                    .ToArray();
                _textureAt = 0;
                _current = name;
                _detailScroll = Vector2.zero;
                Debug.Log($"[viewer] {name}: {_assets.Length} assets, {_textures.Length} textures" +
                          (_textures.Length > 0
                              ? $", first {_textures[0].width}x{_textures[0].height} {_textures[0].format}"
                              : ""));
            }
            catch (Exception e)
            {
                _error = $"{name}: {e.Message}";
                Debug.LogException(e);
            }
        }

        void OnGUI()
        {
            EnsureIndex();

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            int cat = EditorGUILayout.Popup(_category, Categories, EditorStyles.toolbarPopup, GUILayout.Width(90));
            if (cat != _category) { _category = cat; _namesStale = true; }

            string search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.Width(220));
            if (search != _search) { _search = search; _namesStale = true; }

            if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(60))) _namesStale = true;
            GUILayout.FlexibleSpace();
            if (_index != null)
                GUILayout.Label($"{_names.Count:N0} / {_index.Count:N0} bundles", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();

            if (_error != null)
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
                if (GUILayout.Button("Retry")) { _error = null; EnsureIndex(); }
                return;
            }
            if (_index == null) { EditorGUILayout.LabelField("loading index..."); return; }
            if (_namesStale) RebuildNames();

            // Open on something real instead of an empty pane.
            if (_current == null && !_autoPicked && _names.Count > 0)
            {
                _autoPicked = true;
                Load(_names[0]);
                // Also drop a PNG on disk, so the first open leaves evidence that
                // the texture decoded and not just that the bundle parsed.
                if (_textures.Length > 0) SavePng(_textures[0]);
            }

            EditorGUILayout.BeginHorizontal();

            // ---- bundle list -------------------------------------------------
            EditorGUILayout.BeginVertical(GUILayout.Width(280));
            _listScroll = EditorGUILayout.BeginScrollView(_listScroll, "box");
            int drawn = 0;
            foreach (string n in _names)
            {
                // Drawing every row would cost a button per name per repaint;
                // the search box is how you reach the rest.
                if (drawn++ >= 600) { EditorGUILayout.LabelField($"+{_names.Count - 600:N0} more — narrow the search"); break; }
                if (GUILayout.Button(n, n == _current ? "selectionRect" : "Label"))
                    Load(n);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            // ---- preview -----------------------------------------------------
            EditorGUILayout.BeginVertical();
            if (_current == null)
            {
                EditorGUILayout.LabelField("Pick a bundle on the left.", EditorStyles.centeredGreyMiniLabel);
            }
            else
            {
                EditorGUILayout.LabelField(_current, EditorStyles.boldLabel);

                if (_textures.Length > 1)
                {
                    _textureAt = Mathf.Clamp(_textureAt, 0, _textures.Length - 1);
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("<", GUILayout.Width(24))) _textureAt = (_textureAt + _textures.Length - 1) % _textures.Length;
                    EditorGUILayout.LabelField($"texture {_textureAt + 1}/{_textures.Length}", GUILayout.Width(120));
                    if (GUILayout.Button(">", GUILayout.Width(24))) _textureAt = (_textureAt + 1) % _textures.Length;
                    EditorGUILayout.EndHorizontal();
                }

                Texture2D tex = _textures.Length > 0 ? _textures[Mathf.Clamp(_textureAt, 0, _textures.Length - 1)] : null;
                if (tex != null)
                {
                    EditorGUILayout.LabelField($"{tex.width}x{tex.height}  {tex.format}", EditorStyles.miniLabel);

                    Rect area = GUILayoutUtility.GetRect(10, 10000, 10, 10000, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                    if (Event.current.type == EventType.Repaint)
                    {
                        EditorGUI.DrawRect(area, new Color(0.16f, 0.16f, 0.16f));
                        float scale = _fit
                            ? Mathf.Min(area.width / tex.width, area.height / tex.height)
                            : 1f;
                        float w = tex.width * scale, h = tex.height * scale;
                        var r = new Rect(area.x + (area.width - w) * 0.5f, area.y + (area.height - h) * 0.5f, w, h);
                        EditorGUI.DrawPreviewTexture(r, tex, null, ScaleMode.ScaleToFit);
                    }
                    _fit = EditorGUILayout.ToggleLeft("fit to window", _fit, GUILayout.Width(120));
                    if (GUILayout.Button("Save PNG", GUILayout.Width(80))) SavePng(tex);
                }

                _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll, GUILayout.Height(110));
                foreach (var a in _assets)
                {
                    if (a == null) continue;
                    string label = a is Texture2D t ? $"{a.GetType().Name}  {t.width}x{t.height}" : a.GetType().Name;
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.ObjectField(a.name.Length > 0 ? a.name : "(unnamed)", a, a.GetType(), false);
                    GUILayout.Label(label, EditorStyles.miniLabel, GUILayout.Width(140));
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.EndHorizontal();
        }
    }
}
