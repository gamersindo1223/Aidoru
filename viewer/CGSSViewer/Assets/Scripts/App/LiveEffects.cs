using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using UnityEngine;
using UnityEngine.Rendering;

namespace CGSSViewer.App
{
    /// <summary>
    /// Drives all live concert stage LED monitors (<c>movie_A</c>, <c>movie_A_2</c>,
    /// <c>movie_B</c>, <c>movie_C</c>), synchronized <c>Cutt</c> <c>monitorControlList</c>
    /// UV movie switching, jacket boards, and the 3D audience penlights.
    ///
    /// Preserves <c>CGSS/StageMonitor</c> materials in-place so each stage's LED
    /// dot-matrix reticulation filter (<c>_FilterTex</c>) and brightness curve
    /// remain intact while animating UV movie frame cells.
    /// </summary>
    public sealed class LiveEffects : IDisposable
    {
        const string SongTableBundle = "3d_live.unity3d";
        const string StageCommonHqBundle = "3d_stage_common_hq.unity3d";
        const string StageCommonBundle = "3d_stage_common.unity3d";
        const string CyalumeFallbackHqBundle = "3d_cyalume_m000_hq.unity3d";
        const string CyalumeFallbackBundle = "3d_cyalume_m000.unity3d";
        const string CharaShadowBundle = "3d_charaeffect_shadow_0001.unity3d";
        const string CharaSpotlightBundle = "3d_charaeffect_spotlight_0001.unity3d";
        const string UvBundlePrefix = "3d_uvm_";
        const string OwnPrefix = "live fx";
        const int CyalumeAnimFrames = 16;
        const float CyalumeWaveFps = 20f;
        const float CyalumePatternIntervalSec = 16f;

        sealed class UvClip
        {
            public string BundleName;
            public Texture2D[] Sheets;
            public Texture2D[] Masks;
            public bool FilmReady;
            public Texture2D Texture => Sheets != null && Sheets.Length > 0 ? Sheets[0] : null;
            public int Frames;
            public int FramesPerImage;
            public int Columns;
            public int Rows;
            public float Fps;
            public bool IsLoop;
        }

        sealed class MonitorSlot
        {
            public Renderer Renderer;
            public Material OriginalMaterial;
            public Material InstanceMaterial;
            public bool WasEnabled;
            public bool HasLedFilter;
            public float DefaultColorPower = 1f;
            public int CameraIndex = -1;
            public string Channel;
            public UvClip StaticClip;
            public Texture2D StaticImage;
            public UvClip ActiveClip;
            public int LastFrame = -1;
        }

        readonly BundleIndex _index;
        readonly BundleHost _host;

        readonly Dictionary<int, Texture2D> _jackets = new Dictionary<int, Texture2D>();
        readonly Dictionary<string, UvClip> _uvCache = new Dictionary<string, UvClip>(StringComparer.OrdinalIgnoreCase);
        readonly List<MonitorSlot> _monitors = new List<MonitorSlot>();
        readonly List<UvClip> _availableClips = new List<UvClip>();
        UvClip[] _songUvSlots = Array.Empty<UvClip>();

        GameObject _stageRoot;
        CuttTimeline _timeline;
        CuttTimeline.StageSceneInfo _stageInfo;
        bool _attached;
        bool _disposed;
        string _status = "live effects: ready";

        // One camera, one render target per simultaneous feed.
        GameObject _monitorCamGo;
        Camera _monitorCam;
        readonly Dictionary<int, RenderTexture> _monitorTargets = new Dictionary<int, RenderTexture>();
        Texture2D _darkScreenTex;
        readonly HashSet<int> _renderedFeeds = new HashSet<int>();

        // Manual / single-screen UV state (for --uv CLI or bare stages without monitors)
        UvClip _manualClip;
        UvClip _primaryClip;
        Material _quadUvMaterial;
        GameObject _uvScreen;
        int _quadLastFrame = -1;

        // Fallback jacket quad when stage has no monitor meshes
        Material _jacketMaterial;
        Texture2D _jacketTexture;
        GameObject _jacketBoard;

        // Authentic 3D audience cyalume penlights (pf_stg_cyalume_r_001_hq / r_002_hq)
        Material _cyalumeMaterial;
        Texture2D[] _cyalumeSheets = Array.Empty<Texture2D>();
        GameObject _cyalumeRoot;
        int _cyalumeVertexCount;
        int _lastCyalumeFrame = -1;
        int _lastCyalumeSheet = -1;

        // Per-dancer ground shadows (fakeShadow / Chara/Shadow) & follow-spot floor decals (FollowSpotLightController)
        sealed class DancerFloorDecal
        {
            public Transform DancerRoot;
            public Transform WaistBone;
            public float BaseWaistOffset = 0.85f;
            public GameObject ShadowGo;
            public Renderer ShadowRenderer;
            public Material ShadowMat;
            public GameObject SpotGo;
            public Renderer SpotRenderer;
            public Material SpotMat;
        }
        readonly List<DancerFloorDecal> _floorDecals = new List<DancerFloorDecal>();
        GameObject _floorDecalsRoot;
        Texture2D _shadowTex;
        bool _shadowTexOwned;
        Texture2D _spotTex;
        bool _spotTexOwned;
        bool _floorTexturesLoaded;

        bool _songTableTried;
        List<SongRow> _songs;

        public LiveEffects(BundleIndex index, BundleHost host)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _host = host ?? throw new ArgumentNullException(nameof(host));
        }

        /// <summary>True while at least one UV movie is active.</summary>
        public bool HasUv => _primaryClip != null || _manualClip != null || _availableClips.Count > 0;

        /// <summary>What the last operation did, for logs or status display.</summary>
        public string Status => _status;
        public Func<int, bool> SlotVisible;

