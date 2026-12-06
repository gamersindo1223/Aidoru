using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// The picture layer behind a story: the story's title card, its thumbnail,
    /// and a location backdrop.
    ///
    /// The title and thumbnail are ordinary `story_title_&lt;id&gt;` and
    /// `story_thumbnail_&lt;id&gt;` bundles, so no mapping table is needed. The
    /// script names a location ("事務所", "LIVE前") rather than a background
    /// id; those names are matched against the handful of backdrops the game
    /// uses for commu scenes. Any story can cycle every cached backdrop with
    /// B, so an unmapped location still gets a picture.
    /// </summary>
    public sealed class StoryVisuals : IDisposable
    {
        readonly BundleHost _host;
        readonly List<string> _backgrounds = new List<string>();

        Texture2D _title;
        Texture2D _thumbnail;
        Texture2D _background;
        string _backgroundName;
        string _location;
        int _backgroundAt = -1;
        bool _showTitle = true;
        bool _disposed;

        public string Status { get; private set; } = "story art idle";
        public bool HasTitle => _title != null;
        public bool HasThumbnail => _thumbnail != null;
        public string Location => _location;

        public StoryVisuals(BundleIndex index, BundleHost host, string storyArtPath = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));

            // A fixed, small set keeps the first backdrop deterministic. The
            // rest of the cache is only touched when the reader cycles.
            string[] preferred =
            {
                "bg_1002.unity3d", "bg_1003.unity3d", "bg_1004.unity3d",
                "bg_1005.unity3d", "bg_1006.unity3d",
                "bg_2001.unity3d", "bg_2002.unity3d", "bg_2003.unity3d",
            };

            foreach (string name in preferred)
                if (host.Has(name)) _backgrounds.Add(name);

            if (index != null)
            {
                foreach (string name in index.Names)
                {
                    if (!name.StartsWith("bg_", StringComparison.Ordinal) ||
                        !name.EndsWith(".unity3d", StringComparison.Ordinal)) continue;
                    if (!host.Has(name) || _backgrounds.Contains(name)) continue;
                    _backgrounds.Add(name);
                }
            }

            _backgrounds.Sort(StringComparer.Ordinal);
            Debug.Log($"[story-art] {_backgrounds.Count} backdrop(s) available");
        }

        /// <summary>Loads the two art bundles for a story and picks a backdrop.</summary>
        public void SetStory(int storyId, StoryScript script)
        {
            if (_disposed || storyId <= 0) return;

            ReleaseArt();
            _location = FindLocation(script);
            LoadArt(storyId);
            SelectBackdrop(_location);
        }

        /// <summary>Story-mode keys: B cycles backdrops, H hides the title card.</summary>
        public void Tick()
        {
            if (_disposed) return;

            if (Input.GetKeyDown(KeyCode.H)) _showTitle = !_showTitle;
            if (Input.GetKeyDown(KeyCode.B) && _backgrounds.Count > 0)
            {
                int at = _backgroundAt < 0 ? 0 : _backgroundAt + 1;
                SetBackdrop(_backgrounds[at % _backgrounds.Count]);
            }
        }

        /// <summary>Fills the screen behind the dialogue box. Call from OnGUI.</summary>
        public void DrawBackdrop()
        {
            if (_disposed) return;

            var full = new Rect(0, 0, Screen.width, Screen.height);
            GUI.color = Color.black;
            GUI.DrawTexture(full, Texture2D.whiteTexture);
            GUI.color = Color.white;

            if (_background != null)
            {
                GUI.color = new Color(0.78f, 0.80f, 0.86f, 1f);
                GUI.DrawTexture(full, _background, ScaleMode.ScaleAndCrop, false);
                GUI.color = Color.white;
            }

            // The dialogue box sits at the bottom; a soft dark band keeps white
            // text readable over bright backdrops such as the office.
            GUI.color = new Color(0f, 0f, 0f, 0.34f);
            GUI.DrawTexture(new Rect(0, Screen.height * 0.62f, Screen.width, Screen.height * 0.38f),
                            Texture2D.whiteTexture);
            GUI.color = Color.white;

            if (_showTitle && _title != null)
            {
                float width = Mathf.Min(Screen.width - 48f, 900f);
                float height = width * _title.height / Mathf.Max(1f, _title.width);
                GUI.color = new Color(1f, 1f, 1f, 0.94f);
                GUI.DrawTexture(new Rect((Screen.width - width) * 0.5f, 16f, width, height),
                                _title, ScaleMode.ScaleToFit, true);
                GUI.color = Color.white;
            }

            if (_thumbnail != null)
            {
                float width = Mathf.Min(194f, Screen.width * 0.18f);
                float height = width * _thumbnail.height / Mathf.Max(1f, _thumbnail.width);
                var at = new Rect(16f, Screen.height - height - 16f, width, height);
                GUI.color = new Color(0f, 0f, 0f, 0.45f);
                GUI.DrawTexture(new Rect(at.x - 3, at.y - 3, at.width + 6, at.height + 6),
                                Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.DrawTexture(at, _thumbnail, ScaleMode.ScaleToFit, true);
            }
        }

        void LoadArt(int storyId)
        {
            _title = LoadTexture($"story_title_{storyId:D7}.unity3d");
            _thumbnail = LoadTexture($"story_thumbnail_{storyId:D7}.unity3d");

            Status = $"{storyId:D7}  ·  " +
                     (_title != null ? "title " : "no title ") +
                     (_thumbnail != null ? "thumbnail" : "no thumbnail");
            Debug.Log("[story-art] " + Status);
        }

        Texture2D LoadTexture(string name)
        {
            if (!_host.Has(name)) return null;

            try
            {
                var textures = _host.Textures(name);
                return textures.Count > 0 ? textures[0] : null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-art] {name}: {e.Message}");
                return null;
            }
        }

        void SelectBackdrop(string location)
        {
            string preferred = null;
            if (!string.IsNullOrEmpty(location))
            {
                if (location.IndexOf("事務所", StringComparison.Ordinal) >= 0) preferred = "bg_1002.unity3d";
                else if (location.IndexOf("楽屋", StringComparison.Ordinal) >= 0) preferred = "bg_1003.unity3d";
                else if (location.IndexOf("LIVE", StringComparison.OrdinalIgnoreCase) >= 0) preferred = "bg_1004.unity3d";
                else if (location.IndexOf("夜", StringComparison.Ordinal) >= 0) preferred = "bg_2003.unity3d";
                else if (location.IndexOf("夕", StringComparison.Ordinal) >= 0) preferred = "bg_2002.unity3d";
                else if (location.IndexOf("街", StringComparison.Ordinal) >= 0) preferred = "bg_2001.unity3d";
            }

            if (preferred != null && _backgrounds.Contains(preferred))
            {
                SetBackdrop(preferred);
                return;
            }

            SetBackdrop(_backgrounds.Count > 0 ? _backgrounds[0] : null);
        }

        void SetBackdrop(string name)
        {
            if (string.Equals(name, _backgroundName, StringComparison.Ordinal)) return;

            _background = null;
            _backgroundName = name;
            _backgroundAt = name != null ? _backgrounds.IndexOf(name) : -1;

            if (name == null) return;

            try
            {
                var textures = _host.Textures(name);
                if (textures.Count > 0) _background = textures[0];
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-art] {name}: {e.Message}");
            }
        }

        /// <summary>Pulls the first short location label out of the script rows.</summary>
        static string FindLocation(StoryScript script)
        {
            if (script == null) return null;

            foreach (var row in script.Rows)
            {
                if (row.Args == null || row.Args.Length != 1) continue;
                string arg = row.Args[0];
                if (string.IsNullOrEmpty(arg) || arg.Length > 24) continue;
                if (arg.IndexOf('/') >= 0 || arg.IndexOf('\\') >= 0) continue;
                if (arg.StartsWith("voice_", StringComparison.Ordinal) ||
                    arg.StartsWith("bgm/", StringComparison.Ordinal) ||
                    arg.StartsWith("se/", StringComparison.Ordinal)) continue;

                // Dialogue rows carry two arguments; a lone Japanese label is
                // the scene name the game shows above the text.
                bool japanese = false;
                foreach (char c in arg)
                {
                    if (c >= 0x3040 && c <= 0x9FFF) { japanese = true; break; }
                }
                if (japanese) return arg;
            }

            return null;
        }

        void ReleaseArt()
        {
            // The textures belong to BundleHost and are destroyed when their
            // bundle is unloaded; only the references are dropped here.
            _title = null;
            _thumbnail = null;
            _background = null;
            _backgroundName = null;
            _backgroundAt = -1;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseArt();
        }
    }
}
