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
            public PlayableGraph Graph;
            public AnimationClipPlayable Playable;
        }

        struct WashLightBinding
        {
            public Material Material;
            public string TrackName;
        }

        struct Color1Binding
        {
            public Material Material;
            public string TrackName;
            public Color BaseColor;
        }

        static Shader _shStageOpaque;
        static Shader _shStageMonitor;
        static Shader _shStageMultiply;
        static Shader _shStageSplitAlpha;
        static Shader _shStageAdditive;
        static Texture2D _darkScreenTex;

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
        readonly List<Material> _ambientMaterials = new List<Material>();
        readonly List<WashLightBinding> _washLights = new List<WashLightBinding>();
        readonly List<Color1Binding> _color1Bindings = new List<Color1Binding>();
        CuttTimeline.StageSceneInfo _stageSceneInfo;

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
        public CuttTimeline Timeline => _cuttTimeline;
        public GameObject StageRoot => _stage;
        public CuttTimeline.StageSceneInfo StageInfo => _stageSceneInfo;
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

                Animation anim = null;
                AnimationState state = null;
                PlayableGraph graph = default;
                AnimationClipPlayable playable = default;

                if (clip.legacy)
                {
                    anim = body.GetComponent<Animation>();
                    if (anim == null) anim = body.AddComponent<Animation>();
                    anim.Stop();
                    anim.playAutomatically = false;
                    anim.wrapMode = Loop ? WrapMode.Loop : WrapMode.ClampForever;
                    string stateName = "live_" + i;
                    if (anim.GetClip(stateName) != null)
                        anim.RemoveClip(stateName);
                    anim.AddClip(clip, stateName);
                    anim.Play(stateName);

                    state = anim[stateName];
                    if (state != null)
                    {
                        state.time = 0f;
                        state.weight = 1f;
                        state.enabled = true;
                        state.speed = 0f;
                    }
                    anim.Sample();
                }
                else
                {
                    var animator = body.GetComponent<Animator>();
                    if (animator == null) animator = body.AddComponent<Animator>();
                    graph = PlayableGraph.Create("live_dancer_" + i);
                    playable = AnimationClipPlayable.Create(graph, clip);
                    var output = AnimationPlayableOutput.Create(graph, "dance", animator);
                    output.SetSourcePlayable(playable);
                    graph.Play();
                    playable.SetTime(0.0);
                    graph.Evaluate(0f);
                }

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
                    Graph = graph,
                    Playable = playable,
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
            SampleAllDancers(Time);
            TickCamera();
            TickStageLighting(Time);
        }

        public void Tick(float delta)
        {
            if (_dancers.Count == 0 || _primaryClip == null) return;

            float clipLen = Mathf.Max(0.01f, _primaryClip.length);
            if (_playing && delta > 0f)
            {
                float spd = Mathf.Clamp(Speed, 0.1f, 4f);
                Time += delta * spd;
                if (Loop)
                {
                    Time = Mathf.Repeat(Time, clipLen);
                }
                else if (Time >= clipLen)
                {
                    Time = clipLen;
                    _playing = false;
                }
            }

            SampleAllDancers(Time);
            TickCamera();
            TickStageLighting(Time);
        }

        void SampleAllDancers(float time)
        {
            var wrap = Loop ? WrapMode.Loop : WrapMode.ClampForever;
            for (int i = 0; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Clip == null) continue;
                float dLen = Mathf.Max(0.01f, d.Clip.length);
                float sampleT = Loop ? Mathf.Repeat(time, dLen) : Mathf.Min(time, dLen);

                if (d.Graph.IsValid())
                {
                    d.Playable.SetTime(sampleT);
                    d.Graph.Evaluate(0f);
                }
                else if (d.Anim != null && d.State != null)
                {
                    d.Anim.wrapMode = wrap;
                    d.State.enabled = true;
                    d.State.weight = 1f;
                    d.State.speed = 0f;
                    d.State.time = sampleT;
                    d.Anim.Sample();
                }
            }
        }

        void StopDancers()
        {
            for (int i = 0; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Graph.IsValid())
                    d.Graph.Destroy();
                if (d.Anim != null)
                    d.Anim.Stop();
                if (d.Body != null && d.Anchor != null && d.Body.transform.parent == d.Anchor)
                {
                    d.Body.transform.SetParent(null, false);
                    d.Body.transform.position = Vector3.zero;
                    d.Body.transform.rotation = Quaternion.identity;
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
            var stagePrefab = stageBundle?.LoadAllAssets().OfType<GameObject>()
                .FirstOrDefault(go => go != null && go.GetComponentInChildren<Renderer>(true) != null)
                ?? stageBundle?.LoadAllAssets().OfType<GameObject>().FirstOrDefault();
            if (stagePrefab != null)
            {
                var geometry = UnityEngine.Object.Instantiate(stagePrefab);
                geometry.name = "live stage " + song.Background;

                RemapStageMaterials(geometry, stageName);

                if (_stage == null) _stage = geometry;
                else geometry.transform.SetParent(_stage.transform, false);
            }

            TickStageLighting(0f);
            SyncFormationToStage();
            return _stage != null;
        }

        static void EnsureStageShaders()
        {
            _shStageOpaque ??= Resources.Load<Shader>("CGSSStageOpaque") ?? Shader.Find("CGSS/StageOpaque");
            _shStageMonitor ??= Resources.Load<Shader>("CGSSStageMonitor") ?? Shader.Find("CGSS/StageMonitor");
            _shStageMultiply ??= Resources.Load<Shader>("CGSSStageMultiply") ?? Shader.Find("CGSS/StageMultiply");
            _shStageSplitAlpha ??= Resources.Load<Shader>("CGSSStageSplitAlpha") ?? Shader.Find("CGSS/StageSplitAlpha");
            _shStageAdditive ??= Resources.Load<Shader>("CGSSAdditive") ?? Shader.Find("CGSS/Additive");

            if (_darkScreenTex == null)
            {
                _darkScreenTex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "stage_dark_screen",
                    wrapMode = TextureWrapMode.Clamp,
                };
                var dark = new Color32(14, 16, 22, 255);
                _darkScreenTex.SetPixels32(new[] { dark, dark, dark, dark });
                _darkScreenTex.Apply();
            }
        }

        void RemapStageMaterials(GameObject stageGeometry, string stageBundleName)
        {
            EnsureStageShaders();
            var textures = _host.Textures(stageBundleName);
            Dictionary<string, CuttTimeline.StageMatInfo> matInfos;
            try
            {
                matInfos = CuttTimeline.ReadStageMaterials(_host.ReadPlainUnityFs(stageBundleName), out _stageSceneInfo);
            }
            catch (Exception)
            {
                _stageSceneInfo = default;
                matInfos = new Dictionary<string, CuttTimeline.StageMatInfo>(StringComparer.OrdinalIgnoreCase);
            }

            foreach (var renderer in stageGeometry.GetComponentsInChildren<Renderer>(true))
            {
                // Disable particle placeholder renderers or renderers with no serialized material slots (e.g. light_01..05)
                string rType = renderer.GetType().Name;
                var origMats = renderer.sharedMaterials;
                if (rType.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    origMats == null || origMats.Length == 0 || origMats.All(m => m == null))
                {
                    renderer.enabled = false;
                    continue;
                }

                int count = origMats.Length;
                var rebuilt = new Material[count];
                bool hideRenderer = false;
                string rendererLow = renderer.gameObject.name.ToLowerInvariant();

                for (int i = 0; i < count; i++)
                {
                    Material orig = origMats[i];
                    if (orig == null)
                    {
                        hideRenderer = true;
                        rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        _stageMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    string matName = CleanMatName(orig.name);
                    matInfos.TryGetValue(matName, out var info);

                    string shaderLow = (info.ShaderName ?? "").ToLowerInvariant();
                    string matLow = matName.ToLowerInvariant();

                    // 1. Confetti placeholders
                    if (shaderLow.Contains("confettinotex") || matLow.Contains("confetti"))
                    {
                        hideRenderer = true;
                        rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        _stageMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    // 2. Unbound additive UV / secondary crossfade monitor overlays (e.g. Movie_D/E/I/J, Movie_A_2)
                    bool isUnboundOverlay = string.IsNullOrEmpty(info.MainTexName) &&
                        (shaderLow.Contains("additive") || shaderLow.Contains("stagemonitoroverlay")
                         || matLow.EndsWith("_movie_a_2", StringComparison.Ordinal)
                         || matLow.Contains("movie_d"));
                    if (isUnboundOverlay)
                    {
                        hideRenderer = true;
                        rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        _stageMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    // 3. Stage LED Monitors & Runway UV Screens (ONLY materials with no static _MainTex, e.g. Movie_A, Movie_B, Movie_C)
                    bool isMonitor = string.IsNullOrEmpty(info.MainTexName) &&
                        (shaderLow.Contains("stagemonitor")
                         || shaderLow.Contains("stagedefaultuv")
                         || matLow.EndsWith("_movie_a", StringComparison.Ordinal)
                         || matLow.EndsWith("_movie_b", StringComparison.Ordinal)
                         || matLow.EndsWith("_movie_c", StringComparison.Ordinal)
                         || rendererLow == "movie_a" || rendererLow == "movie_b" || rendererLow == "movie_c");

                    if (isMonitor && _shStageMonitor != null)
                    {
                        Texture2D initFeed = _darkScreenTex;
                        Texture2D filterTex = ExactStageTexture(textures, info.FilterTexName);
                        var monMat = new Material(_shStageMonitor) { mainTexture = initFeed };

                        if (filterTex != null)
                        {
                            filterTex.wrapMode = TextureWrapMode.Repeat;
                            monMat.SetTexture("_FilterTex", filterTex);
                            monMat.SetTextureScale("_FilterTex", info.FilterTexScale);
                            monMat.SetTextureOffset("_FilterTex", info.FilterTexOffset);
                            monMat.SetFloat("_UseFilter", 1f);
                            float pwr = info.HasMonitorColorPower
                                ? Mathf.Clamp(info.MonitorColorPower, 0.5f, 2.2f)
                                : 1.6f;
                            monMat.SetFloat("_MonitorColorPower", pwr);
                        }

                        Color monColor = info.HasMulColor0 ? info.MulColor0 : Color.white;
                        monMat.SetColor("_Color", monColor);
                        if (info.Name != null) monMat.SetVector("_UVAdjust", info.UvAdjust);
                        if (info.RenderQueue > 0) monMat.renderQueue = info.RenderQueue;
                        monMat.name = matName;
                        _stageMaterials.Add(monMat);
                        rebuilt[i] = monMat;
                        continue;
                    }

                    // 4. Multiply Stage Shadows (StageShadow / StageMultiplyBlendUV -> Blend DstColor Zero)
                    bool isShadow = shaderLow.Contains("shadow") || shaderLow.Contains("multiply")
                        || matLow.EndsWith("_shadow", StringComparison.Ordinal);
                    if (isShadow && _shStageMultiply != null)
                    {
                        Texture2D shTex = ExactStageTexture(textures, info.MainTexName)
                            ?? MatchStageTexture(textures, orig, info, matName);
                        if (shTex == null)
                        {
                            hideRenderer = true;
                            rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        }
                        else
                        {
                            var shMat = new Material(_shStageMultiply) { mainTexture = shTex };
                            if (info.Name != null)
                            {
                                shMat.mainTextureScale = info.MainTexScale;
                                shMat.mainTextureOffset = info.MainTexOffset;
                                shMat.SetColor("_Color", info.HasMulColor0 ? info.MulColor0 : Color.white);
                            }
                            shMat.name = matName;
                            rebuilt[i] = shMat;
                        }
                        _stageMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    // 5. Additive Volumetric Spotlights / WashLights / Lasers (StageAddLight1, StageAddLightV, StageLaser, additive StageUVScroll)
                    bool isUvScrollAdd = shaderLow.Contains("uvscroll") && info.HasBlendMode && info.BlendDst >= 0.5f && info.BlendDst <= 1.5f;
                    bool isAdditive = shaderLow.Contains("addlight") || shaderLow.Contains("additive")
                        || shaderLow.Contains("laser") || isUvScrollAdd
                        || matLow.Contains("washlight") || matLow.Contains("footlight")
                        || matLow.Contains("mirrorscan") || matLow.Contains("cilinglight")
                        || matLow.Contains("ceilinglight") || matLow.Contains("laser")
                        || matLow.Contains("flare") || matLow.Contains("shaft");
                    if (isAdditive)
                    {
                        Texture2D beamTex = ExactStageTexture(textures, info.MainTexName)
                            ?? (orig.mainTexture != null ? ExactStageTexture(textures, orig.mainTexture.name) : null);
                        if (beamTex == null)
                        {
                            hideRenderer = true;
                            rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                            _stageMaterials.Add(rebuilt[i]);
                            continue;
                        }

                        var addMat = new Material(_shStageAdditive) { mainTexture = beamTex };
                        if (info.Name != null)
                        {
                            addMat.mainTextureScale = info.MainTexScale;
                            addMat.mainTextureOffset = info.MainTexOffset;
                            addMat.SetColor("_MulColor0", info.HasMulColor0 ? info.MulColor0 : Color.white);
                            addMat.SetColor("_MulColor1", info.HasMulColor1 ? info.MulColor1 : Color.white);
                            addMat.SetFloat("_ColorPower", info.HasColorPower ? info.ColorPower : 1f);
                            addMat.SetVector("_ScrollSpeed", info.DiffuseScroll);
                        }

                        // Cygames StageLaser uses Soft Additive (OneMinusDstColor=4, One=1)
                        if (shaderLow.Contains("laser"))
                        {
                            addMat.SetFloat("_SrcBlend", 4f);
                            addMat.SetFloat("_DstBlend", 1f);
                        }

                        bool isDual = shaderLow.Contains("addlightv") || matLow.Contains("washlight") || matLow.Contains("footlight");
                        addMat.SetFloat("_UseDualColor", isDual ? 1f : 0f);
                        addMat.name = matName;
                        _stageMaterials.Add(addMat);
                        rebuilt[i] = addMat;

                        string washTrack = ResolveWashTrackName(matLow, rendererLow);
                        if (washTrack != null)
                            _washLights.Add(new WashLightBinding { Material = addMat, TrackName = washTrack });
                        continue;
                    }

                    // 6. Split-Alpha / AlphaTest / Transparent / Transparent UVScroll stage elements
                    bool isUvScrollTrans = shaderLow.Contains("uvscroll") && info.HasBlendMode && info.BlendDst > 4.5f;
                    bool isSplitAlpha = !string.IsNullOrEmpty(info.AlphaTexName)
                        || shaderLow.Contains("trasparentalpha") || shaderLow.Contains("transparentalpha")
                        || shaderLow.Contains("alphatest") || shaderLow.Contains("transparent")
                        || shaderLow.Contains("mirrorglass") || isUvScrollTrans;
                    if (isSplitAlpha && _shStageSplitAlpha != null)
                    {
                        Texture2D mainTex = MatchStageTexture(textures, orig, info, matName);
                        Texture2D alphaTex = ExactStageTexture(textures, info.AlphaTexName);
                        var spMat = new Material(_shStageSplitAlpha) { mainTexture = mainTex };
                        if (alphaTex != null)
                        {
                            spMat.SetTexture("_MainTexAlpha", alphaTex);
                            spMat.SetFloat("_HasAlphaTex", 1f);
                        }
                        if (info.Name != null)
                        {
                            spMat.mainTextureScale = info.MainTexScale;
                            spMat.mainTextureOffset = info.MainTexOffset;
                            spMat.SetColor("_Color", info.HasMulColor0 ? info.MulColor0 : Color.white);
                            spMat.SetVector("_ScrollSpeed", new Vector4(
                                info.DiffuseScroll.x, info.DiffuseScroll.y,
                                info.AlphaScroll.x, info.AlphaScroll.y));
                        }
                        if (shaderLow.Contains("alphatest"))
                        {
                            spMat.SetFloat("_Cutoff", info.Cutoff > 0f ? info.Cutoff : 0.35f);
                            spMat.SetFloat("_ZWrite", 1f);
                            spMat.renderQueue = 2450;
                        }
                        bool useAmb = !shaderLow.Contains("noambient");
                        spMat.SetFloat("_UseAmbient", useAmb ? 1f : 0f);
                        if (useAmb) _ambientMaterials.Add(spMat);
                        spMat.name = matName;
                        _stageMaterials.Add(spMat);
                        rebuilt[i] = spMat;
                        continue;
                    }

                    // 7. Stage Mirror & Standard Stage Opaque (vertex color + Cutt BgBL ambient)
                    bool isMirror = shaderLow.Contains("mirrorreflection") || matLow.EndsWith("_mirror", StringComparison.Ordinal);
                    Texture2D opTex = MatchStageTexture(textures, orig, info, matName);
                    Material opMat;
                    if (_shStageOpaque != null)
                    {
                        opMat = new Material(_shStageOpaque) { mainTexture = opTex };
                        if (info.Name != null)
                        {
                            opMat.mainTextureScale = info.MainTexScale;
                            opMat.mainTextureOffset = info.MainTexOffset;
                            opMat.SetVector("_UVAdjust", info.UvAdjust);
                            opMat.SetVector("_ScrollSpeed", info.DiffuseScroll);
                        }
                        // StageDefault / StageDefaultNoAmbient have NO _Color uniform in Cygames GLSL
                        // (Unity leaves unused _Color=(0.5,0.5,0.5) in m_SavedProperties).
                        // StageDefaultUVColorNoAmbient uses _MulColor0 (driven by MovieColor* tracks).
                        Color c = isMirror
                            ? new Color(0.18f, 0.20f, 0.26f, 1f)
                            : (info.HasMulColor0 ? info.MulColor0 : Color.white);
                        opMat.SetColor("_Color", c);
                        if (info.RenderQueue > 0) opMat.renderQueue = info.RenderQueue;
                        bool useAmb = !isMirror && !shaderLow.Contains("noambient");
                        opMat.SetFloat("_UseAmbient", useAmb ? 1f : 0f);
                        if (useAmb) _ambientMaterials.Add(opMat);

                        string color1Track = ResolveColor1TrackName(matLow, rendererLow);
                        if (color1Track != null)
                        {
                            _color1Bindings.Add(new Color1Binding
                            {
                                Material = opMat,
                                TrackName = color1Track,
                                BaseColor = c,
                            });
                        }
                    }
                    else
                    {
                        opMat = CharacterBuilder.NewTintedMaterial(opTex, info.HasMulColor0 ? info.MulColor0 : Color.white, false);
                    }

                    opMat.name = matName;
                    _stageMaterials.Add(opMat);
                    rebuilt[i] = opMat;
                }

                renderer.sharedMaterials = rebuilt;
                if (hideRenderer) renderer.enabled = false;
            }
        }

        static string ResolveWashTrackName(string matLow, string rendererLow)
        {
            string s = matLow + " " + rendererLow;
            for (char ch = 'a'; ch <= 'z'; ch++)
            {
                if (s.Contains("washlight_" + ch))
                    return "BgWash" + char.ToUpperInvariant(ch);
            }
            for (char ch = 'a'; ch <= 'z'; ch++)
            {
                if (s.Contains("footlight_" + ch))
                    return "BgFoot" + char.ToUpperInvariant(ch);
            }
            if (s.Contains("footlight")) return "BgFootA";
            return null;
        }

        static string ResolveColor1TrackName(string matLow, string rendererLow)
        {
            for (char ch = 'a'; ch <= 'z'; ch++)
            {
                string suffix = "_movie_" + ch;
                if (matLow.EndsWith(suffix, StringComparison.Ordinal) || rendererLow == "movie_" + ch)
                    return "MovieColor" + char.ToUpperInvariant(ch);
            }
            return null;
        }

        void TickStageLighting(float timeSeconds)
        {
            if (_cuttTimeline == null) return;

            if (_ambientMaterials.Count > 0 &&
                _cuttTimeline.EvaluateColor1("BgBL", timeSeconds, out Color ambCol, out float ambPow))
            {
                float gain = Mathf.Clamp(ambPow + 0.35f, 0.58f, 1.08f);
                Color balanced = Color.Lerp(Color.white, ambCol * gain, 0.72f);
                balanced.a = 1f;
                for (int i = 0; i < _ambientMaterials.Count; i++)
                {
                    var m = _ambientMaterials[i];
                    if (m != null) m.SetColor("_AmbientColor", balanced);
                }
            }

            for (int i = 0; i < _color1Bindings.Count; i++)
            {
                var b = _color1Bindings[i];
                if (b.Material == null) continue;
                if (_cuttTimeline.EvaluateColor1(b.TrackName, timeSeconds, out Color mc, out float mp))
                {
                    float pwr = Mathf.Max(0.45f, mp);
                    b.Material.SetColor("_Color", new Color(mc.r * pwr, mc.g * pwr, mc.b * pwr, 1f));
                }
            }

            for (int i = 0; i < _washLights.Count; i++)
            {
                var w = _washLights[i];
                if (w.Material == null) continue;
                if (_cuttTimeline.EvaluateColor2(w.TrackName, timeSeconds, out Color c1, out Color c2, out float p))
                {
                    w.Material.SetColor("_MulColor0", c1);
                    w.Material.SetColor("_MulColor1", c2);
                    w.Material.SetFloat("_ColorPower", Mathf.Clamp(p, 0f, 1.4f));
                }
            }
        }

        public void EvaluateCharacterLighting(out Color centerTint, out Color otherTint)
        {
            centerTint = Color.white;
            otherTint = Color.white;
            if (_cuttTimeline == null) return;

            if (_cuttTimeline.EvaluateColor1("CharaCenter", Time, out Color cc, out _))
                centerTint = Color.Lerp(Color.white, new Color(cc.r, cc.g, cc.b, 1f), 0.35f);
            if (_cuttTimeline.EvaluateColor1("CharaOther", Time, out Color co, out _))
                otherTint = Color.Lerp(Color.white, new Color(co.r, co.g, co.b, 1f), 0.35f);
            else
                otherTint = centerTint;
        }

        static string CleanMatName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            const string inst = " (Instance)";
            return raw.EndsWith(inst, StringComparison.Ordinal)
                ? raw.Substring(0, raw.Length - inst.Length)
                : raw;
        }

        static Texture2D ExactStageTexture(IReadOnlyList<Texture2D> textures, string wanted)
        {
            if (textures == null || string.IsNullOrEmpty(wanted)) return null;
            return textures.FirstOrDefault(t => t != null &&
                string.Equals(t.name, wanted, StringComparison.OrdinalIgnoreCase));
        }

        static Texture2D MatchStageTexture(IReadOnlyList<Texture2D> textures, Material orig,
                                           CuttTimeline.StageMatInfo info, string matName)
        {
            if (textures == null || textures.Count == 0) return null;

            string wanted = !string.IsNullOrEmpty(info.MainTexName) ? info.MainTexName
                : (orig != null && orig.mainTexture != null ? orig.mainTexture.name : null);

            if (!string.IsNullOrEmpty(wanted))
            {
                var exact = ExactStageTexture(textures, wanted);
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
            _ambientMaterials.Clear();
            _washLights.Clear();
            _color1Bindings.Clear();
            _stageSceneInfo = default;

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
