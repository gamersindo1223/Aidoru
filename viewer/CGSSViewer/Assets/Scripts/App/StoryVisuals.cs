using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Renders the Visual Novel stage for a CGSS story: exact <c>cmd=7</c>
    /// backgrounds (<c>bg_c&lt;id&gt;.unity3d</c> via <c>story_art.json</c>)
    /// and layered 2D character portraits (<c>base</c> + optional <c>hair</c>
    /// + positioned <c>face_NN</c> via <c>chara_face_position.json</c>) with
    /// active-speaker spotlighting, clipped cleanly to the story stage rect.
    /// </summary>
    public sealed class StoryVisuals : IDisposable
    {
        const int SpriteCacheLimit = 48;
        const float FallbackFaceY = 92f;

        [Serializable]
        sealed class FacePosRow
        {
            public int chara_id;
            public int pose;
            public int position_x;
            public int position_y;
        }

        [Serializable]
        sealed class FacePosTable
        {
            public FacePosRow[] rows;
        }

        readonly BundleHost _host;
        readonly List<string> _backgrounds = new List<string>();
        readonly Dictionary<string, string> _bgById = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> _hairByGroup = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<int, Dictionary<int, Vector2Int>> _facePositions =
            new Dictionary<int, Dictionary<int, Vector2Int>>();

        readonly Dictionary<string, Texture2D> _spriteCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        readonly List<string> _spriteLru = new List<string>();
        readonly HashSet<string> _spriteAbsent = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> _pinnedSprites = new HashSet<string>(StringComparer.Ordinal);

        Texture2D _title;
        Texture2D _thumbnail;
        Texture2D _background;
        string _backgroundName;
        string _location;
        int _backgroundAt = -1;
        bool _manualBgOverride;
        bool _disposed;

        public string Status { get; private set; } = "story art idle";
        public bool HasTitle => _title != null;
        public bool HasThumbnail => _thumbnail != null;
        public Texture2D Thumbnail => _thumbnail;
        public string Location => _location;
        public string BackgroundName => _backgroundName;
        public int BackgroundCount => _backgrounds.Count;

        public StoryVisuals(BundleIndex index, BundleHost host, string storyArtPath = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));

            LoadStoryArtMap(storyArtPath);
            LoadFacePositions(Path.Combine(ViewerPaths.Data, "master", "tables", "chara_face_position.json"));

            if (index != null)
            {
                foreach (string name in index.Names)
                {
                    if (!name.EndsWith(".unity3d", StringComparison.Ordinal)) continue;

                    if (name.StartsWith("bg_", StringComparison.Ordinal))
                    {
                        if (host.Has(name)) _backgrounds.Add(name);
                    }
                    else if (name.StartsWith("chara_", StringComparison.Ordinal))
                    {
                        IndexHairBundle(name);
                    }
                }
            }

            _backgrounds.Sort(StringComparer.Ordinal);
            Debug.Log($"[story-art] {_backgrounds.Count} backdrops, {_bgById.Count} bg_id mappings, " +
                      $"{_facePositions.Count} face positions, {_hairByGroup.Count} hair overlays");
        }

        /// <summary>Loads story metadata textures and selects the initial backdrop.</summary>
        public void SetStory(int storyId, StoryScript script)
        {
            if (_disposed || storyId <= 0) return;

            ReleaseStoryArt();
            _manualBgOverride = false;
            _location = FindInitialLocation(script);
            LoadStoryHeaderArt(storyId);

            StoryScript.Line first = script != null && script.Lines.Count > 0 ? script.Lines[0] : null;
            if (first != null && !string.IsNullOrEmpty(first.BackgroundId))
                ApplyBackgroundId(first.BackgroundId);
            else
                SelectFallbackBackdrop(_location);
        }

        /// <summary>Updates the active background and location for the current script line.</summary>
        public void SetLine(StoryScript.Line line)
        {
            if (_disposed || line == null) return;

            if (!string.IsNullOrEmpty(line.Location))
                _location = line.Location;

            if (!_manualBgOverride && !string.IsNullOrEmpty(line.BackgroundId))
                ApplyBackgroundId(line.BackgroundId);
        }

        /// <summary>Cycles manually to the next cached backdrop.</summary>
        public void CycleBackdrop(int step = 1)
        {
            if (_disposed || _backgrounds.Count == 0) return;
            _manualBgOverride = true;
            int at = _backgroundAt < 0 ? 0 : _backgroundAt + step;
            at = ((at % _backgrounds.Count) + _backgrounds.Count) % _backgrounds.Count;
            SetBackdrop(_backgrounds[at]);
        }

        public void ResetAutoBackdrop(StoryScript.Line line)
        {
            _manualBgOverride = false;
            if (line != null && !string.IsNullOrEmpty(line.BackgroundId))
                ApplyBackgroundId(line.BackgroundId);
        }

        /// <summary>
        /// Draws the stage backdrop and 2D character portraits cleanly clipped
        /// inside <paramref name="stageRect"/> (never overlapping the top bar
        /// or side browser). Call from OnGUI.
        /// </summary>
        public void DrawStage(Rect stageRect, StoryScript.Line line, float dialogueReserveHeight)
        {
            if (_disposed || stageRect.width < 10f || stageRect.height < 10f) return;

            GUI.BeginGroup(stageRect);
            var local = new Rect(0f, 0f, stageRect.width, stageRect.height);

            // Base dark canvas
            GUI.color = new Color(0.05f, 0.06f, 0.09f, 1f);
            GUI.DrawTexture(local, Texture2D.whiteTexture);
            GUI.color = Color.white;

            // Background image (ScaleAndCrop preserves aspect ratio without stretching)
            if (_background != null)
            {
                GUI.color = new Color(0.92f, 0.93f, 0.96f, 1f);
                GUI.DrawTexture(local, _background, ScaleMode.ScaleAndCrop, false);
                GUI.color = Color.white;
            }

            // Soft top vignette so top HUD chips stay legible
            GUI.color = new Color(0f, 0f, 0f, 0.30f);
            GUI.DrawTexture(new Rect(0f, 0f, local.width, 46f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            // 2D Character portraits from cmd=2 / cmd=5 / cmd=6 / cmd=20 / cmd=21
            if (line != null && line.Cast != null && line.Cast.Length > 0)
                DrawCast(local, line.Cast, dialogueReserveHeight);

            // Subtle lower scrim behind the dialogue box
            float scrimH = Mathf.Clamp(dialogueReserveHeight + 60f, 180f, local.height * 0.45f);
            GUI.color = new Color(0.02f, 0.03f, 0.06f, 0.36f);
            GUI.DrawTexture(new Rect(0f, local.height - scrimH, local.width, scrimH), Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUI.EndGroup();
        }

        void DrawCast(Rect local, StoryScript.StageChara[] cast, float dialogueReserveHeight)
        {
            bool anyActive = false;
            for (int i = 0; i < cast.Length; i++)
                if (cast[i].IsActive) { anyActive = true; break; }

            _pinnedSprites.Clear();

            // Pass 1: inactive characters in the back; Pass 2: active speaker on top
            for (int pass = 0; pass < 2; pass++)
            {
                bool drawActive = pass == 1;
                for (int i = 0; i < cast.Length; i++)
                {
                    StoryScript.StageChara ch = cast[i];
                    if (ch.IsActive != drawActive) continue;
                    DrawCharacter(local, ch, anyActive, dialogueReserveHeight);
                }
            }
        }

        void DrawCharacter(Rect local, StoryScript.StageChara ch, bool anyActive, float dialogueReserveHeight)
        {
            if (string.IsNullOrEmpty(ch.CharaId)) return;

            int charaNum = int.TryParse(ch.CharaId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cn)
                ? cn : -1;
            string idStr = charaNum >= 0 ? charaNum.ToString("D3", CultureInfo.InvariantCulture) : ch.CharaId;
            int costumeNum = Mathf.Max(0, ch.Costume);
            string cosStr = costumeNum.ToString("D2", CultureInfo.InvariantCulture);

            string baseBundle = $"chara_{idStr}_{cosStr}_base.unity3d";
            Texture2D baseTex = LoadSpriteTexture(baseBundle);
            if (baseTex == null && costumeNum != 0)
            {
                costumeNum = 0;
                cosStr = "00";
                baseBundle = $"chara_{idStr}_00_base.unity3d";
                baseTex = LoadSpriteTexture(baseBundle);
            }
            if (baseTex == null) return;
            _pinnedSprites.Add(baseBundle);

            Texture2D hairTex = null;
            if (_hairByGroup.TryGetValue(idStr + "_" + cosStr, out string hairBundle))
            {
                hairTex = LoadSpriteTexture(hairBundle);
                if (hairTex != null) _pinnedSprites.Add(hairBundle);
            }

            // Face 0 is baked into _base; faces 1..N overlay chara_<id>_<cos>_face_<face:D2>
            Texture2D faceTex = null;
            if (ch.Face > 0)
            {
                string faceBundle = $"chara_{idStr}_{cosStr}_face_{ch.Face:D2}.unity3d";
                faceTex = LoadSpriteTexture(faceBundle);
                if (faceTex != null) _pinnedSprites.Add(faceBundle);
            }

            float availH = Mathf.Max(280f, local.height - 24f);
            float baseHeight = Mathf.Clamp(availH * 0.85f, 350f, 690f);
            float focusScale = ch.IsActive ? 1.035f : 0.985f;
            float scale = (baseHeight * focusScale) / Mathf.Max(1f, baseTex.height);

            float drawW = baseTex.width * scale;
            float drawH = baseTex.height * scale;

            float slotFrac = SlotFraction(ch.Slot);
            float cx = local.width * slotFrac;
            // Anchor waist/thigh-cut 2D sprites flush to the bottom edge of the stage so no cut seam floats beside the dialogue box
            float bottomY = local.height + 6f;
            float topY = Mathf.Max(12f, bottomY - drawH);

            var canvas = new Rect(cx - drawW * 0.5f, topY, drawW, drawH);

            Color tint = (!anyActive || ch.IsActive)
                ? Color.white
                : new Color(0.66f, 0.68f, 0.74f, 1f);

            GUI.color = tint;
            GUI.DrawTexture(canvas, baseTex, ScaleMode.StretchToFill, true);

            if (hairTex != null)
            {
                var hairRect = new Rect(canvas.x, canvas.y, hairTex.width * scale, hairTex.height * scale);
                GUI.DrawTexture(hairRect, hairTex, ScaleMode.StretchToFill, true);
            }

            if (faceTex != null)
            {
                Vector2 offset = FaceOffset(charaNum, costumeNum, baseTex.width, baseTex.height, faceTex.width, faceTex.height);
                var faceRect = new Rect(canvas.x + offset.x * scale, canvas.y + offset.y * scale,
                                        faceTex.width * scale, faceTex.height * scale);
                GUI.DrawTexture(faceRect, faceTex, ScaleMode.StretchToFill, true);
            }
            GUI.color = Color.white;
        }

        Vector2 FaceOffset(int charaNum, int costumeNum, float canvasW, float canvasH, float faceW, float faceH)
        {
            if (charaNum >= 0 &&
                _facePositions.TryGetValue(charaNum, out var poses) &&
                (poses.TryGetValue(costumeNum, out Vector2Int pos) || poses.TryGetValue(0, out pos)))
            {
                return new Vector2(canvasW * 0.5f + pos.x - faceW * 0.5f,
                                   canvasH - pos.y - faceH * 0.5f);
            }
            return new Vector2((canvasW - faceW) * 0.5f, FallbackFaceY);
        }

        static float SlotFraction(string slot)
        {
            switch (slot)
            {
                case "LL": return 0.14f;
                case "L":  return 0.24f;
                case "LC": return 0.35f;
                case "C":  return 0.50f;
                case "RC": return 0.65f;
                case "R":  return 0.76f;
                case "RR": return 0.86f;
                default:   return 0.50f;
            }
        }

        void ApplyBackgroundId(string bgId)
        {
            if (string.IsNullOrEmpty(bgId)) return;

            if (_bgById.TryGetValue(bgId, out string mapped) && _host.Has(mapped))
            {
                SetBackdrop(mapped);
                return;
            }

            string directC = $"bg_c{bgId}.unity3d";
            if (_host.Has(directC))
            {
                SetBackdrop(directC);
                return;
            }

            string direct = $"bg_{bgId}.unity3d";
            if (_host.Has(direct))
            {
                SetBackdrop(direct);
                return;
            }

            if (_background == null)
                SelectFallbackBackdrop(_location);
        }

        void SelectFallbackBackdrop(string location)
        {
            string preferred = null;
            if (!string.IsNullOrEmpty(location))
            {
                if (location.IndexOf("事務所", StringComparison.Ordinal) >= 0) preferred = "bg_c3011.unity3d";
                else if (location.IndexOf("レッスン", StringComparison.Ordinal) >= 0) preferred = "bg_c3041.unity3d";
                else if (location.IndexOf("楽屋", StringComparison.Ordinal) >= 0) preferred = "bg_c3134.unity3d";
                else if (location.IndexOf("LIVE", StringComparison.OrdinalIgnoreCase) >= 0) preferred = "bg_c3241.unity3d";
            }

            if (preferred != null && _host.Has(preferred))
            {
                SetBackdrop(preferred);
                return;
            }

            if (_host.Has("bg_c3011.unity3d"))
            {
                SetBackdrop("bg_c3011.unity3d");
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

        Texture2D LoadSpriteTexture(string bundle)
        {
            if (string.IsNullOrEmpty(bundle)) return null;
            if (_spriteCache.TryGetValue(bundle, out Texture2D cached))
            {
                TouchSprite(bundle);
                return cached;
            }
            if (_spriteAbsent.Contains(bundle)) return null;
            if (!_host.Has(bundle))
            {
                _spriteAbsent.Add(bundle);
                return null;
            }

            Texture2D tex = null;
            try
            {
                var list = _host.Textures(bundle);
                if (list != null && list.Count > 0) tex = list[0];
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-art] sprite {bundle}: {e.Message}");
            }

            if (tex == null)
            {
                _spriteAbsent.Add(bundle);
                return null;
            }

            _spriteCache[bundle] = tex;
            _spriteLru.Add(bundle);
            TrimSpriteCache();
            return tex;
        }

        void TouchSprite(string bundle)
        {
            int idx = _spriteLru.IndexOf(bundle);
            if (idx < 0 || idx == _spriteLru.Count - 1) return;
            _spriteLru.RemoveAt(idx);
            _spriteLru.Add(bundle);
        }

        void TrimSpriteCache()
        {
            while (_spriteLru.Count > SpriteCacheLimit)
            {
                int victim = -1;
                for (int i = 0; i < _spriteLru.Count; i++)
                {
                    if (!_pinnedSprites.Contains(_spriteLru[i]))
                    {
                        victim = i;
                        break;
                    }
                }
                if (victim < 0) return;

                string b = _spriteLru[victim];
                _spriteLru.RemoveAt(victim);
                _spriteCache.Remove(b);
                _host.Unload(b);
            }
        }

        void LoadStoryHeaderArt(int storyId)
        {
            _title = LoadTextureOnce($"story_title_{storyId:D7}.unity3d");
            _thumbnail = LoadTextureOnce($"story_thumbnail_{storyId:D7}.unity3d");

            Status = $"{storyId:D7}  ·  " +
                     (_title != null ? "title " : "no title ") +
                     (_thumbnail != null ? "thumbnail" : "no thumbnail");
            Debug.Log("[story-art] " + Status);
        }

        Texture2D LoadTextureOnce(string name)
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

        void LoadStoryArtMap(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                string raw = File.ReadAllText(path);
                int keyAt = raw.IndexOf("\"background_ids\"", StringComparison.Ordinal);
                if (keyAt < 0) return;
                int open = raw.IndexOf('{', keyAt);
                if (open < 0) return;
                int close = raw.IndexOf('}', open);
                if (close < 0) return;

                string body = raw.Substring(open + 1, close - open - 1);
                var rx = new Regex("\"([^\"]+)\"\\s*:\\s*\"([^\"]+)\"");
                foreach (Match m in rx.Matches(body))
                    _bgById[m.Groups[1].Value] = m.Groups[2].Value;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-art] {path}: {e.Message}");
            }
        }

        void LoadFacePositions(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                string raw = File.ReadAllText(path);
                var table = JsonUtility.FromJson<FacePosTable>("{\"rows\":" + raw + "}");
                if (table?.rows == null) return;
                for (int i = 0; i < table.rows.Length; i++)
                {
                    FacePosRow r = table.rows[i];
                    if (r == null) continue;
                    if (!_facePositions.TryGetValue(r.chara_id, out var poses))
                        _facePositions[r.chara_id] = poses = new Dictionary<int, Vector2Int>();
                    poses[r.pose] = new Vector2Int(r.position_x, r.position_y);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[story-art] {path}: {e.Message}");
            }
        }

        void IndexHairBundle(string name)
        {
            // chara_<id>_<costume>_hair[_...].unity3d
            string stem = name.Substring(0, name.Length - ".unity3d".Length);
            string[] parts = stem.Split('_');
            if (parts.Length < 4 || parts[3] != "hair") return;
            string group = parts[1] + "_" + parts[2];
            if (!_hairByGroup.TryGetValue(group, out string best) || string.CompareOrdinal(name, best) < 0)
                _hairByGroup[group] = name;
        }

        static string FindInitialLocation(StoryScript script)
        {
            if (script == null) return null;
            for (int i = 0; i < script.Lines.Count; i++)
                if (!string.IsNullOrEmpty(script.Lines[i].Location))
                    return script.Lines[i].Location;
            return null;
        }

        void ReleaseStoryArt()
        {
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
            ReleaseStoryArt();
            for (int i = 0; i < _spriteLru.Count; i++)
                _host.Unload(_spriteLru[i]);
            _spriteLru.Clear();
            _spriteCache.Clear();
            _spriteAbsent.Clear();
            _pinnedSprites.Clear();
        }
    }
}
