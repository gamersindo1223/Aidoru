using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Manifest-driven asset browser over <see cref="BundleIndex"/> with live
    /// search, category filters, and texture preview/PNG export.
    /// </summary>
    public sealed class AssetBrowser : IDisposable
    {
        static readonly string[] Categories =
        {
            "All", "3D", "Cards", "Sprites", "Stories", "Comics", "Audio", "Room", "Other"
        };

        readonly BundleIndex _index;
        readonly BundleHost _host;
        readonly List<BundleInfo> _all;
        readonly List<BundleInfo> _filtered = new List<BundleInfo>();
        readonly List<Texture2D> _previewTextures = new List<Texture2D>();

        string _search = "";
        int _category;
        bool _presentOnly = true;
        int _selected = -1;
        Vector2 _scroll;
        string _previewBundle;
        string _status = "asset browser";

        public AssetBrowser(BundleIndex index, BundleHost host)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _host = host ?? throw new ArgumentNullException(nameof(host));

            _all = new List<BundleInfo>(_index.Count);
            foreach (string name in _index.Names)
                if (_index.TryGet(name, out var info)) _all.Add(info);
            _all.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            ApplyFilter();
        }

        public bool Visible { get; set; }
        public int FilteredCount => _filtered.Count;
        public string Status => _status;

        public void Tick()
        {
            if (!Visible) return;
            if (Input.GetKeyDown(KeyCode.Escape)) Visible = false;
        }

        public void Draw()
        {
            if (!Visible) return;

            GUI.color = new Color(0.05f, 0.06f, 0.09f, 0.96f);
            GUI.DrawTexture(new Rect(0, 56, Screen.width, Screen.height - 56), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUILayout.BeginArea(new Rect(12, 62, Screen.width - 24, Screen.height - 74));

            // Search + category bar
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search:", GUILayout.Width(52));
            string nextSearch = GUILayout.TextField(_search, GUILayout.Width(240));
            bool nextPresent = GUILayout.Toggle(_presentOnly, "Cached only", GUILayout.Width(100));
            if (nextSearch != _search || nextPresent != _presentOnly)
            {
                _search = nextSearch;
                _presentOnly = nextPresent;
                ApplyFilter();
            }
            for (int c = 0; c < Categories.Length; c++)
            {
                string label = c == _category ? $"[{Categories[c]}]" : Categories[c];
                if (GUILayout.Button(label, GUILayout.ExpandWidth(false)))
                {
                    _category = c;
                    ApplyFilter();
                }
            }
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{_filtered.Count:N0} / {_all.Count:N0}");
            if (GUILayout.Button("Close", GUILayout.Width(60))) Visible = false;
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();

            // Left: virtualized list (shows up to 250 matches in scroll view)
            GUILayout.BeginVertical(GUILayout.Width(Mathf.Min(480, Screen.width * 0.45f)));
            _scroll = GUILayout.BeginScrollView(_scroll);
            int limit = Mathf.Min(_filtered.Count, 250);
            for (int i = 0; i < limit; i++)
            {
                var item = _filtered[i];
                string prefix = i == _selected ? "▶ " : (item.Present ? "  " : "✕ ");
                if (GUILayout.Button($"{prefix}{item.Name}  ({item.Size / 1024.0:F0} KB)"))
                {
                    _selected = i;
                    PreviewSelected(item);
                }
            }
            if (_filtered.Count > limit)
                GUILayout.Label($"... {_filtered.Count - limit:N0} more (refine search)");
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            // Right: details + decoded texture preview + PNG export
            GUILayout.BeginVertical();
            if (_selected >= 0 && _selected < _filtered.Count)
            {
                var cur = _filtered[_selected];
                GUILayout.Label($"Name: {cur.Name}");
                GUILayout.Label($"Hash: {cur.Hash}   Size: {cur.Size:N0} B   Present: {cur.Present}");
                GUILayout.BeginHorizontal();
                if (cur.Present && GUILayout.Button("Export Textures (PNG)", GUILayout.Width(180)))
                    ExportPreviewPngs(cur);
                GUILayout.EndHorizontal();

                GUILayout.Label(_status);
                if (_previewTextures.Count > 0)
                {
                    var tex = _previewTextures[0];
                    float maxW = Mathf.Max(128f, Screen.width * 0.48f);
                    float maxH = Mathf.Max(128f, Screen.height - 220f);
                    float scale = Mathf.Min(maxW / tex.width, maxH / tex.height, 2f);
                    GUILayout.Box(tex, GUILayout.Width(tex.width * scale), GUILayout.Height(tex.height * scale));
                }
            }
            else
            {
                GUILayout.Label("Select a bundle on the left to inspect its manifest entry and textures.");
            }
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        void ApplyFilter()
        {
            _filtered.Clear();
            string q = (_search ?? "").Trim();
            foreach (var b in _all)
            {
                if (_presentOnly && !b.Present) continue;
                if (_category != 0 && CategoryOf(b.Name) != _category) continue;
                if (q.Length > 0 && b.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                _filtered.Add(b);
            }
            _selected = _filtered.Count > 0 ? 0 : -1;
            _scroll = Vector2.zero;
        }

        static int CategoryOf(string name)
        {
            if (name.StartsWith("3d_", StringComparison.Ordinal)) return 1;
            if (name.StartsWith(CgssBundles.CardPrefix, StringComparison.Ordinal)) return 2;
            if (name.StartsWith(CgssBundles.SpritePrefix, StringComparison.Ordinal)) return 3;
            if (name.StartsWith("story_", StringComparison.Ordinal)) return 4;
            if (name.StartsWith(CgssBundles.ComicPrefix, StringComparison.Ordinal)) return 5;
            if (name.EndsWith(".acb", StringComparison.Ordinal) || name.EndsWith(".awb", StringComparison.Ordinal)) return 6;
            if (name.StartsWith(CgssBundles.RoomPrefix, StringComparison.Ordinal)) return 7;
            return 8;
        }

        void PreviewSelected(BundleInfo info)
        {
            ClearPreview();
            _previewBundle = info.Name;
            if (!info.Present)
            {
                _status = "not cached on disk";
                return;
            }
            if (!info.Name.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal))
            {
                _status = "non-UnityFS asset (" + Path.GetExtension(info.Name) + ")";
                return;
            }
            var list = _host.Textures(info.Name);
            _previewTextures.AddRange(list);
            _status = $"{list.Count} texture(s)" + (list.Count > 0 ? $" ({list[0].width}x{list[0].height})" : "");
        }

        void ExportPreviewPngs(BundleInfo info)
        {
            string dir = Path.Combine(ViewerPaths.Root, "work", "export_viewer",
                Path.GetFileNameWithoutExtension(info.Name));
            Directory.CreateDirectory(dir);
            int saved = 0;
            foreach (var tex in _previewTextures)
            {
                if (tex == null) continue;
                string outPath = Path.Combine(dir, (tex.name ?? "tex") + ".png");
                File.WriteAllBytes(outPath, tex.EncodeToPNG());
                saved++;
            }
            _status = $"exported {saved} PNG(s) to {dir}";
            Debug.Log($"[browser] {_status}");
        }

        void ClearPreview()
        {
            if (!string.IsNullOrEmpty(_previewBundle))
            {
                _host.Unload(_previewBundle);
                _previewBundle = null;
            }
            _previewTextures.Clear();
        }

        public void Dispose()
        {
            ClearPreview();
        }
    }
}
