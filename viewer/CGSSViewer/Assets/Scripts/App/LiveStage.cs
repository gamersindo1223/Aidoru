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
            public Vector3 BaseStandOffset;
            public Transform MotionRoot;
            public Transform[] Effectors;
            public Animation Anim;
            public AnimationState State;
            public int Slot;
            public Dictionary<(int, string), AnimationState> MotionStates;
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

        struct StageObjectBinding
        {
            public string TrackName;
            public Transform Target;
            public Renderer[] Renderers;
        }

        struct StageAnimBinding
        {
            public string TrackName;
            public Animation Anim;
            public List<AnimationClip> Clips;
        }

        struct BillboardBinding
        {
            public Transform Target;
            public Quaternion BaseLocalRotation;
            public int Type;
        }

        struct MirrorBinding
        {
            public Renderer Renderer;
            public Material Material;
        }

        static Shader _shStageOpaque;
        static Shader _shStageMonitor;
        static Shader _shStageMirror;
        static Shader _shStageMultiply;
        static Shader _shStageSplitAlpha;
        static Shader _shStageAdditive;
        static Shader _shStageSplat;
        static Shader _shStageWater;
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
        readonly List<CuttTimeline.DancerMetrics> _dancerMetrics = new List<CuttTimeline.DancerMetrics>(5);
        readonly bool[] _slotVisible = { true, true, true, true, true };
        readonly List<GameObject> _anchors = new List<GameObject>(5);
        readonly List<Material> _stageMaterials = new List<Material>();
        readonly List<Material> _ambientMaterials = new List<Material>();
        readonly List<WashLightBinding> _washLights = new List<WashLightBinding>();
        readonly List<Color1Binding> _color1Bindings = new List<Color1Binding>();
        readonly List<StageObjectBinding> _objectBindings = new List<StageObjectBinding>();
        readonly List<StageAnimBinding> _animBindings = new List<StageAnimBinding>();
        readonly List<BillboardBinding> _billboards = new List<BillboardBinding>();
        readonly List<MirrorBinding> _mirrors = new List<MirrorBinding>();
        CuttTimeline.StageSceneInfo _stageSceneInfo;

        GameObject _mirrorCamGo;
        Camera _mirrorCam;
        RenderTexture _mirrorRt;

        AnimationClip _primaryClip;
        readonly Dictionary<string, AnimationClip> _embeddedMotions = new(StringComparer.OrdinalIgnoreCase);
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
        public IReadOnlyList<CuttTimeline.DancerMetrics> DancerMetrics => _dancerMetrics;
        public IReadOnlyList<Transform> DancerRoots => _dancerRoots;
        public bool IsSlotVisible(int slot) => slot >= 0 && slot < _slotVisible.Length && _slotVisible[slot];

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

        public bool PlayFormation(Song song, IReadOnlyList<GameObject> bodies)
            => PlayFormation(song, bodies, null);

        /// <summary>
        /// Plays choreography across 1..5 formation dancers (Center, Left1, Right1, Left2, Right2).
        /// </summary>
        public bool PlayFormation(Song song, IReadOnlyList<GameObject> bodies,
                                  IReadOnlyList<CuttTimeline.DancerMetrics> metrics)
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
                    _dancerMetrics.Add(default);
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
                Vector3 standWorld = anchorGo.transform.parent != null
                    ? anchorGo.transform.parent.TransformPoint(standOffset)
                    : standOffset;

                var motions = new Dictionary<(int, string), AnimationState>();
                if (anim != null && _cuttTimeline != null)
                {
                    void Bind(List<CuttTimeline.MotionKey> keys, int layerIndex)
                    {
                        if (keys == null) return;
                        foreach (var key in keys)
                        {
                            if (string.IsNullOrEmpty(key.Name) || motions.ContainsKey((layerIndex, key.Name))) continue;
                            if (layerIndex == 0 && key.Name == clip.name) continue;
                            string bundleName = CgssBundles.CuttPrefix + key.Name + CgssBundles.Unity3dExt;
                            var extra = key.Name == clip.name ? clip : null;
                            if (!extra && !_embeddedMotions.TryGetValue(key.Name, out extra))
                                extra = TryLoad(bundleName)?.LoadAllAssets<AnimationClip>().FirstOrDefault(c => c.legacy && c.name == key.Name);
                            if (!extra) continue;
                            // One clip can play at different times on the base and overwrite layers.
                            string stateName = $"cutt_{layerIndex}_{key.Name}";
                            if (anim.GetClip(stateName) != null) anim.RemoveClip(stateName);
                            anim.AddClip(extra, stateName);
                            var layer = anim[stateName];
                            layer.enabled = false;
                            layer.speed = 0f;
                            layer.wrapMode = WrapMode.ClampForever;
                            layer.layer = layerIndex;
                            motions.Add((layerIndex, key.Name), layer);
                        }
                    }
                    Bind(_cuttTimeline.Motions[i], 0);
                    Bind(_cuttTimeline.Overwrites[i], 1);
                    Bind(_cuttTimeline.HeightMotions[i], 2);
                }

                Transform[] effectors = null;
                var motionRoot = body.transform.Find("Position/Root");
                if (motionRoot && _cuttTimeline?.HeightMotions[i]?.Exists(k => k.RootEffector >= 0) == true)
                {
                    var position = motionRoot.parent;
                    effectors = new[] { position.Find("Eff_Leg_L"), position.Find("Eff_Leg_R"),
                        position.Find("Eff_Wrist_L"), position.Find("Eff_Wrist_R") };
                }
                _dancers.Add(new DancerTrack
                {
                    Body = body,
                    Anchor = anchorGo.transform,
                    BaseStandOffset = standOffset,
                    Anim = anim,
                    State = state,
                    Slot = i,
                    MotionStates = motions,
                    MotionRoot = motionRoot,
                    Effectors = effectors,
                    Clip = clip,
                    Graph = graph,
                    Playable = playable,
                });
                _dancerRoots.Add(body.transform);
                var dm = metrics != null && i < metrics.Count
                    ? metrics[i]
                    : new CuttTimeline.DancerMetrics { HeightRatio = 0.6181818f };
                dm.HasStandPos = true;
                dm.StandPos = standWorld;
                _dancerMetrics.Add(dm);
            }

            _cuttTimeline?.ClearBoneCache();
            _playing = true;
            Current = song;
            Time = 0f;
            ApplyFormationOffsets(0f);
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

                Vector3 standOffset = worldBaked
                    ? Vector3.zero
                    : (standMap.TryGetValue(StandSlotNames[i], out Vector3 fromRig) ? fromRig : DefaultStandOffsets[i]);
                d.BaseStandOffset = standOffset;
                _dancers[i] = d;
                d.Anchor.localPosition = standOffset;
                d.Anchor.localRotation = Quaternion.identity;
                if (i < _dancerMetrics.Count)
                {
                    var dm = _dancerMetrics[i];
                    dm.HasStandPos = true;
                    dm.StandPos = d.Anchor.parent != null ? d.Anchor.parent.TransformPoint(standOffset) : standOffset;
                    _dancerMetrics[i] = dm;
                }
            }
            _cuttTimeline?.ClearBoneCache();
            ApplyFormationOffsets(Time);
        }

        AnimationClip LoadMotionClipForSlot(Song song, int slotIndex, out string err)
        {
            err = null;
            var candidates = new List<string>(3);
            var sequence = _cuttTimeline?.Motions[slotIndex];
            if (sequence != null && sequence.Count > 0 && !string.IsNullOrEmpty(sequence[0].Name))
                candidates.Add(sequence[0].Name);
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
                if (_embeddedMotions.TryGetValue(mot, out var embedded)) return embedded;
                string bundleName = CgssBundles.CuttPrefix + mot + CgssBundles.Unity3dExt;
                if (!_index.TryGet(bundleName, out var info) || !info.Present)
                {
                    err ??= bundleName + ": not in cache";
                    continue;
                }

                try
                {
                    var bundle = _host.Load(bundleName);
                    var clip = bundle?.LoadAllAssets().OfType<AnimationClip>()
                        .OrderByDescending(c => c != null ? c.length : 0f)
                        .FirstOrDefault();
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

        public event Action Seeked;

        void ResetHistory()
        {
            _cuttTimeline?.ResetCameraDelay();
            Seeked?.Invoke();
        }

        public void Seek(float time)
        {
            if (_dancers.Count == 0 || _primaryClip == null) return;
            ResetHistory();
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
                    if (Time >= clipLen) ResetHistory();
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

        (Transform Effector, float Weight) SampleMotion(DancerTrack dancer, List<CuttTimeline.MotionKey> keys, float time, int layer)
        {
            if (keys == null) return default;
            for (int i = keys.Count - 1; i >= 0; i--)
            {
                var key = keys[i];
                if (time < key.Start) continue;
                // Short overwrites can sit wholly inside another overwrite (BeatShooter).
                if (!key.TrySampleTime(time, layer == 0, out float local)) continue;
                if (string.IsNullOrEmpty(key.Name)) return default;
                var state = dancer.State;
                if (layer != 0 || key.Name != dancer.Clip.name)
                {
                    if (!dancer.MotionStates.TryGetValue((layer, key.Name), out state)) return default;
                    if (layer == 0) dancer.State.enabled = false;
                }
                float weight = key.Weight;
                if (layer == 2)
                {
                    if (i + 1 < keys.Count && keys[i + 1].Interpolate)
                        weight = Mathf.Lerp(weight, keys[i + 1].Weight, Mathf.InverseLerp(key.Start, keys[i + 1].Start, time));
                    float self = _dancerMetrics[dancer.Slot].HeightRatio;
                    if (key.HeightTarget >= _dancerMetrics.Count) return default;
                    weight *= key.HeightTarget < 0 ? self : Mathf.Max(0f, _dancerMetrics[key.HeightTarget].HeightRatio - self);
                }
                state.wrapMode = WrapMode.ClampForever;
                state.time = key.Loop && state.length > 0 ? Mathf.Repeat(local, state.length) : Mathf.Clamp(local, 0, state.length);
                state.weight = Mathf.Clamp01(weight);
                state.enabled = true;
                if (layer == 2 && dancer.Effectors != null && (uint)key.RootEffector < dancer.Effectors.Length)
                    return (dancer.Effectors[key.RootEffector], state.weight);
                return default;
            }
            return default;
        }

        void SampleAllDancers(float time)
        {
            ApplyFormationOffsets(time);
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
                    (Transform Effector, float Weight) fix = default;
                    if (_cuttTimeline != null)
                    {
                        foreach (var extra in d.MotionStates.Values) extra.enabled = false;
                        SampleMotion(d, _cuttTimeline.Motions[d.Slot], time, 0);
                        SampleMotion(d, _cuttTimeline.Overwrites[d.Slot], time, 1);
                        fix = SampleMotion(d, _cuttTimeline.HeightMotions[d.Slot], time, 2);
                    }
                    d.Anim.Sample();
                    if (fix.Effector)
                    {
                        // SelfFix stores a root displacement in centimeters on the IK effector's scale.
                        var offset = fix.Effector.localScale;
                        offset.x = -offset.x;
                        d.MotionRoot.localPosition += offset * (0.01f * fix.Weight);
                    }
                }
            }
        }

        void ApplyFormationOffsets(float time)
        {
            if (_dancers.Count == 0) return;
            for (int i = 0; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Anchor == null) continue;

                bool vis = true;
                if (_cuttTimeline != null && _cuttTimeline.EvaluateFormationOffset(d.Slot, time, out var fo))
                {
                    bool parkedOffstage = Mathf.Abs(fo.PosY) > 50f;
                    // On 3-member or solo songs (e.g. Step! where left2/right2 are parked at posY=1000, visible=0),
                    // honor visible=0 so unused backup dancers don't photobomb close-ups.
                    if (!fo.Visible || parkedOffstage)
                    {
                        vis = false;
                        d.Anchor.localPosition = d.BaseStandOffset;
                        d.Anchor.localRotation = Quaternion.identity;
                        d.Anchor.localScale = Vector3.one;
                    }
                    else
                    {
                        Vector3 offPos = new Vector3(fo.PosXZ.x, fo.PosY, fo.PosXZ.y);
                        if (fo.IsWorldSpace)
                        {
                            Quaternion wRot = Quaternion.Euler(0f, fo.WorldRotationY, 0f);
                            d.Anchor.localPosition = fo.WorldSpaceOrigin + wRot * (d.BaseStandOffset + offPos);
                            d.Anchor.localRotation = wRot * Quaternion.Euler(0f, fo.RotY, 0f) * Quaternion.Euler(fo.CharaAxisRotate);
                        }
                        else
                        {
                            d.Anchor.localPosition = d.BaseStandOffset + offPos;
                            d.Anchor.localRotation = Quaternion.Euler(0f, fo.RotY, 0f) * Quaternion.Euler(fo.CharaAxisRotate);
                        }
                        if (fo.UseLateRotate) d.Anchor.localRotation *= Quaternion.Euler(fo.LateCharaRotate);
                        d.Anchor.localScale = fo.Scale;
                    }
                }
                else
                {
                    d.Anchor.localPosition = d.BaseStandOffset;
                    d.Anchor.localRotation = Quaternion.identity;
                    d.Anchor.localScale = Vector3.one;
                }

                if (_slotVisible[d.Slot] != vis)
                {
                    _slotVisible[d.Slot] = vis;
                    if (d.Body != null)
                        foreach (var r in d.Body.GetComponentsInChildren<Renderer>(true))
                            if (r) r.enabled = vis;
                }
            }
        }

        void StopDancers()
        {
            for (int i = 0; i < _slotVisible.Length; i++) _slotVisible[i] = true;
            for (int i = 0; i < _dancers.Count; i++)
            {
                var d = _dancers[i];
                if (d.Graph.IsValid())
                    d.Graph.Destroy();
                if (d.Anim != null)
                {
                    d.Anim.Stop();
                    foreach (var state in d.MotionStates.Values) d.Anim.RemoveClip(state.name);
                }
                if (d.Body != null)
                {
                    foreach (var r in d.Body.GetComponentsInChildren<Renderer>(true))
                        if (r) r.enabled = true;
                    if (d.Anchor != null && d.Body.transform.parent == d.Anchor)
                    {
                        d.Body.transform.SetParent(null, false);
                        d.Body.transform.position = Vector3.zero;
                        d.Body.transform.rotation = Quaternion.identity;
                        d.Body.transform.localScale = Vector3.one;
                    }
                }
            }
            _dancers.Clear();
            _dancerRoots.Clear();
            _dancerMetrics.Clear();

            foreach (var a in _anchors)
                if (a != null) UnityEngine.Object.Destroy(a);
            _anchors.Clear();

            _primaryClip = null;
            _playing = false;
        }

        public void Stop()
        {
            StopDancers();
            RenderSettings.fog = false;
            Shader.SetGlobalVector("_CGSSGlobalLightRates", Vector4.zero);
            Shader.SetGlobalFloat("_CGSSHasStageAmbient", 0f);
            Current = null;
            Time = 0f;
        }

        public bool LoadStage(Song song, IReadOnlyList<CuttTimeline.DancerMetrics> cast)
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
                _cuttTimeline = CuttTimeline.TryParse(cuttPlain, cast);
                // Local clip references are loaded with the rig but absent from the bundle's public asset list.
                if (_cuttTimeline != null && _cuttTimeline.EmbeddedMotions.Count > 0)
                    foreach (var clip in Resources.FindObjectsOfTypeAll<AnimationClip>())
                        if (clip.legacy && _cuttTimeline.EmbeddedMotions.Contains(clip.name)) _embeddedMotions[clip.name] = clip;
                if (_cuttTimeline != null && _cuttTimeline.HasCamera)
                {
                    Debug.Log($"[cutt] {cuttBundle}: {_cuttTimeline.PosKeys.Count} pos, " +
                              $"{_cuttTimeline.LookAtKeys.Count} look, {_cuttTimeline.FovKeys.Count} fov, " +
                              $"{_cuttTimeline.RollKeys.Count} roll, {_cuttTimeline.CameraLayerKeys.Count} layer keys, {_cuttTimeline.MultiCameras.Count} multi cameras, {_embeddedMotions.Count}/{_cuttTimeline.EmbeddedMotions.Count} embedded motions");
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
            if (stageBundle != null)
            {
                Dictionary<string, CuttTimeline.StageMatInfo> matInfos;
                try
                {
                    matInfos = CuttTimeline.ReadStageMaterials(_host.ReadPlainUnityFs(stageName), out _stageSceneInfo);
                }
                catch (Exception)
                {
                    _stageSceneInfo = default;
                    matInfos = new Dictionary<string, CuttTimeline.StageMatInfo>(StringComparer.OrdinalIgnoreCase);
                }

                var allGos = stageBundle.LoadAllAssets().OfType<GameObject>()
                    .Where(go => go != null && go.transform.parent == null)
                    .ToList();
                var prefabsToSpawn = PickStagePrefabs(allGos, _stageSceneInfo.StageObjectNames);

                if (prefabsToSpawn.Count > 0)
                {
                    var stageContainer = new GameObject("live stage " + song.Background);
                    foreach (var prefab in prefabsToSpawn)
                    {
                        var part = UnityEngine.Object.Instantiate(prefab, stageContainer.transform, false);
                        part.name = prefab.name;
                    }

                    RemapStageMaterials(stageContainer, stageName, matInfos);
                    BindStageControllers(stageContainer);

                    if (_stage == null) _stage = stageContainer;
                    else stageContainer.transform.SetParent(_stage.transform, false);
                }
            }

            TickStageLighting(0f);
            SyncFormationToStage();
            return _stage != null;
        }

        static List<GameObject> PickStagePrefabs(List<GameObject> rootGos, List<string> stageObjNames)
        {
            var chosen = new List<GameObject>();
            if (rootGos == null || rootGos.Count == 0) return chosen;

            if (stageObjNames != null && stageObjNames.Count > 0)
            {
                var wanted = new HashSet<string>(stageObjNames, StringComparer.OrdinalIgnoreCase);
                foreach (var go in rootGos)
                {
                    if (!wanted.Contains(go.name)) continue;
                    string low = go.name.ToLowerInvariant();
                    if (low.Contains("cyalume") || low.Contains("mob_shadow") || low.Contains("_arial_")) continue;
                    chosen.Add(go);
                }
            }

            if (chosen.Count == 0)
            {
                foreach (var go in rootGos)
                {
                    string low = go.name.ToLowerInvariant();
                    if (low.Contains("cyalume") || low.Contains("mob_shadow") || low.Contains("_arial_")) continue;
                    if (go.GetComponentInChildren<Renderer>(true) != null)
                        chosen.Add(go);
                }
            }

            // When a multi-time-of-day stage bundles both _noon_ and _evening_ variants, default to _noon_
            bool hasNoon = chosen.Any(g => g.name.IndexOf("_noon", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasNoon)
                chosen.RemoveAll(g => g.name.IndexOf("_evening", StringComparison.OrdinalIgnoreCase) >= 0);

            // When a multi-scene stage bundles _church_/_garden_ plus an alternate _space_ void, default to main scene
            bool hasMainArch = chosen.Any(g => g.name.IndexOf("_church", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasMainArch)
                chosen.RemoveAll(g => g.name.IndexOf("_space", StringComparison.OrdinalIgnoreCase) >= 0);

            if (chosen.Count == 0 && rootGos.Count > 0)
                chosen.Add(rootGos[0]);

            return chosen;
        }

        static void EnsureStageShaders()
        {
            _shStageOpaque ??= Resources.Load<Shader>("CGSSStageOpaque") ?? Shader.Find("CGSS/StageOpaque");
            _shStageMonitor ??= Resources.Load<Shader>("CGSSStageMonitor") ?? Shader.Find("CGSS/StageMonitor");
            _shStageMirror ??= Resources.Load<Shader>("CGSSStageMirror") ?? Shader.Find("CGSS/StageMirror");
            _shStageMultiply ??= Resources.Load<Shader>("CGSSStageMultiply") ?? Shader.Find("CGSS/StageMultiply");
            _shStageSplitAlpha ??= Resources.Load<Shader>("CGSSStageSplitAlpha") ?? Shader.Find("CGSS/StageSplitAlpha");
            _shStageAdditive ??= Resources.Load<Shader>("CGSSAdditive") ?? Shader.Find("CGSS/Additive");
            _shStageSplat ??= Resources.Load<Shader>("CGSSStageSplat") ?? Shader.Find("CGSS/StageSplat");
            _shStageWater ??= Resources.Load<Shader>("CGSSStageWater") ?? Shader.Find("CGSS/StageWater");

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

        Texture2D ResolveCommonEnvTex()
        {
            if (_host == null) return null;
            foreach (string common in new[]
            {
                CgssBundles.StagePrefix + "common_hq" + CgssBundles.Unity3dExt,
                CgssBundles.StagePrefix + "common" + CgssBundles.Unity3dExt,
            })
            {
                if (!_host.Has(common)) continue;
                try
                {
                    var found = _host.Textures(common).FirstOrDefault(t =>
                        t != null && t.name.IndexOf("env_common", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (found != null) return found;
                }
                catch (Exception) { }
            }
            return null;
        }

        void RemapStageMaterials(GameObject stageGeometry, string stageBundleName,
                                 Dictionary<string, CuttTimeline.StageMatInfo> matInfos)
        {
            var textures = _host.Textures(stageBundleName);

            RemapSceneGeometry(
                stageGeometry,
                textures,
                matInfos,
                ResolveCommonEnvTex(),
                _stageMaterials,
                _ambientMaterials,
                (mat, matLow, rendererLow) =>
                {
                    string washTrack = ResolveWashTrackName(matLow, rendererLow);
                    if (washTrack != null)
                        _washLights.Add(new WashLightBinding { Material = mat, TrackName = washTrack });
                },
                (mat, matLow, rendererLow, baseCol) =>
                {
                    string color1Track = ResolveColor1TrackName(matLow, rendererLow);
                    if (color1Track != null)
                    {
                        _color1Bindings.Add(new Color1Binding
                        {
                            Material = mat,
                            TrackName = color1Track,
                            BaseColor = baseCol,
                        });
                    }
                },
                (mirRenderer, mirMat) =>
                {
                    mirRenderer.enabled = false; // enabled dynamically by Cutt Environment mirror keys
                    _mirrors.Add(new MirrorBinding { Renderer = mirRenderer, Material = mirMat });
                });
        }

        void BindStageControllers(GameObject stageContainer)
        {
            if (stageContainer == null) return;
            var allTransforms = stageContainer.GetComponentsInChildren<Transform>(true);

            // 1. Cutt objectList tracks (e.g. TopLight_A_01, TopLight_B_02 renderEnable=0)
            if (_cuttTimeline != null && _cuttTimeline.ObjectTracks.Count > 0)
            {
                foreach (var kv in _cuttTimeline.ObjectTracks)
                {
                    string targetName = kv.Key;
                    string hqName = targetName + "_hq";
                    for (int i = 0; i < allTransforms.Length; i++)
                    {
                        var t = allTransforms[i];
                        if (t != null && (t.name.Equals(targetName, StringComparison.OrdinalIgnoreCase) ||
                            (t.parent == stageContainer.transform && t.name.Equals(hqName, StringComparison.OrdinalIgnoreCase))))
                        {
                            _objectBindings.Add(new StageObjectBinding
                            {
                                TrackName = kv.Key,
                                Target = t,
                                Renderers = t.GetComponentsInChildren<Renderer>(true),
                            });
                        }
                    }
                }
            }

            // 2. StageController._animationObjects -> AnimeObjA, AnimeObjB, ...
            if (_stageSceneInfo.AnimationObjectNames != null && _stageSceneInfo.AnimationObjectNames.Count > 0)
            {
                for (int idx = 0; idx < _stageSceneInfo.AnimationObjectNames.Count && idx < 26; idx++)
                {
                    string objName = _stageSceneInfo.AnimationObjectNames[idx];
                    string trackName = "AnimeObj" + (char)('A' + idx);
                    var rootT = allTransforms.FirstOrDefault(t =>
                        t != null && t.name.Equals(objName, StringComparison.OrdinalIgnoreCase));
                    if (rootT == null) continue;

                    var anim = rootT.GetComponentInChildren<Animation>(true);
                    if (anim == null) continue;
                    if (_cuttTimeline == null || !_cuttTimeline.AnimTracks.ContainsKey(trackName)) continue;
                    anim.playAutomatically = false;
                    anim.Stop();
                    anim.enabled = false;
                    var clips = new List<AnimationClip>();
                    foreach (AnimationState st in anim)
                    {
                        if (st != null && st.clip != null && !clips.Contains(st.clip))
                            clips.Add(st.clip);
                    }
                    if (anim.clip != null && !clips.Contains(anim.clip))
                        clips.Insert(0, anim.clip);
                    if (clips.Count > 0)
                    {
                        _animBindings.Add(new StageAnimBinding
                        {
                            TrackName = trackName,
                            Anim = anim,
                            Clips = clips,
                        });
                    }
                }
            }

            // 3. BillboardController instances (spotlight beams & flares)
            if (_stageSceneInfo.Billboards != null && _stageSceneInfo.Billboards.Count > 0)
            {
                var mapByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var b in _stageSceneInfo.Billboards)
                    if (!string.IsNullOrEmpty(b.ObjectName))
                        mapByName[b.ObjectName] = b.BillboardType;

                for (int i = 0; i < allTransforms.Length; i++)
                {
                    var t = allTransforms[i];
                    if (t != null && mapByName.TryGetValue(t.name, out int bType))
                    {
                        _billboards.Add(new BillboardBinding
                        {
                            Target = t,
                            BaseLocalRotation = t.localRotation,
                            Type = bType,
                        });
                    }
                }
            }
        }

        public static int RemapSceneGeometry(
            GameObject rootGeometry,
            IReadOnlyList<Texture2D> textures,
            Dictionary<string, CuttTimeline.StageMatInfo> matInfos,
            Texture2D fallbackEnvTex,
            List<Material> outAllMaterials,
            List<Material> outAmbientMaterials = null,
            Action<Material, string, string> onAdditiveBound = null,
            Action<Material, string, string, Color> onOpaqueBound = null,
            Action<Renderer, Material> onMirrorBound = null)
        {
            EnsureStageShaders();
            int remappedRenderers = 0;

            foreach (var renderer in rootGeometry.GetComponentsInChildren<Renderer>(true))
            {
                string rType = renderer.GetType().Name;
                var origMats = renderer.sharedMaterials;
                if (rType.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    origMats == null || origMats.Length == 0 || origMats.All(m => m == null))
                {
                    renderer.enabled = false;
                    continue;
                }

                remappedRenderers++;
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
                        outAllMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    string matName = CleanMatName(orig.name);
                    CuttTimeline.StageMatInfo info = default;
                    if (matInfos != null) matInfos.TryGetValue(matName, out info);

                    string shaderLow = (info.ShaderName ?? "").ToLowerInvariant();
                    string kwLow = (info.ShaderKeywords ?? "").ToLowerInvariant();
                    string matLow = matName.ToLowerInvariant();

                    // 1. Confetti placeholders
                    if (shaderLow.Contains("confettinotex") || matLow.Contains("confetti"))
                    {
                        hideRenderer = true;
                        rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        outAllMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    // 2. Unbound additive UV / crossfade monitor overlays / dynamic projectors / stencil silhouettes
                    bool isSubTexAdditive = shaderLow.Contains("subtexadditive");
                    bool isUnboundOverlay = string.IsNullOrEmpty(info.MainTexName) &&
                        ((shaderLow.Contains("additive") && !isSubTexAdditive)
                         || shaderLow.Contains("stagemonitoroverlay")
                         || shaderLow.Contains("stageprojector")
                         || shaderLow.Contains("stagesilhouette")
                         || shaderLow.Contains("invmuladd")
                         || shaderLow.Contains("vertexalphablenduv")
                         || matLow.EndsWith("_movie_a_2", StringComparison.Ordinal)
                         || matLow.Contains("movie_d"));
                    if (isUnboundOverlay)
                    {
                        hideRenderer = true;
                        rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                        outAllMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    // 3. Stage LED Monitors & Runway UV Screens (ONLY materials with no static _MainTex)
                    bool isMonitor = string.IsNullOrEmpty(info.MainTexName) &&
                        (shaderLow.Contains("stagemonitor")
                         || shaderLow.Contains("stagedefaultuv")
                         || shaderLow.Contains("stagealphatestuv")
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
                                ? Mathf.Clamp(info.MonitorColorPower, 0.5f, 2.5f)
                                : 1.6f;
                            monMat.SetFloat("_MonitorColorPower", pwr);
                        }

                        bool isDefaultUv = shaderLow.Contains("stagedefaultuv") || shaderLow.Contains("stagealphatestuv");
                        bool monUseAmb = isDefaultUv && !shaderLow.Contains("noambient");
                        monMat.SetFloat("_UseVertexColor", isDefaultUv ? 1f : 0f);
                        monMat.SetFloat("_UseAmbient", monUseAmb ? 1f : 0f);
                        if (info.RenderQueue > 2000)
                        {
                            monMat.SetFloat("_OffsetFactor", -1f);
                            monMat.SetFloat("_OffsetUnits", -1f);
                        }
                        if (monUseAmb) outAmbientMaterials?.Add(monMat);

                        Color monColor = info.HasMulColor0 ? info.MulColor0 : Color.white;
                        monMat.SetColor("_Color", monColor);
                        if (info.Name != null) monMat.SetVector("_UVAdjust", info.UvAdjust);
                        if (info.RenderQueue > 0) monMat.renderQueue = info.RenderQueue;
                        monMat.name = matName;
                        outAllMaterials.Add(monMat);
                        rebuilt[i] = monMat;
                        continue;
                    }

                    // 4. Multiply Stage & Room Shadows (StageShadow / StageMultiplyBlendUV / MobShadow -> Blend DstColor Zero)
                    bool isShadow = shaderLow.Contains("shadow") || shaderLow.Contains("multiply")
                        || matLow.EndsWith("_shadow", StringComparison.Ordinal);
                    if (isShadow && _shStageMultiply != null)
                    {
                        Texture2D shTex = ExactStageTexture(textures, info.MainTexName)
                            ?? (orig.mainTexture != null ? ExactStageTexture(textures, orig.mainTexture.name) : null);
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
                        outAllMaterials.Add(rebuilt[i]);
                        continue;
                    }

                    // 5. Special Ocean / Sea / UnderSea / Caustics / Surf Water Shaders (StageSea*, StageUnderSea, StageCaustics*, StageWaterflow)
                    bool isCaustics = shaderLow.Contains("caustics");
                    bool isSeaSurf = shaderLow.Contains("seasurf");
                    bool isSeaWater = isCaustics || isSeaSurf
                        || shaderLow.Contains("sealite") || shaderLow.Contains("seasunrise")
                        || shaderLow.Contains("undersea") || shaderLow.Contains("waterflow");
                    if (isSeaWater && _shStageWater != null)
                    {
                        var wMat = new Material(_shStageWater);
                        if (isCaustics)
                        {
                            wMat.SetFloat("_WaterMode", 1f);
                            wMat.SetFloat("_ZWrite", 0f);
                            wMat.SetFloat("_SrcBlend", 2f); // DstColor
                            wMat.SetFloat("_DstBlend", 3f); // SrcColor
                            wMat.renderQueue = 3010;
                            wMat.mainTexture = ExactStageTexture(textures, info.MainTexName);
                            var subT = ExactStageTexture(textures, info.SubTexName);
                            if (subT != null) wMat.SetTexture("_SubTex", subT);
                            if (info.Name != null)
                            {
                                wMat.SetColor("_MulColor0", info.HasMulColor0 ? info.MulColor0 : Color.white);
                                wMat.SetFloat("_ColorPower", info.HasColorPower ? info.ColorPower : 1f);
                            }
                        }
                        else if (isSeaSurf)
                        {
                            wMat.SetFloat("_WaterMode", 2f);
                            wMat.SetFloat("_ZWrite", 0f);
                            wMat.SetFloat("_SrcBlend", 1f); // One
                            wMat.SetFloat("_DstBlend", 5f); // SrcAlpha (exact StageSeaSurf GLSL blend=(1,5))
                            wMat.renderQueue = 3005;
                            wMat.mainTexture = ExactStageTexture(textures, info.MainTexName);
                        }
                        else
                        {
                            wMat.SetFloat("_WaterMode", 0f);
                            bool transWater = shaderLow.Contains("transparent");
                            wMat.SetFloat("_ZWrite", transWater ? 0f : 1f);
                            wMat.SetFloat("_SrcBlend", transWater ? 5f : 1f);
                            wMat.SetFloat("_DstBlend", transWater ? 10f : 0f);
                            if (transWater) wMat.renderQueue = 2990;

                            var bump = ExactStageTexture(textures, info.BumpMapName);
                            if (bump != null)
                            {
                                bump.wrapMode = TextureWrapMode.Repeat;
                                wMat.SetTexture("_BumpMap", bump);
                            }
                            var seaRamp = ExactStageTexture(textures, info.ColorMapSeaName);
                            if (seaRamp != null)
                            {
                                wMat.SetTexture("_ColorMapSea", seaRamp);
                                wMat.SetFloat("_HasColorMapSea", 1f);
                            }
                            if (info.Name != null)
                            {
                                if (info.HasUnderSeaColor) wMat.SetColor("_UnderSeaColor", info.UnderSeaColor);
                                if (info.HasReflColor) wMat.SetColor("_ReflColor", info.ReflColor);
                                wMat.SetFloat("_WaveScale", info.WaveScale);
                                wMat.SetVector("_WaveSpeed", info.WaveSpeed);
                                wMat.SetFloat("_ReflectionBias", info.ReflectionBias);
                            }
                        }
                        wMat.name = matName;
                        outAllMaterials.Add(wMat);
                        rebuilt[i] = wMat;
                        continue;
                    }

                    // 6. Terrain Splatting Shaders (StageSplatting & StageSplatTexture)
                    bool isSplatTex = shaderLow.Contains("splattexture");
                    bool isSplatting = isSplatTex || shaderLow.Contains("stagesplatting");
                    if (isSplatting && _shStageSplat != null)
                    {
                        var spMat = new Material(_shStageSplat)
                        {
                            mainTexture = ExactStageTexture(textures, info.MainTexName)
                                       ?? ExactStageTexture(textures, info.TileRName),
                        };
                        spMat.SetFloat("_IsSplatTexture", isSplatTex ? 1f : 0f);
                        if (info.Name != null)
                        {
                            spMat.mainTextureScale = info.MainTexScale;
                            spMat.mainTextureOffset = info.MainTexOffset;
                        }
                        var ctrl = ExactStageTexture(textures, info.CtrlTexName);
                        if (ctrl != null)
                        {
                            spMat.SetTexture("_CtrlTex", ctrl);
                            spMat.SetTextureScale("_CtrlTex", info.CtrlTexScale);
                            spMat.SetTextureOffset("_CtrlTex", info.CtrlTexOffset);
                        }
                        var tr = ExactStageTexture(textures, info.TileRName);
                        if (tr != null)
                        {
                            tr.wrapMode = TextureWrapMode.Repeat;
                            spMat.SetTexture("_TileTexR", tr);
                            spMat.SetTextureScale("_TileTexR", info.TileRScale);
                            spMat.SetTextureOffset("_TileTexR", info.TileROffset);
                        }
                        var tg = ExactStageTexture(textures, info.TileGName);
                        if (tg != null)
                        {
                            tg.wrapMode = TextureWrapMode.Repeat;
                            spMat.SetTexture("_TileTexG", tg);
                            spMat.SetTextureScale("_TileTexG", info.TileGScale);
                            spMat.SetTextureOffset("_TileTexG", info.TileGOffset);
                        }
                        var tb = ExactStageTexture(textures, info.TileBName);
                        if (tb != null)
                        {
                            tb.wrapMode = TextureWrapMode.Repeat;
                            spMat.SetTexture("_TileTexB", tb);
                            spMat.SetTextureScale("_TileTexB", info.TileBScale);
                            spMat.SetTextureOffset("_TileTexB", info.TileBOffset);
                        }
                        outAmbientMaterials?.Add(spMat);
                        spMat.name = matName;
                        outAllMaterials.Add(spMat);
                        rebuilt[i] = spMat;
                        continue;
                    }

                    // 7. Additive Volumetric Spotlights / BeamLights / WashLights / Lasers / BlinkLights / NeonBack
                    //    (IMPORTANT: exclude StageSubTexAdditive, which is an opaque surface shader!)
                    bool isUvScrollAdd = shaderLow.Contains("uvscroll") &&
                        ((info.HasBlendMode && info.BlendDst >= 0.5f && info.BlendDst <= 1.5f) ||
                         kwLow.Contains("blendmodesubpreset_additive"));
                    bool isBeamLight = shaderLow.Contains("beamlight");
                    bool isNeonBack = shaderLow.Contains("neonback");
                    bool isAdditive = !isSubTexAdditive &&
                        (shaderLow.Contains("addlight") || shaderLow.Contains("additive")
                         || shaderLow.Contains("laser") || isBeamLight || isNeonBack
                         || shaderLow.Contains("blinklight") || shaderLow.Contains("circuitlight")
                         || shaderLow.Contains("starlight") || isUvScrollAdd
                         || matLow.Contains("washlight") || matLow.Contains("footlight")
                         || matLow.Contains("mirrorscan") || matLow.Contains("cilinglight")
                         || matLow.Contains("ceilinglight") || matLow.Contains("laser")
                         || matLow.Contains("beamlight") || matLow.Contains("flare") || matLow.Contains("shaft"));
                    if (isAdditive)
                    {
                        Texture2D beamTex = ExactStageTexture(textures, info.MainTexName)
                            ?? (orig.mainTexture != null ? ExactStageTexture(textures, orig.mainTexture.name) : null);
                        if (beamTex == null)
                        {
                            hideRenderer = true;
                            rebuilt[i] = CharacterBuilder.NewTintedMaterial(null, new Color(1, 1, 1, 0), true);
                            outAllMaterials.Add(rebuilt[i]);
                            continue;
                        }

                        var addMat = new Material(_shStageAdditive) { mainTexture = beamTex };
                        addMat.SetColor("_Color", Color.white);
                        if (info.Name != null)
                        {
                            addMat.mainTextureScale = info.MainTexScale;
                            addMat.mainTextureOffset = info.MainTexOffset;
                            Color c0 = isNeonBack && info.HasBaseColor ? info.BaseColor
                                     : (info.HasMulColor0 ? info.MulColor0 : Color.white);
                            addMat.SetColor("_MulColor0", c0);
                            addMat.SetColor("_MulColor1", info.HasMulColor1 ? info.MulColor1 : Color.white);
                            addMat.SetFloat("_ColorPower", info.HasColorPower ? info.ColorPower : 1f);
                            addMat.SetFloat("_ColorPowerMultiply", Mathf.Max(0.1f, info.ColorPowerMultiply));
                            addMat.SetVector("_ScrollSpeed", info.DiffuseScroll);
                        }

                        // StageBeamLight uses Cull Off (cull=0) + cone/edge Fresnel attenuation + scrolling _NoiseTex
                        if (isBeamLight)
                        {
                            addMat.SetFloat("_Cull", 0f);
                            addMat.SetFloat("_IsBeamLight", 1f);
                            var noiseTex = ExactStageTexture(textures, info.NoiseTexName);
                            if (noiseTex != null)
                            {
                                noiseTex.wrapMode = TextureWrapMode.Repeat;
                                addMat.SetTexture("_NoiseTex", noiseTex);
                                addMat.SetTextureScale("_NoiseTex", info.NoiseTexScale);
                                addMat.SetTextureOffset("_NoiseTex", info.NoiseTexOffset);
                                addMat.SetFloat("_HasNoiseTex", 1f);
                                addMat.SetVector("_NoiseSpeed", new Vector4(info.NoiseSpeed.x, info.NoiseSpeed.y, 0f, 0f));
                            }
                        }

                        // Cygames StageLaser uses Soft Additive (OneMinusDstColor=4, One=1)
                        if (shaderLow.Contains("laser"))
                        {
                            addMat.SetFloat("_SrcBlend", 4f);
                            addMat.SetFloat("_DstBlend", 1f);
                        }

                        bool isDual = shaderLow.Contains("addlightv");
                        addMat.SetFloat("_UseDualColor", isDual ? 1f : 0f);
                        if (info.RenderQueue > 0) addMat.renderQueue = info.RenderQueue;
                        addMat.name = matName;
                        outAllMaterials.Add(addMat);
                        rebuilt[i] = addMat;

                        onAdditiveBound?.Invoke(addMat, matLow, rendererLow);
                        continue;
                    }

                    // 8. Split-Alpha / AlphaTest / Waterfall / TraceparentUV / Transparent StageMirrorGlass / PropsTransparent
                    bool isMirrorGlass = shaderLow.Contains("mirrorglass");
                    bool isUvScrollTrans = shaderLow.Contains("uvscroll") &&
                        ((info.HasBlendMode && info.BlendDst > 4.5f) ||
                         kwLow.Contains("blendmodesubpreset_alphablend"));
                    bool isSplitAlpha = !string.IsNullOrEmpty(info.AlphaTexName)
                        || shaderLow.Contains("trasparent") || shaderLow.Contains("transparent")
                        || shaderLow.Contains("traceparent") // Cygames StageTraceparentUV spelling
                        || shaderLow.Contains("alphatest") || shaderLow.Contains("waterfall")
                        || shaderLow.Contains("vertexcoloranimation") || isMirrorGlass || isUvScrollTrans;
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
                        if (isMirrorGlass)
                        {
                            var disco = ExactStageTexture(textures, info.DiscoTexName) ?? fallbackEnvTex;
                            if (disco != null)
                            {
                                spMat.SetTexture("_DiscoTex", disco);
                                spMat.SetFloat("_HasDiscoTex", 1f);
                                spMat.SetFloat("_DiscoBias", Mathf.Max(0.1f, info.DiscoBias));
                            }
                            // StageMirrorGlass compiled pass uses blend=(3,1) SrcColor One unless _Mode=3 premultiplied
                            if (info.StdDstBlend > 5f)
                            {
                                spMat.SetFloat("_SrcBlend", 1f);
                                spMat.SetFloat("_DstBlend", 10f);
                                spMat.SetFloat("_ZWrite", 0f);
                            }
                            else
                            {
                                spMat.SetFloat("_SrcBlend", 3f);
                                spMat.SetFloat("_DstBlend", 1f);
                                spMat.SetFloat("_ZWrite", 1f);
                            }
                        }
                        if (info.Name != null)
                        {
                            spMat.mainTextureScale = info.MainTexScale;
                            spMat.mainTextureOffset = info.MainTexOffset;
                            Color tint = info.HasPropsColor ? info.PropsColor
                                       : (info.HasMulColor0 ? info.MulColor0 : Color.white);
                            spMat.SetColor("_Color", tint);
                            Vector4 scroll = shaderLow.Contains("waterfall") && info.DiffuseScroll.sqrMagnitude < 1e-5f
                                ? new Vector4(0f, -0.65f, 0f, -0.65f)
                                : new Vector4(info.DiffuseScroll.x, info.DiffuseScroll.y, info.AlphaScroll.x, info.AlphaScroll.y);
                            spMat.SetVector("_ScrollSpeed", scroll);
                        }
                        if (shaderLow.Contains("alphatest"))
                        {
                            spMat.SetFloat("_Cutoff", info.Cutoff > 0f ? info.Cutoff : 0.35f);
                            bool noDepth = shaderLow.Contains("nodepth");
                            spMat.SetFloat("_ZWrite", noDepth ? 0f : 1f);
                            spMat.SetFloat("_Cull", shaderLow.Contains("nocull") ? 0f : 2f);
                            spMat.renderQueue = 2450;
                        }
                        bool useAmb = !shaderLow.Contains("noambient");
                        spMat.SetFloat("_UseAmbient", useAmb ? 1f : 0f);
                        if (useAmb) outAmbientMaterials?.Add(spMat);
                        if (info.RenderQueue > 0) spMat.renderQueue = info.RenderQueue;
                        spMat.name = matName;
                        outAllMaterials.Add(spMat);
                        rebuilt[i] = spMat;
                        continue;
                    }

                    // 9. Planar Floor Mirror (FX/MirrorReflection / PuppetMirrorReflection -> CGSS/StageMirror, ZWrite Off, Offset -1,-1)
                    bool isMirror = !shaderLow.Contains("mirrorball") && !shaderLow.Contains("mirrorglass") && !matLow.Contains("mirrorscan") &&
                        (shaderLow.Contains("mirrorreflection")
                         || matLow.EndsWith("_mirror", StringComparison.Ordinal)
                         || matLow.Contains("_mirror_")
                         || rendererLow.EndsWith("_mirror", StringComparison.Ordinal)
                         || rendererLow.Contains("_mirror_"));
                    if (isMirror && _shStageMirror != null)
                    {
                        Texture2D maskTex = !string.IsNullOrEmpty(info.MainTexName)
                            ? ExactStageTexture(textures, info.MainTexName)
                            : null;
                        var mirMat = new Material(_shStageMirror)
                        {
                            mainTexture = maskTex != null ? maskTex : Texture2D.whiteTexture,
                        };
                        Color mirCol = (info.Name != null && info.Tint.maxColorComponent > 0.01f)
                            ? info.Tint
                            : new Color(0.5f, 0.5f, 0.5f, 1f);
                        mirMat.SetColor("_Color", mirCol);
                        mirMat.SetFloat("_ReflectionRate", 0f);
                        mirMat.name = matName;
                        outAllMaterials.Add(mirMat);
                        rebuilt[i] = mirMat;
                        onMirrorBound?.Invoke(renderer, mirMat);
                        continue;
                    }

                    // 10. StageNeonLight, StageMirrorBall, StageCubemap, StageSubTexAdditive, and Standard StageOpaque
                    bool isNeonLight = shaderLow.Contains("neonlight");
                    Texture2D opTex = isNeonLight
                        ? null
                        : MatchStageTexture(textures, orig, info, matName);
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

                        if (shaderLow.Contains("novcolor"))
                            opMat.SetFloat("_UseVertexColor", 0f);

                        if (isNeonLight)
                        {
                            opMat.SetFloat("_NeonMode", 1f);
                            opMat.SetColor("_Color", info.HasBaseColor ? info.BaseColor : Color.white);
                            opMat.SetColor("_BrightColor", info.HasBrightColor ? info.BrightColor : Color.white);
                            opMat.SetFloat("_ColorPower", info.HasColorPower ? info.ColorPower : 1f);
                        }

                        // StageSubTexAdditive / StageSubTexAdditiveNoAmbient: opaque _MainTex + UV1/UV2 _SubTexture * _MulColor0 * _ColorPower
                        if (isSubTexAdditive && !string.IsNullOrEmpty(info.SubTexName))
                        {
                            var subTex = ExactStageTexture(textures, info.SubTexName);
                            if (subTex != null)
                            {
                                opMat.SetTexture("_SubTexture", subTex);
                                opMat.SetTextureScale("_SubTexture", info.SubTexScale);
                                opMat.SetTextureOffset("_SubTexture", info.SubTexOffset);
                                opMat.SetFloat("_HasSubTex", 1f);
                                bool useUv2 = info.UseUv2 > 0.5f || kwLow.Contains("use_subtex_uv2");
                                opMat.SetFloat("_UseUV2", useUv2 ? 1f : 0f);
                                Color subC = info.HasMulColor0 ? info.MulColor0 : Color.white;
                                float subP = info.HasColorPower ? info.ColorPower : 1f;
                                opMat.SetColor("_SubColor", new Color(subC.r * subP, subC.g * subP, subC.b * subP, 1f));
                            }
                        }

                        // StageMirrorBall / StageMirrorBallShine / StageCubemap sphere-map reflection
                        if (shaderLow.Contains("mirrorball"))
                        {
                            var disco = ExactStageTexture(textures, info.DiscoTexName) ?? fallbackEnvTex;
                            if (disco != null)
                            {
                                opMat.SetTexture("_DiscoTex", disco);
                                opMat.SetFloat("_HasDiscoTex", 1f);
                                opMat.SetFloat("_DiscoBias", Mathf.Max(0.2f, info.DiscoBias));
                                opMat.SetFloat("_DiscoBlend", 1f);
                            }
                        }
                        else if (shaderLow.Contains("stagecubemap") && fallbackEnvTex != null)
                        {
                            opMat.SetTexture("_DiscoTex", fallbackEnvTex);
                            opMat.SetFloat("_HasDiscoTex", 1f);
                            opMat.SetFloat("_DiscoBias", 1f);
                            opMat.SetFloat("_DiscoBlend", info.HasCubemapBlend ? Mathf.Clamp01(info.CubemapBlendAlpha) : 0.15f);
                        }

                        // StageDefault / StageDefaultNoAmbient have NO _Color uniform in Cygames GLSL
                        // (Unity leaves unused _Color=(0.5,0.5,0.5) in m_SavedProperties).
                        Color c = isNeonLight
                            ? (info.HasBaseColor ? info.BaseColor : Color.white)
                            : (info.HasPropsColor
                                ? info.PropsColor
                                : (!isSubTexAdditive && info.HasMulColor0 ? info.MulColor0 : Color.white));
                        if (!isNeonLight) opMat.SetColor("_Color", c);
                        if (info.RenderQueue > 0) opMat.renderQueue = info.RenderQueue;
                        bool useAmb = !isNeonLight && !shaderLow.Contains("noambient");
                        opMat.SetFloat("_UseAmbient", useAmb ? 1f : 0f);
                        if (useAmb) outAmbientMaterials?.Add(opMat);

                        onOpaqueBound?.Invoke(opMat, matLow, rendererLow, c);
                    }
                    else
                    {
                        opMat = CharacterBuilder.NewTintedMaterial(opTex, info.HasMulColor0 ? info.MulColor0 : Color.white, false);
                    }

                    opMat.name = matName;
                    outAllMaterials.Add(opMat);
                    rebuilt[i] = opMat;
                }

                renderer.sharedMaterials = rebuilt;
                if (hideRenderer) renderer.enabled = false;
            }

            return remappedRenderers;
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
            if (_cuttTimeline == null)
            {
                Shader.SetGlobalFloat("_CGSSHasStageAmbient", 0f);
                return;
            }

            if (_cuttTimeline.EvaluateColor1("BgBL", timeSeconds, out Color ambCol, out float ambPow))
            {
                float gain = Mathf.Max(0f, ambPow);
                Color exactAmb = new Color(ambCol.r * gain, ambCol.g * gain, ambCol.b * gain, 1f);
                Shader.SetGlobalColor("_CGSSStageAmbient", exactAmb);
                Shader.SetGlobalFloat("_CGSSHasStageAmbient", 1f);
                for (int i = 0; i < _ambientMaterials.Count; i++)
                {
                    var m = _ambientMaterials[i];
                    if (m != null) m.SetColor("_AmbientColor", exactAmb);
                }
            }
            else
            {
                Shader.SetGlobalColor("_CGSSStageAmbient", Color.white);
                Shader.SetGlobalFloat("_CGSSHasStageAmbient", 0f);
            }

            for (int i = 0; i < _color1Bindings.Count; i++)
            {
                var b = _color1Bindings[i];
                if (b.Material == null) continue;
                if (_cuttTimeline.EvaluateColor1(b.TrackName, timeSeconds, out Color mc, out float mp))
                {
                    float pwr = Mathf.Max(0f, mp);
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
                    w.Material.SetFloat("_ColorPower", Mathf.Max(0f, p));
                }
            }

            for (int i = 0; i < _objectBindings.Count; i++)
            {
                var ob = _objectBindings[i];
                if (ob.Target == null) continue;
                if (_cuttTimeline.EvaluateObject(ob.TrackName, timeSeconds, out var ok))
                {
                    if (ok.EnablePosition) ob.Target.localPosition = ok.Position;
                    if (ok.EnableRotate) ob.Target.localRotation = Quaternion.Euler(ok.Rotate);
                    if (ok.EnableScale) ob.Target.localScale = ok.Scale;
                    if (ob.Renderers != null)
                    {
                        for (int r = 0; r < ob.Renderers.Length; r++)
                            if (ob.Renderers[r] != null) ob.Renderers[r].enabled = ok.RenderEnable;
                    }
                }
            }

            for (int i = 0; i < _animBindings.Count; i++)
            {
                var ab = _animBindings[i];
                if (ab.Anim == null || ab.Clips == null || ab.Clips.Count == 0) continue;
                if (_cuttTimeline.EvaluateAnim(ab.TrackName, timeSeconds, out var ak, out float animT))
                {
                    int clipIdx = Mathf.Clamp(ak.AnimationId, 0, ab.Clips.Count - 1);
                    var clip = ab.Clips[clipIdx];
                    if (clip == null) continue;
                    float len = Mathf.Max(0.01f, clip.length);
                    float sample = ak.WrapMode == (int)WrapMode.PingPong ? Mathf.PingPong(animT, len) :
                        ak.WrapMode == (int)WrapMode.Loop || ak.WrapMode == 0 ? Mathf.Repeat(animT, len) : Mathf.Clamp(animT, 0f, len);
                    clip.SampleAnimation(ab.Anim.gameObject, sample);
                }
            }

            if (_cuttTimeline.EvaluateGlobalFog(timeSeconds, out var fogKey) && fogKey.IsDistance)
            {
                RenderSettings.fog = true;
                RenderSettings.fogColor = new Color(fogKey.Color.r, fogKey.Color.g, fogKey.Color.b, 1f);
                if (fogKey.FogMode == 1)
                {
                    RenderSettings.fogMode = FogMode.Linear;
                    RenderSettings.fogStartDistance = fogKey.Start;
                    RenderSettings.fogEndDistance = Mathf.Max(fogKey.Start + 1f, fogKey.End);
                }
                else
                {
                    RenderSettings.fogMode = FogMode.Exponential;
                    RenderSettings.fogDensity = Mathf.Max(0f, fogKey.ExpDensity);
                }
            }
            else
            {
                RenderSettings.fog = false;
            }
        }

        /// <summary>
        /// Orients stage spotlight beams and lens flare quads toward the active camera
        /// matching Cygames's <c>BillboardController</c> (<c>_type</c> 0=LockYAxis, 1=LockZAxis, 2=Free).
        /// </summary>
        public void UpdateBillboards(Transform camTransform)
        {
            if (camTransform == null || _billboards.Count == 0) return;
            Vector3 camPos = camTransform.position;

            for (int i = 0; i < _billboards.Count; i++)
            {
                var bb = _billboards[i];
                if (bb.Target == null) continue;
                bb.Target.localRotation = bb.BaseLocalRotation;

                if (bb.Type == 0)
                {
                    // UpdateLockYAxis: rotate around current local Y axis (spotlight beam direction)
                    Vector3 axis = bb.Target.rotation * Vector3.up;
                    Vector3 toCam = camPos - bb.Target.position;
                    Vector3 proj = toCam - axis * Vector3.Dot(axis, toCam);
                    if (proj.sqrMagnitude > 1e-8f)
                        bb.Target.rotation = Quaternion.LookRotation(proj, axis);
                }
                else if (bb.Type == 1)
                {
                    // UpdateLockZAxis: roll local Y toward camera in local XY plane
                    Vector3 localCam = Quaternion.Inverse(bb.Target.rotation) * (camPos - bb.Target.position);
                    Vector2 xy = new Vector2(localCam.x, localCam.y);
                    if (xy.sqrMagnitude > 1e-8f)
                    {
                        xy.Normalize();
                        bb.Target.rotation = bb.Target.rotation *
                            Quaternion.FromToRotation(Vector3.up, new Vector3(xy.x, xy.y, 0f));
                    }
                }
                else
                {
                    Vector3 toCam = camPos - bb.Target.position;
                    if (toCam.sqrMagnitude > 1e-8f)
                        bb.Target.rotation = Quaternion.LookRotation(toCam, camTransform.up);
                }
            }
        }

        /// <summary>
        /// Renders the planar stage floor reflection (<c>FX/MirrorReflection</c>) when
        /// enabled by <c>Cutt</c> <c>environmentDataLists</c>.
        /// </summary>
        public void UpdatePlanarMirror(Camera mainCam)
        {
            if (_mirrors.Count == 0 || mainCam == null) return;

            bool mirrorOn = false;
            float mirrorRate = 0f;
            if (_cuttTimeline != null)
                _cuttTimeline.EvaluateEnvironment(Time, out mirrorOn, out mirrorRate);

            if (!mirrorOn || mirrorRate <= 0.005f)
            {
                for (int i = 0; i < _mirrors.Count; i++)
                    if (_mirrors[i].Renderer != null) _mirrors[i].Renderer.enabled = false;
                return;
            }

            EnsureMirrorCameraResources();

            var primary = _mirrors[0];
            float planeY = primary.Renderer != null ? primary.Renderer.transform.position.y : 0f;
            Vector3 planePos = new Vector3(0f, planeY, 0f);
            Vector3 planeNormal = Vector3.up;

            for (int i = 0; i < _mirrors.Count; i++)
                if (_mirrors[i].Renderer != null) _mirrors[i].Renderer.enabled = false;

            Matrix4x4 refl = Matrix4x4.identity;
            refl.m11 = -1f;
            refl.m13 = 2f * planeY;

            _mirrorCam.CopyFrom(mainCam);
            _mirrorCam.enabled = false;
            _mirrorCam.clearFlags = CameraClearFlags.SolidColor;
            _mirrorCam.backgroundColor = mainCam.backgroundColor;
            _mirrorCam.targetTexture = _mirrorRt;
            _mirrorCam.worldToCameraMatrix = mainCam.worldToCameraMatrix * refl;

            Vector3 cPos = _mirrorCam.worldToCameraMatrix.MultiplyPoint(planePos + planeNormal * 0.02f);
            Vector3 cNormal = _mirrorCam.worldToCameraMatrix.MultiplyVector(planeNormal).normalized;
            Vector4 clipPlane = new Vector4(cNormal.x, cNormal.y, cNormal.z, -Vector3.Dot(cPos, cNormal));
            _mirrorCam.projectionMatrix = mainCam.CalculateObliqueMatrix(clipPlane);

            bool prevInvert = GL.invertCulling;
            try
            {
                GL.invertCulling = !prevInvert;
                _mirrorCam.Render();
            }
            finally
            {
                GL.invertCulling = prevInvert;
            }

            for (int i = 0; i < _mirrors.Count; i++)
            {
                var m = _mirrors[i];
                if (m.Material != null)
                {
                    m.Material.SetTexture("_ReflectionTex", _mirrorRt);
                    m.Material.SetFloat("_ReflectionRate", mirrorRate);
                }
                if (m.Renderer != null) m.Renderer.enabled = true;
            }
        }

        void EnsureMirrorCameraResources()
        {
            if (_mirrorRt == null)
            {
                _mirrorRt = new RenderTexture(512, 512, 16, RenderTextureFormat.ARGB32)
                {
                    name = "CGSS_StageMirrorRT",
                    useMipMap = false,
                    autoGenerateMips = false,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                _mirrorRt.Create();
            }
            if (_mirrorCamGo == null || _mirrorCam == null)
            {
                if (_mirrorCamGo != null) UnityEngine.Object.Destroy(_mirrorCamGo);
                _mirrorCamGo = new GameObject("live mirror camera");
                if (_stage != null) _mirrorCamGo.transform.SetParent(_stage.transform, false);
                _mirrorCam = _mirrorCamGo.AddComponent<Camera>();
                _mirrorCam.enabled = false;
            }
        }

        void ClearMirrorResources()
        {
            if (_mirrorCam != null) _mirrorCam.targetTexture = null;
            if (_mirrorCamGo != null) UnityEngine.Object.Destroy(_mirrorCamGo);
            _mirrorCamGo = null;
            _mirrorCam = null;
            if (_mirrorRt != null)
            {
                _mirrorRt.Release();
                UnityEngine.Object.Destroy(_mirrorRt);
                _mirrorRt = null;
            }
        }

        public Color EvaluateDancerTint(int slotIndex)
        {
            if (_cuttTimeline != null && _cuttTimeline.EvaluateCharaLighting(slotIndex, Time, out Color tint))
                return tint;
            return Color.white;
        }

        public void ApplyGlobalCharaLight(Quaternion cameraRotation)
        {
            if (_cuttTimeline != null &&
                _cuttTimeline.EvaluateGlobalLight(Time, cameraRotation, out Vector3 lDir, out Vector4 rimRates))
            {
                Shader.SetGlobalVector("_CGSSGlobalLightDir", new Vector4(lDir.x, lDir.y, lDir.z, 0f));
                Shader.SetGlobalVector("_CGSSGlobalLightRates", rimRates);
            }
            else
            {
                Shader.SetGlobalVector("_CGSSGlobalLightDir", new Vector4(0f, 0.9659f, 0.2588f, 0f));
                Shader.SetGlobalVector("_CGSSGlobalLightRates", new Vector4(1f, 0f, 1f, 1f));
            }
        }

        public void EvaluateCharacterLighting(out Color centerTint, out Color otherTint)
        {
            centerTint = EvaluateDancerTint(0);
            otherTint = EvaluateDancerTint(1);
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
            return CameraPose(out position, out rotation, out _, out _, out _);
        }

        public bool CameraPose(out Vector3 position, out Quaternion rotation, out float fov)
        {
            return CameraPose(out position, out rotation, out fov, out _, out _);
        }

        public bool CameraPose(out Vector3 position, out Quaternion rotation, out float fov,
                               out float nearClip, out float farClip)
        {
            fov = 26f;
            nearClip = 0.03f;
            farClip = 250f;
            if (_cuttTimeline != null && _cuttTimeline.HasCamera &&
                _cuttTimeline.Evaluate(Time, _dancerRoots, _dancerMetrics, _stage != null ? _stage.transform : null,
                                       out position, out rotation, out fov, out nearClip, out farClip))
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

            ClearMirrorResources();
            RenderSettings.fog = false;
            Shader.SetGlobalFloat("_CGSSHasStageAmbient", 0f);
            Shader.SetGlobalVector("_CGSSGlobalLightRates", Vector4.zero);

            foreach (var m in _stageMaterials)
                if (m != null) UnityEngine.Object.Destroy(m);
            _stageMaterials.Clear();
            _ambientMaterials.Clear();
            _washLights.Clear();
            _color1Bindings.Clear();
            _objectBindings.Clear();
            _animBindings.Clear();
            _billboards.Clear();
            _mirrors.Clear();
            _stageSceneInfo = default;

            if (_stage != null) UnityEngine.Object.Destroy(_stage);
            _stage = null;
            _stageAnim = null;
            _cameraState = null;
            _cameraClip = null;
            _cameraPos = null;
            _cameraLook = null;
            _cameraRoot = null;
            _embeddedMotions.Clear();
            _cameraMasks.Clear();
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

        readonly Dictionary<string, MeshFilter[]> _cameraMasks = new();

        public MeshFilter[] CameraMask(string name)
        {
            if (_cameraMasks.TryGetValue(name, out var filters)) return filters;
            var bundle = TryLoad("3d_multicameramask_" + name + CgssBundles.Unity3dExt);
            var prefab = bundle?.LoadAllAssets<GameObject>().FirstOrDefault();
            filters = prefab ? prefab.GetComponentsInChildren<MeshFilter>(true) : null;
            if (filters == null || filters.Length == 0 || filters.Any(f => !f.sharedMesh))
            {
                Debug.LogWarning($"[cutt] Missing camera mask: {name}");
                filters = null;
            }
            return _cameraMasks[name] = filters;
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