        public Texture2D Jacket(int musicId)
        {
            if (_disposed || musicId <= 0) return null;

            if (_jackets.TryGetValue(musicId, out var cached) && cached != null)
                return cached;
            _jackets.Remove(musicId);

            string bundleName = "jacket_" + musicId + ".unity3d";
            if (!_index.TryGet(bundleName, out var info) || !info.Present)
                return null;

            try
            {
                var textures = _host.Textures(bundleName);
                var texture =
                    textures.FirstOrDefault(t => t != null && t.name.EndsWith("_m", StringComparison.Ordinal)) ??
                    textures.FirstOrDefault(t => t != null && t.name.EndsWith("_s", StringComparison.Ordinal)) ??
                    textures.FirstOrDefault(t => t != null);
                if (texture == null) return null;

                _jackets[musicId] = texture;
                return texture;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] jacket {musicId}: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Explicitly opens one UV movie bundle (used by <c>--uv</c> CLI or direct preview)
        /// and binds it to stage monitors (or a fallback quad if no stage is loaded yet).
        /// </summary>
        public bool OpenUv(string bundleName)
        {
            if (_disposed) return false;

            var clip = TryLoadUvClip(bundleName, out string reason);
            if (clip == null)
            {
                _status = reason;
                return false;
            }

            ClearMonitorsAndQuads();
            _manualClip = clip;
            _primaryClip = clip;
            _availableClips.Clear();
            _availableClips.Add(clip);
            _songUvSlots = new[] { clip };

            BindStageMonitorsOrQuad();

            _status = $"uv {clip.BundleName}: {clip.Frames} frames @ {clip.Fps:0.##} fps, " +
                      $"{clip.Columns}x{clip.Rows} grid, {clip.Texture.width}x{clip.Texture.height}" +
                      (_monitors.Count > 0 ? $" -> {_monitors.Count} monitors" : " -> quad");
            Debug.Log($"[fx] {_status}");
            return true;
        }

        public bool FindUvForSong(int songId)
        {
            if (_disposed) return false;
            if (songId <= 0)
            {
                _status = "uv: no song id";
                return false;
            }

            LoadSongUvPalette(songId, songId);
            if (_availableClips.Count > 0)
            {
                _primaryClip = _availableClips[0];
                _manualClip = null;
                ClearMonitorsAndQuads();
                BindStageMonitorsOrQuad();
                return true;
            }

            _status = "uv: no movie for song " + songId;
            return false;
        }

        public void Attach(GameObject stageRoot, int songId, int musicId,
                           CuttTimeline timeline = null, CuttTimeline.StageSceneInfo stageInfo = default)
        {
            if (_disposed) return;

            var savedManual = _manualClip;
            if (_attached) Detach();

            _stageRoot = stageRoot;
            _timeline = timeline;
            _stageInfo = stageInfo;
            _attached = true;
            _manualClip = savedManual;

            _jacketTexture = musicId > 0 ? Jacket(musicId) : null;

            if (_manualClip != null)
            {
                _primaryClip = _manualClip;
                _availableClips.Clear();
                _availableClips.Add(_manualClip);
                _songUvSlots = new[] { _manualClip };
            }
            else
            {
                LoadSongUvPalette(songId, musicId);
                _primaryClip = _availableClips.Count > 0 ? _availableClips[0] : null;
            }

            BindStageMonitorsOrQuad();

            var parts = new List<string>();
            if (_availableClips.Count > 0)
                parts.Add($"uv {_availableClips.Count} clips ({_monitors.Count} screens)");
            else
                parts.Add("uv none");

            // Attach fallback jacket board only when stage had fewer than 2 monitors or no UV clips
            bool jacket = false;
            if (_jacketTexture != null && _monitors.Count == 0)
                jacket = AttachFallbackJacketQuad();
            else if (_jacketTexture != null)
                jacket = true;
            parts.Add(jacket ? "jacket " + musicId : "no jacket");

            bool cyalume = AttachCyalume(songId, musicId, stageInfo);
            parts.Add(cyalume ? $"cyalume 3d ({_cyalumeVertexCount}v, {_cyalumeSheets.Length} sheets)" : "no cyalume");

            _status = string.Join(" | ", parts);
            Debug.Log($"[fx] attach song={songId} music={musicId}: {_status}");
        }

        public void Tick(float time, bool playing)
        {
            if (_disposed) return;
            if (float.IsNaN(time) || float.IsInfinity(time)) return;

            TickMonitors(time);
            AnimateCyalume(time);
        }

        public void UpdateMonitorCamera(float time, IReadOnlyList<Transform> dancers, Transform rigRoot, Color bgColor)
        {
            if (_disposed || !_attached || _timeline == null || !_timeline.HasMonitorCamera) return;

            // Hide all live feeds until every view has rendered to prevent cross-camera feedback.
            _renderedFeeds.Clear();
            foreach (var slot in _monitors)
                if (slot.CameraIndex >= 0 && slot.InstanceMaterial != null)
                    slot.InstanceMaterial.mainTexture = EnsureDarkScreenTex();

            foreach (var slot in _monitors)
            {
                int id = slot.CameraIndex;
                if (id < 0 || _renderedFeeds.Contains(id) || !_timeline.EvaluateMonitorCamera(time, dancers, rigRoot,
                        out bool camOn, out var pos, out var rot, out float fov, id) || !camOn) continue;

                EnsureMonitorCameraResources(id);
                _monitorCam.transform.SetPositionAndRotation(pos, rot);
                _monitorCam.fieldOfView = fov;
                _monitorCam.backgroundColor = bgColor;
                _monitorCam.targetTexture = _monitorTargets[id];
                _monitorCam.Render();
                _renderedFeeds.Add(id);
            }

            foreach (var slot in _monitors)
                if (_renderedFeeds.Contains(slot.CameraIndex) && slot.InstanceMaterial != null)
                    slot.InstanceMaterial.mainTexture = _monitorTargets[slot.CameraIndex];
        }

        void EnsureMonitorCameraResources(int id)
        {
            if (!_monitorTargets.TryGetValue(id, out var rt) || rt == null)
            {
                rt = new RenderTexture(512, 288, 24, RenderTextureFormat.ARGB32)
                {
                    name = "CGSS_MonitorCameraRT_" + id,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
                rt.Create();
                _monitorTargets[id] = rt;
            }

            if (_monitorCamGo == null || _monitorCam == null)
            {
                if (_monitorCamGo != null) UnityEngine.Object.Destroy(_monitorCamGo);
                _monitorCamGo = new GameObject(OwnPrefix + " monitor camera");
                if (_stageRoot != null)
                    _monitorCamGo.transform.SetParent(_stageRoot.transform, false);
                _monitorCam = _monitorCamGo.AddComponent<Camera>();
                _monitorCam.enabled = false; // driven explicitly via Render()
                _monitorCam.clearFlags = CameraClearFlags.SolidColor;
                _monitorCam.nearClipPlane = 0.15f;
                _monitorCam.farClipPlane = 180f;
                _monitorCam.allowHDR = true;
                _monitorCam.allowMSAA = false;
            }
        }

        Texture2D EnsureDarkScreenTex()
        {
            if (_darkScreenTex != null) return _darkScreenTex;
            _darkScreenTex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                name = "CGSS_DarkMonitor",
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color32(8, 8, 10, 255);
            _darkScreenTex.SetPixels32(new[] { px, px, px, px });
            _darkScreenTex.Apply(false, true);
            return _darkScreenTex;
        }

        void ClearMonitorCamera()
        {
            _renderedFeeds.Clear();
            if (_monitorCam != null) _monitorCam.targetTexture = null;
            if (_monitorCamGo != null) UnityEngine.Object.Destroy(_monitorCamGo);
            _monitorCamGo = null;
            _monitorCam = null;
            foreach (var rt in _monitorTargets.Values)
            {
                if (rt == null) continue;
                rt.Release();
                UnityEngine.Object.Destroy(rt);
            }
            _monitorTargets.Clear();
        }

        public void Detach()
        {
            ClearMonitorsAndQuads();
            ClearMonitorCamera();
            ClearFallbackJacketQuad();
            ClearCyalume();
            ClearFloorDecals();
            _availableClips.Clear();
            _songUvSlots = Array.Empty<UvClip>();
            _primaryClip = null;
            _manualClip = null;
            _jacketTexture = null;
            _timeline = null;
            _stageInfo = default;
            _stageRoot = null;
            _attached = false;
            _status = "live effects: detached";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
            if (_darkScreenTex != null)
            {
                UnityEngine.Object.Destroy(_darkScreenTex);
                _darkScreenTex = null;
            }
            if (_shadowTexOwned && _shadowTex != null)
                UnityEngine.Object.Destroy(_shadowTex);
            _shadowTex = null;
            _shadowTexOwned = false;
            if (_spotTexOwned && _spotTex != null)
                UnityEngine.Object.Destroy(_spotTex);
            _spotTex = null;
            _spotTexOwned = false;
            _floorTexturesLoaded = false;
            _uvCache.Clear();
            _jackets.Clear();
            _songs = null;
        }

        // ----------------------------------------------------- Multi-Monitor UV

        void LoadSongUvPalette(int songId, int musicId)
        {
            _availableClips.Clear();
            _songUvSlots = Array.Empty<UvClip>();

            if (EnsureSongTable())
            {
                var row = (songId > 0 ? _songs.FirstOrDefault(s => s.Id == songId) : null)
                       ?? (musicId > 0 ? _songs.FirstOrDefault(s => s.MusicId == musicId) : null)
                       ?? (songId > 0 ? _songs.FirstOrDefault(s => s.MusicId == songId) : null);
                if (row != null && row.Uv.Count > 0)
                {
                    _songUvSlots = new UvClip[row.Uv.Count];
                    for (int i = 0; i < row.Uv.Count; i++)
                    {
                        var clip = TryLoadUvClip(row.Uv[i], out _);
                        _songUvSlots[i] = clip;
                        if (clip != null && !_availableClips.Contains(clip))
                            _availableClips.Add(clip);
                    }
                }
            }

            if (_availableClips.Count == 0 && songId > 0)
            {
                foreach (string fallback in new[]
                {
                    "3d_uvm_uv_movie_" + songId + "_001.unity3d",
                    "3d_uvm_uv_movie_music" + songId + "_001.unity3d",
                    musicId > 0 ? "3d_uvm_uv_movie_music" + musicId + "_001.unity3d" : null,
                })
                {
                    if (fallback == null) continue;
                    var clip = TryLoadUvClip(fallback, out _);
                    if (clip != null)
                    {
                        _availableClips.Add(clip);
                        break;
                    }
                }
            }
        }

        UvClip TryLoadUvClip(string rawName, out string error)
        {
            error = null;
            string name = UvBundleName(rawName);
            if (name == null)
            {
                error = "uv: no bundle name";
                return null;
            }

            if (_uvCache.TryGetValue(name, out var cached) && cached != null && cached.Texture != null)
                return cached;

            if (!_index.TryGet(name, out var info) || !info.Present)
            {
                error = "uv " + name + ": not in the cache";
                return null;
            }

            UvMovieInfo movie;
            Texture2D[] sheets;
            Texture2D[] masks;
            try
            {
                var bundle = _host.Load(name);
                var text = bundle == null
                    ? null
                    : bundle.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
                if (text == null)
                {
                    error = "uv " + name + ": no frame data";
                    return null;
                }

                movie = JsonUtility.FromJson<UvMovieInfo>(text.text);
                var textures = _host.Textures(name);
                // ETC1 masks are separate textures, not additional animation frames.
                var ordered = textures.Where(t => t != null).OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase);
                sheets = ordered.Where(t => !t.name.EndsWith("_mask", StringComparison.OrdinalIgnoreCase)).ToArray();
                masks = ordered.Where(t => t.name.EndsWith("_mask", StringComparison.OrdinalIgnoreCase)).ToArray();
            }
            catch (Exception e)
            {
                error = "uv " + name + ": " + e.Message;
                Debug.LogWarning($"[fx] {error}");
                return null;
            }

            if (movie == null || movie.FrameInfo == null || movie.FrameInfo.Count <= 0 ||
                sheets == null || sheets.Length == 0)
            {
                error = "uv " + name + ": empty frame table or texture";
                return null;
            }

            var frameInfo = movie.FrameInfo;
            // ponytail: only composite complete, regular atlases; timed loop regions need a sequence player.
            bool filmReady = movie.ImageCount == sheets.Length && movie.FremePerWidth > 0 &&
                movie.FremePerImage > 0 && movie.FremePerImage % movie.FremePerWidth == 0 &&
                frameInfo.Fps > 0f && frameInfo.Count <= (long)movie.FremePerImage * sheets.Length &&
                frameInfo.Size != null && Mathf.Approximately(frameInfo.Size.x, 1f / movie.FremePerWidth) &&
                Mathf.Approximately(frameInfo.Size.y, (float)movie.FremePerWidth / movie.FremePerImage) &&
                frameInfo.StartOffsetSec == 0f && frameInfo.EndOffsetSec == 0f &&
                frameInfo.StartLoopSec == 0f && frameInfo.EndLoopSec == 0f && frameInfo.LoopCount == 0 &&
                masks.Length == (movie.ExistMaskTex ? sheets.Length : 0);
            for (int i = 0; i < sheets.Length; i++)
            {
                sheets[i].wrapMode = TextureWrapMode.Clamp;
                if (!filmReady) continue;
                string expected = movie.Name + "_tex_" + i.ToString("D2");
                filmReady = string.Equals(sheets[i].name, expected, StringComparison.OrdinalIgnoreCase);
                if (!movie.ExistMaskTex) continue;
                masks[i].wrapMode = TextureWrapMode.Clamp;
                filmReady &= string.Equals(masks[i].name, expected + "_mask", StringComparison.OrdinalIgnoreCase) &&
                    masks[i].width == sheets[i].width && masks[i].height == sheets[i].height;
            }

            int columns = movie.FremePerWidth;
            int rows = movie.FremePerImage > 0 && columns > 0 ? movie.FremePerImage / columns : 0;
            if (columns <= 0 || rows <= 0)
            {
                float cellWidth = movie.FrameInfo.Size != null ? movie.FrameInfo.Size.x : 0f;
                float cellHeight = movie.FrameInfo.Size != null ? movie.FrameInfo.Size.y : 0f;
                columns = cellWidth > 0f ? Mathf.Max(1, Mathf.RoundToInt(1f / cellWidth)) : 8;
                rows = cellHeight > 0f ? Mathf.Max(1, Mathf.RoundToInt(1f / cellHeight)) : columns;
            }

            int framesPerImage = movie.FremePerImage > 0 ? movie.FremePerImage : (columns * rows);
            framesPerImage = Mathf.Max(1, framesPerImage);
            int maxCapacity = (int)Math.Min(int.MaxValue, (long)framesPerImage * sheets.Length);
            int frames = Mathf.Clamp(movie.FrameInfo.Count, 1, maxCapacity);
            float fps = movie.FrameInfo.Fps > 0f ? movie.FrameInfo.Fps : 30f;

            var loaded = new UvClip
            {
                BundleName = name,
                Sheets = sheets,
                Masks = masks,
                FilmReady = filmReady,
                Frames = frames,
                FramesPerImage = framesPerImage,
                Columns = columns,
                Rows = rows,
                Fps = fps,
                IsLoop = movie.FrameInfo.IsLoop,
            };
            _uvCache[name] = loaded;
            return loaded;
        }

        void BindStageMonitorsOrQuad()
        {
            var foundScreens = FindMonitorRenderers(_stageRoot);
            if (foundScreens.Count > 0)
            {
                foreach (var screen in foundScreens)
                {
                    string channel = ClassifyMonitorChannel(screen);
                    UvClip fallbackClip = ChooseFallbackClip(channel);
                    Texture2D staticImg = (fallbackClip == null && _availableClips.Count == 0) ? _jacketTexture : null;
                    if (fallbackClip == null && staticImg == null)
                    {
                        if (_timeline == null || !_timeline.MonitorTracks.ContainsKey(channel)) continue;
                        staticImg = EnsureDarkScreenTex();
                    }

                    var origMat = screen.sharedMaterial;
                    Material instMat;
                    if (origMat != null && origMat.shader != null &&
                        origMat.shader.name.IndexOf("StageMonitor", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // Clone StageMonitor material so _FilterTex LED reticulation & _Color stay intact!
                        instMat = new Material(origMat) { name = origMat.name + "_live" };
                    }
                    else
                    {
                        instMat = NewScreenMaterial(fallbackClip != null ? fallbackClip.Texture : staticImg);
                    }

                    bool hasFilter = instMat.HasProperty("_UseFilter") && instMat.GetFloat("_UseFilter") > 0.5f;
                    float defPower = instMat.HasProperty("_MonitorColorPower") ? instMat.GetFloat("_MonitorColorPower") : 1f;

                    var slot = new MonitorSlot
                    {
                        Renderer = screen,
                        OriginalMaterial = origMat,
                        InstanceMaterial = instMat,
                        WasEnabled = screen.enabled,
                        HasLedFilter = hasFilter,
                        DefaultColorPower = defPower,
                        Channel = channel,
                        StaticClip = fallbackClip,
                        StaticImage = staticImg,
                    };

                    screen.sharedMaterial = instMat;
                    screen.enabled = true;
                    _monitors.Add(slot);
                    ApplyMonitorSlot(slot, 0f);
                }
                return;
            }

            // Do not turn a masked PostFilm atlas into a second, opaque stage billboard.
            var quadClip = _manualClip ?? _primaryClip;
            if (quadClip != null && (_manualClip != null || _timeline == null || quadClip.Masks.Length == 0))
            {
                _quadUvMaterial = NewScreenMaterial(quadClip.Texture);
                _quadLastFrame = -1;
                ApplyClipToMaterial(_quadUvMaterial, quadClip, 0f, ref _quadLastFrame);
                _uvScreen = NewQuad(OwnPrefix + " uv screen", _quadUvMaterial,
                    _stageRoot != null ? _stageRoot.transform : null,
                    new Vector3(0f, 2.5f, 6f), new Vector2(8f, 4.5f));
            }
        }

        UvClip ChooseFallbackClip(string channel)
        {
            if (_manualClip != null) return _manualClip;
            if (_availableClips.Count == 0) return null;

            switch (channel)
            {
                case "MonitorB":
                    return _availableClips.Count > 1 ? _availableClips[1] : _availableClips[0];
                case "MonitorC":
                    // Prefer stage-specific UV movie (e.g. uv_movie_3001_001) or 3rd clip if present
                    return _availableClips.Count > 2
                        ? _availableClips[Mathf.Min(3, _availableClips.Count - 1)]
                        : _availableClips[_availableClips.Count - 1];
                default:
                    // Prefer free/music rich graphics over solid wipe slot 0 when no timeline is present
                    if (_timeline == null && _availableClips.Count > 1)
                    {
                        var rich = _availableClips.FirstOrDefault(c =>
                            c.BundleName.Contains("music") || c.BundleName.Contains("free"));
                        if (rich != null) return rich;
                    }
                    return _availableClips[0];
            }
        }

        UvClip ResolveDispClip(int dispId)
        {
            // In CGSS Cutt monitorControlList:
            //   dispID <= 0 : live MonitorCamera / dark screen (never uvmovie00!)
            //   dispID 1..16: 1-based index into uvmovie00..uvmovie15
            if (dispId <= 0) return null;
            int idx = dispId - 1;
            if (idx >= 0 && idx < _songUvSlots.Length && _songUvSlots[idx] != null)
                return _songUvSlots[idx];
            return null;
        }

        void TickMonitors(float time)
        {
            for (int i = 0; i < _monitors.Count; i++)
                ApplyMonitorSlot(_monitors[i], time);

            var quadClip = _manualClip ?? _primaryClip;
            if (_uvScreen != null && _quadUvMaterial != null && quadClip != null)
                ApplyClipToMaterial(_quadUvMaterial, quadClip, time, ref _quadLastFrame);
        }

        void ApplyMonitorSlot(MonitorSlot slot, float time)
        {
            if (slot.InstanceMaterial == null) return;

            UvClip clip = slot.StaticClip;
            float sampleTime = time;
            slot.CameraIndex = -1;

            if (_manualClip == null && _timeline != null &&
                _timeline.EvaluateMonitor(slot.Channel, time, out var key, out _))
            {
                if (slot.HasLedFilter && slot.InstanceMaterial.HasProperty("_MonitorColorPower"))
                {
                    float cp = key.ColorPower > 0.001f ? key.ColorPower : slot.DefaultColorPower;
                    slot.InstanceMaterial.SetFloat("_MonitorColorPower", cp);
                }

                if (key.InputSource == 1 || (key.InputSource == 0 && key.DispId == 0))
                    slot.CameraIndex = key.DispId;
                clip = key.InputSource == 0 ? ResolveDispClip(key.DispId) : null;
                if (clip == null)
                {
                    slot.ActiveClip = null;
                    slot.LastFrame = -1;
                    slot.InstanceMaterial.mainTexture = EnsureDarkScreenTex();
                    slot.InstanceMaterial.mainTextureScale = Vector2.one;
                    slot.InstanceMaterial.mainTextureOffset = Vector2.zero;
                    return;
                }
                _timeline.EvaluateMonitor(slot.Channel, time, clip.Fps, out _, out sampleTime);
            }

            if (clip != null)
            {
                if (slot.ActiveClip != clip)
                {
                    slot.ActiveClip = clip;
                    slot.LastFrame = -1;
                    slot.InstanceMaterial.mainTexture = clip.Texture;
                }
                ApplyClipToMaterial(slot.InstanceMaterial, clip, sampleTime, ref slot.LastFrame);
            }
            else if (slot.StaticImage != null && slot.InstanceMaterial.mainTexture != slot.StaticImage)
            {
                slot.InstanceMaterial.mainTexture = slot.StaticImage;
                slot.InstanceMaterial.mainTextureScale = Vector2.one;
                slot.InstanceMaterial.mainTextureOffset = Vector2.zero;
            }
        }

        static void ApplyClipToMaterial(Material mat, UvClip clip, float time, ref int lastFrame)
        {
            if (mat == null || clip == null || clip.Frames <= 0 ||
                clip.Sheets == null || clip.Sheets.Length == 0) return;

            int frame = ClipFrame(clip, time, 0, false);
            if (frame < 0 || frame == lastFrame) return;
            var sheet = clip.Sheets[frame / clip.FramesPerImage];
            if (sheet == null) return;
            lastFrame = frame;
            var st = FrameUV(clip, frame, sheet);
            mat.mainTexture = sheet;
            mat.mainTextureScale = new Vector2(st.x, st.y);
            mat.mainTextureOffset = new Vector2(st.z, st.w);
        }

        static int ClipFrame(UvClip clip, float time, int offset, bool reverse)
        {
            float position = Mathf.Max(0f, time) * clip.Fps;
            if (!(position < int.MaxValue - offset)) return -1;
            int frame = Mathf.FloorToInt(position) + offset;
            frame = clip.IsLoop ? frame % clip.Frames : Mathf.Min(frame, clip.Frames - 1);
            return reverse ? clip.Frames - 1 - frame : frame;
        }

        static Vector4 FrameUV(UvClip clip, int frame, Texture2D sheet)
        {
            int cell = frame % clip.FramesPerImage;
            float w = 1f / clip.Columns, h = 1f / clip.Rows;
            float u = 0.5f / sheet.width, v = 0.5f / sheet.height;
            // Atlas rows begin at V=0. Inset half a texel to avoid sampling adjacent frames.
            return new Vector4(w - 2f * u, h - 2f * v, cell % clip.Columns * w + u, cell / clip.Columns * h + v);
        }

        internal bool TryFilmFrame(CuttTimeline.PostFilmKey key, float time, float aspect,
                                   out Texture2D sheet, out Texture2D mask, out Vector4 st)
        {
            sheet = mask = null;
            st = default;
            // PostFilm IDs are zero-based song slots, unlike one-based monitor dispID.
            int id = key.MovieResId;
            if (!_attached || _manualClip != null || id < 0 || id >= _songUvSlots.Length ||
                key.MovieFrameOffset < 0 || !(key.MovieSpeed >= 0f) || key.MovieAspectRatioMode < 0 ||
                key.MovieAspectRatioMode > 1) return false;
            var clip = _songUvSlots[id];
            if (clip == null || !clip.FilmReady) return false;
            float elapsed = (time * CuttTimeline.TargetFps - key.Frame) / CuttTimeline.TargetFps;
            if (!(elapsed >= 0f)) return false;
            int frame = ClipFrame(clip, elapsed * key.MovieSpeed, key.MovieFrameOffset, key.MovieReverse);
            if (frame < 0) return false;
            int index = frame / clip.FramesPerImage;
            sheet = clip.Sheets[index];
            mask = clip.Masks.Length > 0 ? clip.Masks[index] : Texture2D.whiteTexture;
            if (sheet == null || mask == null) return false;
            st = FrameUV(clip, frame, sheet);
            if (key.MovieAspectRatioMode == 1)
            {
                var target = key.MovieTargetAspectRatio;
                if (!(target.x > 0f && target.y > 0f)) return false;
                float ratio = target.x / target.y / aspect;
                float w = st.x * Mathf.Min(1f, 1f / ratio), h = st.y * Mathf.Min(1f, ratio);
                st = new Vector4(w, h, st.z + (st.x - w) * 0.5f, st.w + (st.y - h) * 0.5f);
            }
            Debug.Assert(st.z >= 0f && st.w >= 0f && st.x + st.z <= 1.00001f && st.y + st.w <= 1.00001f,
                "UV movie sample crosses an atlas boundary");
            return st.x > 0f && st.y > 0f;
        }

        void ClearMonitorsAndQuads()
        {
            for (int i = 0; i < _monitors.Count; i++)
            {
                var m = _monitors[i];
                if (m.Renderer != null)
                {
                    if (m.OriginalMaterial != null)
                        m.Renderer.sharedMaterial = m.OriginalMaterial;
                    m.Renderer.enabled = m.WasEnabled;
                }
                if (m.InstanceMaterial != null)
                    UnityEngine.Object.Destroy(m.InstanceMaterial);
            }
            _monitors.Clear();

            if (_uvScreen != null) UnityEngine.Object.Destroy(_uvScreen);
            _uvScreen = null;

            if (_quadUvMaterial != null) UnityEngine.Object.Destroy(_quadUvMaterial);
            _quadUvMaterial = null;
            _quadLastFrame = -1;
        }

        static List<Renderer> FindMonitorRenderers(GameObject root)
        {
            var result = new List<Renderer>();
            if (root == null) return result;

            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || !renderer.enabled) continue;
                string objectName = renderer.gameObject.name;
                if (objectName.StartsWith(OwnPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var mat = renderer.sharedMaterial;
                string shaderName = mat != null && mat.shader != null ? mat.shader.name : "";

                // LiveStage.RemapStageMaterials promotes true video screens (Movie_A, Movie_B, Movie_C)
                // to CGSS/StageMonitor while keeping static-textured stage props (e.g. Movie_F/G/H pillars)
                // on CGSS/StageOpaque. Match CGSS/StageMonitor strictly to avoid hijacking stage props!
                bool isStageMonitor = shaderName.IndexOf("StageMonitor", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isStageMonitor)
                    result.Add(renderer);
            }
            return result;
        }

        string ClassifyMonitorChannel(Renderer renderer)
        {
            string matName = renderer.sharedMaterial != null ? renderer.sharedMaterial.name : "";
            const string suffix = " (Instance)";
            if (matName.EndsWith(suffix, StringComparison.Ordinal))
                matName = matName.Substring(0, matName.Length - suffix.Length);

            // _movieType describes a role, not an identity. Several monitors can share it.
            if (_stageInfo.MovieMaterialIndices != null &&
                _stageInfo.MovieMaterialIndices.TryGetValue(matName, out int index) && index >= 0 && index < 26)
                return "Monitor" + (char)('A' + index);

            string names = (matName + " " + renderer.gameObject.name).ToUpperInvariant();
            foreach (string tag in new[] { "MOVIE_", "MONITOR_", "MONITOR" })
            {
                int start = names.IndexOf(tag, StringComparison.Ordinal);
                int at = start + tag.Length;
                if (start >= 0 && at < names.Length && names[at] >= 'A' && names[at] <= 'Z' &&
                    (at + 1 == names.Length || !char.IsLetter(names[at + 1])))
                    return "Monitor" + names[at];
            }
            return "MonitorA";
        }

        static string UvBundleName(string bundleName)
        {
            if (string.IsNullOrWhiteSpace(bundleName)) return null;

            string name = bundleName.Trim().Replace('\\', '/').ToLowerInvariant();
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.EndsWith(".unity3d", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - 8);
            if (name.Length == 0) return null;
            if (!name.StartsWith(UvBundlePrefix, StringComparison.Ordinal))
                name = UvBundlePrefix + name;
            return name + ".unity3d";
        }

        // ------------------------------------------------------------ jacket

        bool AttachFallbackJacketQuad()
        {
            ClearFallbackJacketQuad();
            if (_jacketTexture == null) return false;

            _jacketMaterial = NewScreenMaterial(_jacketTexture);
            if (_jacketMaterial == null || _jacketMaterial.shader == null)
            {
                if (_jacketMaterial != null) UnityEngine.Object.Destroy(_jacketMaterial);
                _jacketMaterial = null;
                return false;
            }

            _jacketBoard = NewQuad(OwnPrefix + " jacket", _jacketMaterial,
                _stageRoot != null ? _stageRoot.transform : null,
                new Vector3(7.5f, 2.2f, 5f), new Vector2(2.4f, 2.4f));
            return true;
        }

        void ClearFallbackJacketQuad()
        {
            if (_jacketBoard != null) UnityEngine.Object.Destroy(_jacketBoard);
            _jacketBoard = null;

            if (_jacketMaterial != null) UnityEngine.Object.Destroy(_jacketMaterial);
            _jacketMaterial = null;
        }

        // ----------------------------------------------------------- cyalume

        bool AttachCyalume(int songId, int musicId, CuttTimeline.StageSceneInfo stageInfo)
        {
            ClearCyalume();

            _cyalumeSheets = LoadSongCyalumeSheets(songId, musicId);
            if (_cyalumeSheets.Length == 0)
            {
                Debug.LogWarning("[fx] cyalume: no audience texture in the cache");
                return false;
            }

            var prefab = LoadStageCyalumePrefab(stageInfo.IsRoundCyalume);
            if (prefab == null)
            {
                Debug.LogWarning("[fx] cyalume: no 3d_stage_common(_hq) cyalume prefab in the cache");
                return false;
            }

            try
            {
                _cyalumeMaterial = NewCyalumeMaterial(_cyalumeSheets[0]);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] cyalume material: {e.Message}");
                ClearCyalume();
                return false;
            }
            if (_cyalumeMaterial == null || _cyalumeMaterial.shader == null)
            {
                ClearCyalume();
                return false;
            }

            _cyalumeRoot = UnityEngine.Object.Instantiate(prefab);
            _cyalumeRoot.name = OwnPrefix + " cyalume";
            _cyalumeRoot.transform.SetParent(
                _stageRoot != null ? _stageRoot.transform : null, false);
            _cyalumeRoot.transform.localPosition = stageInfo.CyalumeOffset;
            _cyalumeRoot.transform.localRotation = Quaternion.identity;
            _cyalumeRoot.transform.localScale = Vector3.one;

            _cyalumeVertexCount = 0;
            var renderers = _cyalumeRoot.GetComponentsInChildren<MeshRenderer>(true);
            bool hasRichSubmesh = renderers.Any(r => r != null &&
                r.gameObject.name.IndexOf("_r_", StringComparison.OrdinalIgnoreCase) >= 0);

            foreach (var r in renderers)
            {
                if (r == null) continue;
                // When instantiating a controller prefab containing both _d_ (index-colored) and _r_ (white vertex color for pre-colored song sheets), keep _r_ only
                if (hasRichSubmesh && r.gameObject.name.IndexOf("_d_", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.enabled = false;
                    continue;
                }

                r.sharedMaterial = _cyalumeMaterial;
                r.enabled = true;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.lightProbeUsage = LightProbeUsage.Off;
                r.reflectionProbeUsage = ReflectionProbeUsage.Off;

                var mf = r.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                    _cyalumeVertexCount += mf.sharedMesh.vertexCount;
            }

            _lastCyalumeFrame = -1;
            _lastCyalumeSheet = 0;
            AnimateCyalume(0f);
            return _cyalumeVertexCount > 0;
        }

        GameObject LoadStageCyalumePrefab(bool isRound)
        {
            string wantedRich = isRound ? "pf_stg_cyalume_r_002_hq" : "pf_stg_cyalume_r_001_hq";
            string wantedSd = isRound ? "pf_stg_cyalume_r_002" : "pf_stg_cyalume_r_001";
            string ctrlRich = isRound ? "pf_stg_cyalume_controller_round_hq" : "pf_stg_cyalume_controller_hq";
            string ctrlSd = isRound ? "pf_stg_cyalume_controller_round" : "pf_stg_cyalume_controller";

            foreach (string bundleName in new[] { StageCommonHqBundle, StageCommonBundle })
            {
                if (!_index.TryGet(bundleName, out var info) || !info.Present) continue;
                try
                {
                    var bundle = _host.Load(bundleName);
                    if (bundle == null) continue;
                    var gos = bundle.LoadAllAssets().OfType<GameObject>().Where(g => g != null).ToArray();
                    var found =
                        gos.FirstOrDefault(g => string.Equals(g.name, wantedRich, StringComparison.OrdinalIgnoreCase)) ??
                        gos.FirstOrDefault(g => string.Equals(g.name, wantedSd, StringComparison.OrdinalIgnoreCase)) ??
                        gos.FirstOrDefault(g => string.Equals(g.name, ctrlRich, StringComparison.OrdinalIgnoreCase)) ??
                        gos.FirstOrDefault(g => string.Equals(g.name, ctrlSd, StringComparison.OrdinalIgnoreCase));
                    if (found != null) return found;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[fx] {bundleName}: {e.Message}");
                }
            }
            return null;
        }

        Texture2D[] LoadSongCyalumeSheets(int songId, int musicId)
        {
            int modMusic = musicId > 0 ? (musicId % 1000) : 0;
            var candidates = new List<string>(8);
            if (songId > 0) candidates.Add($"3d_cyalume_m{songId:D3}_hq.unity3d");
            if (modMusic > 0) candidates.Add($"3d_cyalume_m{modMusic:D3}_hq.unity3d");
            if (musicId > 0) candidates.Add($"3d_cyalume_m{musicId}_hq.unity3d");
            if (songId > 0) candidates.Add($"3d_cyalume_m{songId:D3}.unity3d");
            if (modMusic > 0) candidates.Add($"3d_cyalume_m{modMusic:D3}.unity3d");
            candidates.Add(CyalumeFallbackHqBundle);
            candidates.Add(CyalumeFallbackBundle);

            foreach (string name in candidates)
            {
                if (!_index.TryGet(name, out var info) || !info.Present) continue;
                try
                {
                    var sheets = _host.Textures(name)
                        .Where(t => t != null)
                        .OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    if (sheets.Length == 0) continue;
                    for (int i = 0; i < sheets.Length; i++)
                    {
                        sheets[i].wrapMode = TextureWrapMode.Repeat;
                        sheets[i].filterMode = FilterMode.Bilinear;
                    }
                    return sheets;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[fx] cyalume {name}: {e.Message}");
                }
            }
            return Array.Empty<Texture2D>();
        }

        void AnimateCyalume(float time)
        {
            if (_cyalumeMaterial == null || _cyalumeSheets == null || _cyalumeSheets.Length == 0)
                return;

            float t = Mathf.Max(0f, time);
            if (_cyalumeSheets.Length > 1)
            {
                int sheetIdx = Mathf.FloorToInt(t / CyalumePatternIntervalSec) % _cyalumeSheets.Length;
                if (sheetIdx != _lastCyalumeSheet)
                {
                    _lastCyalumeSheet = sheetIdx;
                    _cyalumeMaterial.mainTexture = _cyalumeSheets[sheetIdx];
                }
            }

            // 16 vertical frames stored in V=[0..1], base mesh UVs occupy top strip V=[15/16..1]
            int frame = Mathf.FloorToInt(t * CyalumeWaveFps) % CyalumeAnimFrames;
            if (frame != _lastCyalumeFrame)
            {
                _lastCyalumeFrame = frame;
                _cyalumeMaterial.mainTextureScale = Vector2.one;
                _cyalumeMaterial.mainTextureOffset = new Vector2(0f, -frame / (float)CyalumeAnimFrames);
            }
        }

        void ClearCyalume()
        {
            if (_cyalumeRoot != null) UnityEngine.Object.Destroy(_cyalumeRoot);
            _cyalumeRoot = null;

            if (_cyalumeMaterial != null) UnityEngine.Object.Destroy(_cyalumeMaterial);
            _cyalumeMaterial = null;

            _cyalumeSheets = Array.Empty<Texture2D>();
            _cyalumeVertexCount = 0;
            _lastCyalumeFrame = -1;
            _lastCyalumeSheet = -1;
        }

        // ----------------------------------------------------- Ground Shadows & Follow-Spot Decals

        /// <summary>
        /// Updates per-dancer ground drop shadows (<c>fakeShadow</c> / <c>Cygames/3DLive/Chara/Shadow</c>)
        /// and Cutt-animated follow-spot light pools (<c>FollowSpotLightController</c> /
        /// <c>FollowSpotCenter</c> / <c>FollowSpotOther</c>) on the stage floor beneath each dancer.
        /// Call after dance animation and formation offsets have updated dancer transforms.
        /// </summary>
        public void UpdateDancerFloorEffects(float time, IReadOnlyList<Transform> dancers)
        {
            if (_disposed || !_attached) return;
            if (dancers == null || dancers.Count == 0)
            {
                SetFloorDecalsVisible(false);
                return;
            }

            EnsureFloorTextures();
            EnsureFloorDecalPool(dancers.Count);

            var shadowShader = Resources.Load<Shader>("CGSSCharaShadow") ?? Shader.Find("CGSS/CharaShadow");
            var addShader = Resources.Load<Shader>("CGSSAdditive") ?? Shader.Find("CGSS/Additive");

            for (int i = 0; i < _floorDecals.Count; i++)
            {
                var decal = _floorDecals[i];
                Transform root = i < dancers.Count ? dancers[i] : null;
                bool activeDancer = root != null && root.gameObject.activeInHierarchy && Mathf.Abs(root.position.y) < 50f;
                if (!activeDancer || (SlotVisible != null && !SlotVisible(i)))
                {
                    if (decal.ShadowRenderer != null) decal.ShadowRenderer.enabled = false;
                    if (decal.SpotRenderer != null) decal.SpotRenderer.enabled = false;
                    continue;
                }

                if (decal.DancerRoot != root)
                {
                    decal.DancerRoot = root;
                    decal.WaistBone = FindChildNamed(root, "Hip") ?? FindChildNamed(root, "Waist") ?? root;
                    decal.BaseWaistOffset = Mathf.Clamp(decal.WaistBone.position.y - root.position.y, 0.45f, 1.25f);
                }

                Vector3 anchorPos = decal.WaistBone != null ? decal.WaistBone.position : root.position;
                float floorY = root.position.y;

                // 1. Ground blob shadow (fakeShadow.cs + pf_stg_shadow_0001: 2.0m disk, height-faded)
                if (decal.ShadowGo == null && shadowShader != null)
                {
                    decal.ShadowMat = new Material(shadowShader) { mainTexture = _shadowTex };
                    decal.ShadowMat.SetColor("_ShadowColor", Color.black);
                    decal.ShadowMat.SetFloat("_ShadowIntensity", 0.72f);
                    decal.ShadowGo = NewFloorQuad($"chara_shadow_{i}", decal.ShadowMat, _floorDecalsRoot.transform, 1.55f);
                    decal.ShadowRenderer = decal.ShadowGo.GetComponent<MeshRenderer>();
                }
                if (decal.ShadowGo != null && decal.ShadowMat != null)
                {
                    float lift = Mathf.Clamp(anchorPos.y - (floorY + decal.BaseWaistOffset), 0f, 1f);
                    float intensity = 0.72f * (1f - lift);
                    decal.ShadowGo.transform.position = new Vector3(anchorPos.x, floorY + 0.004f, anchorPos.z);
                    decal.ShadowMat.SetFloat("_ShadowIntensity", intensity);
                    if (decal.ShadowRenderer != null)
                        decal.ShadowRenderer.enabled = intensity > 0.01f;
                }

                // 2. Follow-spot floor decal (FollowSpotLightController: md_stg_FollowSpotLight_A 2m * 1.7 = 3.4m)
                Color spotCol = Color.white;
                float spotPower = 0f;
                bool hasSpot = _timeline != null && _timeline.EvaluateFollowSpot(i, time, out spotCol, out spotPower) && spotPower > 0.001f;
                if (hasSpot)
                {
                    if (decal.SpotGo == null && addShader != null)
                    {
                        decal.SpotMat = new Material(addShader) { mainTexture = _spotTex };
                        decal.SpotMat.SetFloat("_Cull", 0f);
                        decal.SpotMat.SetFloat("_SrcBlend", 1f); // One
                        decal.SpotMat.SetFloat("_DstBlend", 1f); // One (Additive)
                        decal.SpotMat.SetColor("_Color", Color.white);
                        decal.SpotMat.SetFloat("_ColorPowerMultiply", 1f);
                        decal.SpotMat.renderQueue = 2995;
                        decal.SpotGo = NewFloorQuad($"follow_spot_{i}", decal.SpotMat, _floorDecalsRoot.transform, 3.4f);
                        decal.SpotRenderer = decal.SpotGo.GetComponent<MeshRenderer>();
                    }
                    if (decal.SpotGo != null && decal.SpotMat != null)
                    {
                        decal.SpotGo.transform.position = new Vector3(anchorPos.x, floorY + 0.008f, anchorPos.z);
                        decal.SpotMat.SetColor("_MulColor0", spotCol);
                        decal.SpotMat.SetFloat("_ColorPower", spotPower);
                        if (decal.SpotRenderer != null)
                            decal.SpotRenderer.enabled = true;
                    }
                }
                else
                {
                    if (decal.SpotRenderer != null) decal.SpotRenderer.enabled = false;
                }
            }
        }

        void EnsureFloorDecalPool(int count)
        {
            if (_floorDecalsRoot == null)
                _floorDecalsRoot = new GameObject("CGSS_FloorDecals");
            while (_floorDecals.Count < count)
                _floorDecals.Add(new DancerFloorDecal());
        }

        void SetFloorDecalsVisible(bool visible)
        {
            for (int i = 0; i < _floorDecals.Count; i++)
            {
                if (_floorDecals[i].ShadowRenderer != null) _floorDecals[i].ShadowRenderer.enabled = visible;
                if (_floorDecals[i].SpotRenderer != null) _floorDecals[i].SpotRenderer.enabled = visible;
            }
        }

        void ClearFloorDecals()
        {
            for (int i = 0; i < _floorDecals.Count; i++)
            {
                if (_floorDecals[i].ShadowMat != null) UnityEngine.Object.Destroy(_floorDecals[i].ShadowMat);
                if (_floorDecals[i].SpotMat != null) UnityEngine.Object.Destroy(_floorDecals[i].SpotMat);
            }
            _floorDecals.Clear();
            if (_floorDecalsRoot != null) UnityEngine.Object.Destroy(_floorDecalsRoot);
            _floorDecalsRoot = null;
        }

        void EnsureFloorTextures()
        {
            if (_floorTexturesLoaded) return;
            _floorTexturesLoaded = true;

            _shadowTex = TryLoadEffectTexture(CharaShadowBundle);
            if (_shadowTex == null)
            {
                _shadowTex = BuildRadialDiskTexture("procedural_chara_shadow", 128, 0.48f, 2.2f);
                _shadowTexOwned = true;
            }
            else
            {
                _shadowTex.wrapMode = TextureWrapMode.Clamp;
                _shadowTex.filterMode = FilterMode.Bilinear;
            }

            _spotTex = TryLoadEffectTexture(CharaSpotlightBundle);
            if (_spotTex == null)
            {
                _spotTex = BuildRadialDiskTexture("procedural_follow_spot", 128, 1.0f, 1.8f);
                _spotTexOwned = true;
            }
            else
            {
                _spotTex.wrapMode = TextureWrapMode.Clamp;
                _spotTex.filterMode = FilterMode.Bilinear;
            }
        }

        Texture2D TryLoadEffectTexture(string bundleName)
        {
            if (!_index.TryGet(bundleName, out var info) || !info.Present)
                return null;
            try
            {
                var texs = _host.Textures(bundleName);
                return texs.FirstOrDefault(t => t != null);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] floor effect texture {bundleName}: {e.Message}");
                return null;
            }
        }

        static Texture2D BuildRadialDiskTexture(string name, int size, float peak, float falloff)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            var px = new Color32[size * size];
            float inv = 2f / (size - 1);
            for (int y = 0; y < size; y++)
            {
                float dy = y * inv - 1f;
                for (int x = 0; x < size; x++)
                {
                    float dx = x * inv - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float v = Mathf.Clamp01(1f - r);
                    v = Mathf.Pow(v, falloff) * peak;
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
                    px[y * size + x] = new Color32(b, b, b, 255);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }

        static GameObject NewFloorQuad(string name, Material material, Transform parent, float diameter)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = UnitQuad();
            var renderer = go.AddComponent<MeshRenderer>();
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            go.transform.localScale = new Vector3(diameter, diameter, 1f);
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        static Transform FindChildNamed(Transform root, string targetName)
        {
            if (root == null) return null;
            if (string.Equals(root.name, targetName, StringComparison.OrdinalIgnoreCase)) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var found = FindChildNamed(root.GetChild(i), targetName);
                if (found != null) return found;
            }
            return null;
        }

        static Material NewScreenMaterial(Texture texture)
        {
            var stageMon = Resources.Load<Shader>("CGSSStageMonitor") ?? Shader.Find("CGSS/StageMonitor");
            if (stageMon != null) return new Material(stageMon) { mainTexture = texture };
            var shader = Shader.Find("Unlit/Texture");
            if (shader != null) return new Material(shader) { mainTexture = texture };
            return CharacterBuilder.NewMaterial(texture);
        }

        static Material NewCyalumeMaterial(Texture texture)
        {
            var cyaShader = Resources.Load<Shader>("CGSSCyalume") ?? Shader.Find("CGSS/Cyalume");
            if (cyaShader != null)
            {
                var mat = new Material(cyaShader) { mainTexture = texture };
                mat.SetColor("_Color", new Color(1.05f, 1.05f, 1.05f, 1f));
                return mat;
            }

            var sprites = Shader.Find("Sprites/Default");
            if (sprites != null) return new Material(sprites) { mainTexture = texture };
            return CharacterBuilder.NewMaterial(texture, true);
        }

        static GameObject NewQuad(string name, Material material, Transform parent,
                                  Vector3 localPosition, Vector2 size)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = UnitQuad();
            go.AddComponent<MeshRenderer>();

            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = new Vector3(size.x, size.y, 1f);

            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        static Mesh _unitQuad;

        static Mesh UnitQuad()
        {
            if (_unitQuad != null) return _unitQuad;
            _unitQuad = new Mesh
            {
                name = "unit-quad",
                vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f),
                },
                uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) },
                triangles = new[] { 0, 3, 1, 3, 0, 2 },
            };
            _unitQuad.RecalculateNormals();
            _unitQuad.RecalculateBounds();
            return _unitQuad;
        }

        // ------------------------------------------------------- song table

        bool EnsureSongTable()
        {
            if (_songTableTried) return _songs != null;
            _songTableTried = true;

            try
            {
                var bundle = _host.Load(SongTableBundle);
                var text = bundle == null
                    ? null
                    : bundle.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
                if (text == null) return false;

                _songs = ParseSongs(text.text);
                return _songs != null && _songs.Count > 0;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] {SongTableBundle}: {e.Message}");
                return false;
            }
        }

        static List<SongRow> ParseSongs(string csv)
        {
            var lines = csv.Split('\n');
            if (lines.Length < 2) return null;

            var header = SplitCsv(lines[0]);
            int id = HeaderIndex(header, "id");
            int music = HeaderIndex(header, "debug_music_data_id");
            if (music < 0) music = HeaderLike(header, "music", "id");
            if (id < 0) return null;

            var uvColumns = new List<int>();
            for (int i = 0; i < header.Count; i++)
            {
                string name = header[i].Trim().TrimStart('\uFEFF');
                if (name.StartsWith("uvmovie", StringComparison.OrdinalIgnoreCase))
                    uvColumns.Add(i);
            }
            if (uvColumns.Count == 0) return null;

            var songs = new List<SongRow>();
            for (int lineAt = 1; lineAt < lines.Length; lineAt++)
            {
                string line = lines[lineAt];
                if (line.Trim().Length == 0) continue;

                var cells = SplitCsv(line);
                if (cells.Count <= id) continue;
                if (!int.TryParse(cells[id].Trim(), out int songId)) continue;

                var row = new SongRow { Id = songId };
                if (music >= 0 && music < cells.Count &&
                    int.TryParse(cells[music].Trim(), out int musicId))
                    row.MusicId = musicId;

                // Keep positional alignment with uvmovie00..uvmovie15 so 1-based Cutt dispID indexes accurately!
                foreach (int column in uvColumns)
                    row.Uv.Add(column < cells.Count ? cells[column].Trim() : "");
                songs.Add(row);
            }
            return songs;
        }

        static int HeaderIndex(List<string> header, string name)
        {
            for (int i = 0; i < header.Count; i++)
                if (string.Equals(header[i].Trim().TrimStart('\uFEFF'), name,
                        StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        static int HeaderLike(List<string> header, params string[] parts)
        {
            for (int i = 0; i < header.Count; i++)
            {
                string name = header[i].Trim().TrimStart('\uFEFF');
                bool all = true;
                foreach (string part in parts)
                    if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        all = false;
                        break;
                    }
                if (all) return i;
            }
            return -1;
        }

        static List<string> SplitCsv(string line)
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

        [Serializable]
        sealed class UvSize
        {
            public float x;
            public float y;
        }

        [Serializable]
        sealed class UvFrameInfo
        {
            public int Count;
            public float EndOffsetSec;
            public float Fps;
            public bool IsLoop;
            public UvSize Size;
            public float StartLoopSec;
            public float EndLoopSec;
            public int LoopCount;
            public float StartOffsetSec;
        }

        [Serializable]
        sealed class UvMovieInfo
        {
            public UvFrameInfo FrameInfo;
            public int FremePerImage;
            public int FremePerWidth;
            public int ImageCount;
            public bool ExistMaskTex;
            public string Name;
        }

        sealed class SongRow
        {
            public int Id;
            public int MusicId;
            public readonly List<string> Uv = new List<string>();
        }
    }
}
