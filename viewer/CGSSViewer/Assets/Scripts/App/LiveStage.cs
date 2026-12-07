using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CGSSViewer.App
{
    /// <summary>
    /// Drives a CGSS 3D Live MV: 1-to-5 idol unit formation on <c>CharacterStandPos</c>,
    /// multi-slot choreography (<c>an_chr_sonXXXX_{0:D2}_legacy</c>), multi-material
    /// 3D concert stage reconstruction, and 60fps <c>Cutt</c> director camera timeline.
    /// </summary>
    public sealed class LiveStage : IDisposable
    {
        public sealed class Song
        {
            public int Id;
            public int MusicId;
            public string Cutt;
            public string Camera;
            public string Motion;
            public int Background;
            public int CharaMotionNum = 1;

            public string Label => Id + "  " + Cutt;
        }

        struct DancerTrack
        {
            public GameObject Body;
            public Transform Anchor;
            public Animation Anim;
            public AnimationState State;
            public AnimationClip Clip;
        }

        static readonly string[] StandSlotNames = { "Center", "Left1", "Right1", "Left2", "Right2" };
        static readonly Vector3[] DefaultStandOffsets =
        {
            new Vector3(0f, 0f, 0f),
            new Vector3(1.5f, 0f, -1.0f),
            new Vector3(-1.5f, 0f, -1.0f),
            new Vector3(3.0f, 0f, -2.0f),
            new Vector3(-3.0f, 0f, -2.0f),
        };

        readonly BundleHost _host;
        readonly BundleIndex _index;
        readonly List<DancerTrack> _dancers = new List<DancerTrack>(5);
        readonly List<Transform> _dancerRoots = new List<Transform>(5);
        readonly List<GameObject> _anchors = new List<GameObject>(5);
        readonly List<Material> _stageMaterials = new List<Material>();

        AnimationClip _primaryClip;
        bool _playing;

        GameObject _stage;
        Animation _stageAnim;
        AnimationState _cameraState;
        Transform _cameraPos;
        Transform _cameraLook;
        GameObject _cameraRoot;
        AnimationClip _cameraClip;
        PlayableGraph _cameraGraph;
        AnimationClipPlayable _cameraPlayable;
        CuttTimeline _cuttTimeline;

        public bool HasStage => _stage != null;
        public bool HasDirectorCamera => _cuttTimeline != null && _cuttTimeline.HasCamera;
        public GameObject StageRoot => _stage;
        public int ActiveDancerCount => _dancers.Count;

        public IReadOnlyList<Song> Songs { get; private set; } = Array.Empty<Song>();
        public Song Current { get; private set; }
        public float Time { get; private set; }
        public float Length => _primaryClip == null ? 0f : _primaryClip.length;
        public string ClipName => _primaryClip != null ? _primaryClip.name : null;
        public bool Playing => _playing;
        public bool Loop { get; set; } = true;
        public float Speed { get; set; } = 1f;
        public string Error { get; private set; }

        public LiveStage(BundleIndex index, BundleHost host)
        {
            _index = index;
            _host = host;
        }

        public bool LoadCatalog()
        {
            Error = null;
            var bundle = _host.Load(CgssBundles.LiveTableBundle);
            if (bundle == null)
            {
                Error = "3d_live.unity3d: will not load";
                return false;
            }

            var text = bundle.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
            if (text == null)
            {
                Error = "3d_live.unity3d: no song table inside";
                return false;
            }

            var songs = new List<Song>();
            var lines = text.text.Split('\n');
            if (lines.Length < 2)
            {
                Error = "song table is empty";
                return false;
            }

            var columns = Split(lines[0]);
            int Column(string name)
            {
                for (int i = 0; i < columns.Count; i++)
                    if (string.Equals(columns[i].Trim(), name, StringComparison.OrdinalIgnoreCase)) return i;
                return -1;
            }

            int ColumnLike(params string[] parts)
            {
                for (int i = 0; i < columns.Count; i++)
                {
                    string name = columns[i].Trim();
                    bool all = true;
                    foreach (string part in parts)
                        if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) { all = false; break; }
                    if (all) return i;
                }
                return -1;
            }

            int id = Column("id"), cutt = Column("cutt"), camera = Column("camera"),
                motion = Column("chara_motion"), background = Column("bg"),
                motionNumCol = Column("CharaMotionNum");
            int music = ColumnLike("music", "id");
            if (music < 0) music = id;
            if (id < 0 || cutt < 0 || motion < 0)
            {
                Error = "song table has no id/cutt/chara_motion columns";
                return false;
            }

            foreach (string line in lines.Skip(1))
            {
                if (line.Trim().Length == 0) continue;
                var cells = Split(line);
                if (cells.Count <= Math.Max(id, Math.Max(cutt, motion))) continue;
                if (!int.TryParse(cells[id].Trim(), out int songId)) continue;

                string cuttName = cells[cutt].Trim();
                string motionName = cells[motion].Trim();
                if (cuttName.Length == 0 || motionName.Length == 0) continue;

                int musicId = 0;
                if (music >= 0 && music < cells.Count &&
                    int.TryParse(cells[music].Trim(), out int parsedMusic)) musicId = parsedMusic;

                int motCount = 1;
                if (motionNumCol >= 0 && motionNumCol < cells.Count &&
                    int.TryParse(cells[motionNumCol].Trim(), out int parsedMot) && parsedMot > 1)
                    motCount = parsedMot;

                songs.Add(new Song
                {
                    Id = songId,
                    MusicId = musicId,
                    Cutt = cuttName,
                    Camera = camera >= 0 && camera < cells.Count ? cells[camera].Trim() : "",
                    Motion = motionName,
                    Background = background >= 0 && background < cells.Count &&
                                 int.TryParse(cells[background].Trim(), out int bg) ? bg : 0,
                    CharaMotionNum = motCount,
                });
            }

            songs.Sort((a, b) => a.Id.CompareTo(b.Id));
            Songs = songs;
            if (songs.Count == 0)
            {
                Error = "song table had no usable rows";
                return false;
            }

            return true;
        }

        static List<string> Split(string line)
        {
            var cells = new List<string>();
            bool quoted = false;
            var cell = new System.Text.StringBuilder();
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (c == ',' && !quoted) { cells.Add(cell.ToString()); cell.Clear(); continue; }
                if (c == '\r') continue;
                cell.Append(c);
            }
            cells.Add(cell.ToString());
            return cells;
        }

        public bool Play(Song song, GameObject body)
        {
            if (body == null) { Error = "no body to dance"; return false; }
            return PlayFormation(song, new[] { body });
        }

        /// <summary>
        /// Plays choreography across 1..5 formation dancers (Center, Left1, Right1, Left2, Right2).
        /// </summary>
        public bool PlayFormation(Song song, IReadOnlyList<GameObject> bodies)
        {
            Error = null;
            StopDancers();

            if (song == null) { Error = "no song"; return false; }
            if (bodies == null || bodies.Count == 0 || bodies[0] == null)
            {
                Error = "no body to dance";
                return false;
            }

            var primaryClip = LoadMotionClipForSlot(song, 0, out string primaryErr);
            if (primaryClip == null)
            {
                Error = primaryErr ?? "could not load dance motion";
                return false;
            }

            _primaryClip = primaryClip;
            var standMap = StandOffsetsMap();

            for (int i = 0; i < bodies.Count && i < 5; i++)
            {
                var body = bodies[i];
                if (body == null)
                {
                    _dancerRoots.Add(null);
                    continue;
                }

                var clip = i == 0 ? primaryClip : (LoadMotionClipForSlot(song, i, out _) ?? primaryClip);

                var anchorGo = new GameObject($"StandAnchor_{StandSlotNames[i]}");
                if (_stage != null) anchorGo.transform.SetParent(_stage.transform, false);
                _anchors.Add(anchorGo);

                body.transform.SetParent(anchorGo.transform, false);
                body.transform.localPosition = Vector3.zero;
                body.transform.localRotation = Quaternion.identity;

                var anim = body.GetComponent<Animation>();
                if (anim == null) anim = body.AddComponent<Animation>();
                anim.playAutomatically = false;
                anim.wrapMode = Loop ? WrapMode.Loop : WrapMode.ClampForever;
                string stateName = "live_" + i;
                anim.AddClip(clip, stateName);
                anim.Play(stateName);

                var state = anim[stateName];
                state.time = 0f;
                state.speed = Mathf.Clamp(Speed, 0.1f, 4f);
                anim.Sample();

                // Determine whether multi-slot clip already bakes world X offset into Position bone
                bool worldBaked = false;
                if (i > 0 && clip != primaryClip)
                {
                    var posBone = body.transform.Find("Position");
                    if (posBone != null && (Mathf.Abs(posBone.localPosition.x) > 0.35f || Mathf.Abs(posBone.localPosition.z) > 0.35f))
                        worldBaked = true;
                }

                Vector3 standOffset = worldBaked
                    ? Vector3.zero
                    : (standMap.TryGetValue(StandSlotNames[i], out Vector3 fromRig) ? fromRig : DefaultStandOffsets[i]);
                anchorGo.transform.localPosition = standOffset;

                _dancers.Add(new DancerTrack
                {
                    Body = body,
                    Anchor = anchorGo.transform,
                    Anim = anim,
                    State = state,
                    Clip = clip,
                });
                _dancerRoots.Add(body.transform);
            }

            _cuttTimeline?.ClearBoneCache();
            _playing = true;
            Current = song;
            Time = 0f;
            return true;
        }

        /// <summary>Re-applies CharacterStandPos offsets after LoadStage instantiates the Cutt rig.</summary>
        public void SyncFormationToStage()
        {
            if (_dancers.Count == 0) return;
            var standMap = StandOffsetsMap();
            for (int i = 0; i < _dancers.Count && i < StandSlotNames.Length; i++)
            {
                var d = _dancers[i];
                if (d.Anchor == null) continue;
                if (_stage != null && d.Anchor.parent != _stage.transform)
                    d.Anchor.SetParent(_stage.transform, false);

                bool worldBaked = false;
                if (i > 0 && d.Clip != _primaryClip && d.Body != null)
                {
                    var posBone = d.Body.transform.Find("Position");
                    if (posBone != null && (Mathf.Abs(posBone.localPosition.x) > 0.35f || Mathf.Abs(posBone.localPosition.z) > 0.35f))
                        worldBaked = true;
                }

                d.Anchor.localPosition = worldBaked
                    ? Vector3.zero
                    : (standMap.TryGetValue(StandSlotNames[i], out Vector3 fromRig) ? fromRig : DefaultStandOffsets[i]);
            }
            _cuttTimeline?.ClearBoneCache();
        }

        AnimationClip LoadMotionClipForSlot(Song song, int slotIndex, out string err)
        {
            err = null;
            var candidates = new List<string>(2);
            if (song.Motion.IndexOf("{0", StringComparison.Ordinal) >= 0)
            {
                int wanted = Mathf.Clamp(slotIndex + 1, 1, Mathf.Max(1, song.CharaMotionNum));
                try
                {
                    candidates.Add(string.Format(CultureInfo.InvariantCulture, song.Motion, wanted));
                    if (wanted != 1)
                        candidates.Add(string.Format(CultureInfo.InvariantCulture, song.Motion, 1));
                }
                catch (FormatException)
                {
                    candidates.Add(song.Motion);
                }
            }
            else
            {
                candidates.Add(song.Motion);
            }

            foreach (string mot in candidates)
            {
                string bundleName = CgssBundles.CuttPrefix + mot + CgssBundles.Unity3dExt;
                if (!_index.TryGet(bundleName, out var info) || !info.Present)
                {
                    err ??= bundleName + ": not in cache";
                    continue;
                }

                try
                {
                    var bundle = _host.Load(bundleName);
                    var clip = bundle?.LoadAllAssets().OfType<AnimationClip>().FirstOrDefault();
                    if (clip != null) return clip;
                    err ??= bundleName + ": no AnimationClip inside";
                }
                catch (Exception e)
                {
                    err ??= bundleName + ": " + e.Message;
                }
            }
            return null;
        }

        Dictionary<string, Vector3> StandOffsetsMap()
        {
            var map = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
            if (_stage == null) return map;
            var stand = _stage.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "CharacterStandPos");
            if (stand == null) return map;
            for (int i = 0; i < stand.childCount; i++)
            {
                var child = stand.GetChild(i);
                map[child.name] = child.localPosition;
            }
            return map;
        }

        public void Pause() => _playing = false;

        public void Resume() => _playing = true;

        public void Seek(float time)
        {
            if (_dancers.Count == 0 || _primaryClip == null) return;
            Time = Mathf.Clamp(time, 0f, _primaryClip.length);
            for (int i = 0; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Anim == null || d.State == null) continue;
                d.State.time = Mathf.Clamp(Time, 0f, d.Clip != null ? d.Clip.length : Time);
                d.Anim.Sample();
            }
            TickCamera();
        }

        public void Tick(float delta)
        {
            if (_dancers.Count == 0 || _primaryClip == null) return;

            var wrap = Loop ? WrapMode.Loop : WrapMode.ClampForever;
            float spd = _playing ? Mathf.Clamp(Speed, 0.1f, 4f) : 0f;

            var primary = _dancers[0];
            if (primary.Anim != null && primary.State != null)
            {
                primary.Anim.wrapMode = wrap;
                primary.State.speed = spd;
                if (!Loop && _playing && primary.State.time >= _primaryClip.length)
                {
                    _playing = false;
                    spd = 0f;
                    primary.State.speed = 0f;
                }
                Time = primary.State.time;
            }

            for (int i = 1; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Anim == null || d.State == null) continue;
                d.Anim.wrapMode = wrap;
                d.State.speed = spd;
                if (Mathf.Abs(d.State.time - Time) > 0.04f)
                    d.State.time = Mathf.Repeat(Time, Mathf.Max(0.01f, d.Clip.length));
            }

            TickCamera();
        }

        void StopDancers()
        {
            for (int i = 0; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Body != null && d.Anchor != null && d.Body.transform.parent == d.Anchor)
                {
                    d.Body.transform.SetParent(null, false);
                    d.Body.transform.position = Vector3.zero;
                    d.Body.transform.rotation = Quaternion.identity;
                }
                if (d.Anim != null)
                {
                    d.Anim.Stop();
                    UnityEngine.Object.Destroy(d.Anim);
                }
            }
            _dancers.Clear();
            _dancerRoots.Clear();

            foreach (var a in _anchors)
                if (a != null) UnityEngine.Object.Destroy(a);
            _anchors.Clear();

            _primaryClip = null;
            _playing = false;
        }

        public void Stop()
        {
            StopDancers();
            Current = null;
            Time = 0f;
        }

        public bool LoadStage(Song song)
        {
            ClearStage();
            if (song == null) return false;

            string cuttBundle = CuttBundle(song);
            var rigBundle = TryLoad(cuttBundle);
            var rigPrefab = rigBundle?.LoadAllAssets().OfType<GameObject>().FirstOrDefault();
            if (rigPrefab != null)
            {
                _stage = UnityEngine.Object.Instantiate(rigPrefab);
                _stage.name = "live rig";
                foreach (var renderer in _stage.GetComponentsInChildren<Renderer>(true))
                    renderer.enabled = false;

                _cameraRoot = _stage;
                _cameraPos = Descend(_stage.transform, "CameraRig", "Positions");
                _cameraLook = Descend(_stage.transform, "CameraRig", "LookAt");
                LoadCameraClip(song);
            }

            // Parse the 60fps Cutt director camera timeline straight from 3d_cutt_*.unity3d
            try
            {
                byte[] cuttPlain = _host.ReadPlainUnityFs(cuttBundle);
                _cuttTimeline = CuttTimeline.TryParse(cuttPlain);
                if (_cuttTimeline != null && _cuttTimeline.HasCamera)
                {
                    Debug.Log($"[cutt] {cuttBundle}: {_cuttTimeline.PosKeys.Count} pos, " +
                              $"{_cuttTimeline.LookAtKeys.Count} look, {_cuttTimeline.FovKeys.Count} fov, " +
                              $"{_cuttTimeline.RollKeys.Count} roll keys");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[cutt] {cuttBundle}: {e.Message}");
            }

            // Prefer Rich (_hq) stage geometry & textures when cached
            string hqStage = $"{CgssBundles.StagePrefix}{song.Background:D4}_hq{CgssBundles.Unity3dExt}";
            string sdStage = $"{CgssBundles.StagePrefix}{song.Background:D4}{CgssBundles.Unity3dExt}";
            string rawStage = $"{CgssBundles.StagePrefix}{song.Background}{CgssBundles.Unity3dExt}";
            string stageName = _host.Has(hqStage) ? hqStage : (_host.Has(sdStage) ? sdStage : rawStage);

            var stageBundle = TryLoad(stageName);
            var stagePrefab = stageBundle?.LoadAllAssets().OfType<GameObject>().FirstOrDefault();
            if (stagePrefab != null)
            {
                var geometry = UnityEngine.Object.Instantiate(stagePrefab);
                geometry.name = "live stage " + song.Background;

                RemapStageMaterials(geometry, stageName);

                if (_stage == null) _stage = geometry;
                else geometry.transform.SetParent(_stage.transform, false);
            }

            SyncFormationToStage();
            return _stage != null;
        }

        void RemapStageMaterials(GameObject stageGeometry, string stageBundleName)
        {
            var textures = _host.Textures(stageBundleName);
            Dictionary<string, CuttTimeline.StageMatInfo> matInfos;
            try
            {
                matInfos = CuttTimeline.ReadStageMaterials(_host.ReadPlainUnityFs(stageBundleName));
            }
            catch (Exception)
            {
                matInfos = new Dictionary<string, CuttTimeline.StageMatInfo>(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var renderer in stageGeometry.GetComponentsInChildren<Renderer>(true))
            {
                var origMats = renderer.sharedMaterials;
                int count = origMats != null && origMats.Length > 0 ? origMats.Length : 1;
                var rebuilt = new Material[count];
                bool hideRenderer = false;

                for (int i = 0; i < count; i++)
                {
                    Material orig = origMats != null && i < origMats.Length ? origMats[i] : null;
                    string matName = CleanMatName(orig != null ? orig.name : renderer.name);
                    matInfos.TryGetValue(matName, out var info);

                    string shaderLow = (info.ShaderName ?? "").ToLowerInvariant();
                    string matLow = matName.ToLowerInvariant();

                    if (shaderLow.Contains("confettinotex") || matLow.Contains("confetti"))
                    {
                        hideRenderer = true;
                        rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        _stageMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    Texture2D tex = MatchStageTexture(textures, orig, info, matName);
                    Color tint = info.Name != null ? info.Tint : Color.white;

                    bool isAdditive = shaderLow.Contains("addlight") || shaderLow.Contains("additive")
                        || matLow.Contains("washlight") || matLow.Contains("footlight")
                        || matLow.Contains("mirrorscan") || matLow.Contains("cilinglight")
                        || matLow.Contains("ceilinglight") || matLow.Contains("laser")
                        || matLow.Contains("flare") || matLow.Contains("shaft");

                    bool isMirror = shaderLow.Contains("mirrorreflection") || matLow.EndsWith("_mirror", StringComparison.Ordinal);
                    bool isShadow = shaderLow.Contains("shadow") || matLow.EndsWith("_shadow", StringComparison.Ordinal);

                    Material mat;
                    if (isAdditive)
                    {
                        Color beamColor = new Color(tint.r, tint.g, tint.b, Mathf.Clamp(tint.a * 0.42f, 0.12f, 0.55f));
                        mat = CharacterBuilder.NewAdditiveMaterial(tex, beamColor);
                    }
                    else if (isMirror)
                    {
                        mat = CharacterBuilder.NewTintedMaterial(tex, new Color(0.14f, 0.16f, 0.22f, 1f), false);
                    }
                    else if (isShadow)
                    {
                        hideRenderer = true;
                        mat = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                    }
                    else
                    {
                        mat = CharacterBuilder.NewTintedMaterial(tex, tint, false);
                    }

                    mat.name = matName;
                    _stageMaterials.Add(mat);
                    rebuilt[i] = mat;
                }

                renderer.sharedMaterials = rebuilt;
                if (hideRenderer) renderer.enabled = false;
            }
        }

        static string CleanMatName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            const string inst = " (Instance)";
            return raw.EndsWith(inst, StringComparison.Ordinal)
                ? raw.Substring(0, raw.Length - inst.Length)
                : raw;
        }

        static Texture2D MatchStageTexture(IReadOnlyList<Texture2D> textures, Material orig,
                                           CuttTimeline.StageMatInfo info, string matName)
        {
            if (textures == null || textures.Count == 0) return null;

            string wanted = !string.IsNullOrEmpty(info.MainTexName) ? info.MainTexName
                : (!string.IsNullOrEmpty(info.FilterTexName) ? info.FilterTexName
                : (orig != null && orig.mainTexture != null ? orig.mainTexture.name : null));

            if (!string.IsNullOrEmpty(wanted))
            {
                var exact = textures.FirstOrDefault(t => t != null &&
                    string.Equals(t.name, wanted, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            // Heuristic suffix match: mt_stg_4032_Default_B -> tx_stg_4032_B
            string lowMat = matName.ToLowerInvariant();
            if (lowMat.EndsWith("_b", StringComparison.Ordinal))
            {
                var bTex = textures.FirstOrDefault(t => t != null && t.name.EndsWith("_B", StringComparison.OrdinalIgnoreCase));
                if (bTex != null) return bTex;
            }
            if (lowMat.EndsWith("_a", StringComparison.Ordinal))
            {
                var aTex = textures.FirstOrDefault(t => t != null && t.name.EndsWith("_A", StringComparison.OrdinalIgnoreCase));
                if (aTex != null) return aTex;
            }

            // Prefer primary stage atlas (largest non-reticulation/non-scan texture)
            return textures
                       .Where(t => t != null &&
                                   t.name.IndexOf("reticulation", StringComparison.OrdinalIgnoreCase) < 0 &&
                                   t.name.IndexOf("mirrorscan", StringComparison.OrdinalIgnoreCase) < 0)
                       .OrderByDescending(t => (long)t.width * t.height)
                       .FirstOrDefault()
                   ?? textures.FirstOrDefault(t => t != null);
        }

        public bool CameraPose(out Vector3 position, out Quaternion rotation)
        {
            return CameraPose(out position, out rotation, out _);
        }

        public bool CameraPose(out Vector3 position, out Quaternion rotation, out float fov)
        {
            fov = 26f;
            if (_cuttTimeline != null && _cuttTimeline.HasCamera &&
                _cuttTimeline.Evaluate(Time, _dancerRoots, _stage != null ? _stage.transform : null,
                                       out position, out rotation, out fov))
            {
                return true;
            }

            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (_cameraPos == null) return false;

            position = _cameraPos.position;
            Vector3 look = _cameraLook != null ? _cameraLook.position : Vector3.zero;
            Vector3 forward = look - position;
            if (forward.sqrMagnitude < 1e-5f) return false;

            rotation = Quaternion.LookRotation(forward, Vector3.up);
            return true;
        }

        void LoadCameraClip(Song song)
        {
            if (string.IsNullOrEmpty(song.Camera)) return;

            var bundle = TryLoad(CgssBundles.CuttCamPrefix + song.Camera + CgssBundles.Unity3dExt);
            if (bundle == null) return;

            var assets = bundle.LoadAllAssets();
            _cameraClip = assets.OfType<AnimationClip>().FirstOrDefault();
            if (_cameraClip == null)
                _cameraClip = assets.OfType<RuntimeAnimatorController>()
                    .SelectMany(c => c.animationClips).FirstOrDefault();
            if (_cameraClip == null) return;

            var root = _cameraRoot != null ? _cameraRoot : _stage;

            if (_cameraClip.legacy)
            {
                _stageAnim = root.GetComponent<Animation>();
                if (_stageAnim == null) _stageAnim = root.AddComponent<Animation>();
                _stageAnim.playAutomatically = false;
                _stageAnim.wrapMode = WrapMode.Loop;
                _stageAnim.AddClip(_cameraClip, "camera");
                _stageAnim.Play("camera");
                _cameraState = _stageAnim["camera"];
                _cameraState.speed = 0f;
            }
            else
            {
                var animator = root.GetComponent<Animator>();
                if (animator == null) animator = root.AddComponent<Animator>();
                _cameraGraph = PlayableGraph.Create("camera");
                _cameraPlayable = AnimationClipPlayable.Create(_cameraGraph, _cameraClip);
                var output = AnimationPlayableOutput.Create(_cameraGraph, "cam", animator);
                output.SetSourcePlayable(_cameraPlayable);
                _cameraGraph.Play();
                _cameraGraph.Evaluate(0f);
            }
        }

        void TickCamera()
        {
            if (_cameraClip == null) return;

            float t = Mathf.Repeat(Time, Mathf.Max(0.01f, _cameraClip.length));
            if (_cameraGraph.IsValid())
            {
                _cameraPlayable.SetTime(t);
                _cameraGraph.Evaluate(0f);
            }
            else if (_cameraState != null)
            {
                _cameraState.time = t;
                _stageAnim.Sample();
            }
        }

        public void ClearStage()
        {
            if (_cameraGraph.IsValid()) _cameraGraph.Destroy();
            _cameraGraph = default;

            // Unparent dancer anchors before destroying stage so formation idols survive stage changes
            foreach (var a in _anchors)
                if (a != null) a.transform.SetParent(null, false);

            foreach (var m in _stageMaterials)
                if (m != null) UnityEngine.Object.Destroy(m);
            _stageMaterials.Clear();

            if (_stage != null) UnityEngine.Object.Destroy(_stage);
            _stage = null;
            _stageAnim = null;
            _cameraState = null;
            _cameraClip = null;
            _cameraPos = null;
            _cameraLook = null;
            _cameraRoot = null;
            _cuttTimeline = null;
        }

        public IReadOnlyList<(string name, Vector3 position)> Formation()
        {
            var result = new List<(string, Vector3)>();
            if (_stage == null) return result;

            var stand = _stage.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "CharacterStandPos");
            if (stand == null) return result;

            for (int i = 0; i < stand.childCount; i++)
            {
                var child = stand.GetChild(i);
                result.Add((child.name, child.localPosition));
            }

            return result;
        }

        static string CuttBundle(Song song)
        {
            string key = song.Cutt;
            if (key.StartsWith("Cutt_", StringComparison.OrdinalIgnoreCase)) key = key.Substring(5);
            return CgssBundles.CuttPrefix + key.ToLowerInvariant() + CgssBundles.Unity3dExt;
        }

        static Transform Descend(Transform root, params string[] path)
        {
            var at = root;
            foreach (string name in path)
            {
                if (at == null) return null;
                at = at.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name);
            }
            return at;
        }

        AssetBundle TryLoad(string name)
        {
            try
            {
                if (!_index.TryGet(name, out var info) || !info.Present) return null;
                return _host.Load(name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public void Dispose()
        {
            Stop();
            ClearStage();
        }
    }
}
