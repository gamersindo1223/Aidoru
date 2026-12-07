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
        const string CyalumeBundle = "3d_cyalume_m000.unity3d";
        const string UvBundlePrefix = "3d_uvm_";
        const string OwnPrefix = "live fx";

        sealed class UvClip
        {
            public string BundleName;
            public Texture2D Texture;
            public int Frames;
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
        bool _attached;
        bool _disposed;
        string _status = "live effects: ready";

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

        // Audience cyalume penlights
        Material _cyalumeMaterial;
        Texture2D _cyalumeTexture;
        bool _cyalumeTextureOwned;
        GameObject _cyalumeRoot;
        Mesh _cyalumeMesh;
        Vector3[] _cyalumeVertices;
        Color32[] _cyalumeColors;
        Pen[] _pens;
        bool _cyalumeVertexColors;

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

        public void Attach(GameObject stageRoot, int songId, int musicId, CuttTimeline timeline = null)
        {
            if (_disposed) return;

            var savedManual = _manualClip;
            if (_attached) Detach();

            _stageRoot = stageRoot;
            _timeline = timeline;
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

            bool cyalume = AttachCyalume();
            parts.Add(cyalume ? "cyalume " + (_pens != null ? _pens.Length : 0) : "no cyalume");

            _status = string.Join(" | ", parts);
            Debug.Log($"[fx] attach song={songId} music={musicId}: {_status}");
        }

        public void Tick(float time, bool playing)
        {
            if (_disposed) return;
            if (float.IsNaN(time) || float.IsInfinity(time)) return;

            TickMonitors(time);
            if (playing) AnimateCyalume(time);
        }

        public void Detach()
        {
            ClearMonitorsAndQuads();
            ClearFallbackJacketQuad();
            ClearCyalume();
            _availableClips.Clear();
            _songUvSlots = Array.Empty<UvClip>();
            _primaryClip = null;
            _manualClip = null;
            _jacketTexture = null;
            _timeline = null;
            _stageRoot = null;
            _attached = false;
            _status = "live effects: detached";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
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
                        _songUvSlots = new[] { clip };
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
            Texture2D texture;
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
                texture = (movie != null && !string.IsNullOrEmpty(movie.Name)
                        ? textures.FirstOrDefault(t => t != null && t.name == movie.Name)
                        : null) ??
                    textures.FirstOrDefault(t => t != null);
            }
            catch (Exception e)
            {
                error = "uv " + name + ": " + e.Message;
                Debug.LogWarning($"[fx] {error}");
                return null;
            }

            if (movie == null || movie.FrameInfo == null || movie.FrameInfo.Count <= 0 || texture == null)
            {
                error = "uv " + name + ": empty frame table or texture";
                return null;
            }

            texture.wrapMode = TextureWrapMode.Clamp;

            int columns = movie.FremePerWidth;
            int rows = movie.FremePerImage > 0 && columns > 0 ? movie.FremePerImage / columns : 0;
            if (columns <= 0 || rows <= 0)
            {
                float cellWidth = movie.FrameInfo.Size != null ? movie.FrameInfo.Size.x : 0f;
                float cellHeight = movie.FrameInfo.Size != null ? movie.FrameInfo.Size.y : 0f;
                columns = cellWidth > 0f ? Mathf.Max(1, Mathf.RoundToInt(1f / cellWidth)) : 8;
                rows = cellHeight > 0f ? Mathf.Max(1, Mathf.RoundToInt(1f / cellHeight)) : columns;
            }

            int frames = movie.FrameInfo.Count;
            if (frames > columns * rows)
                rows = Mathf.CeilToInt((float)frames / columns);
            frames = Mathf.Clamp(frames, 1, columns * rows);
            float fps = movie.FrameInfo.Fps > 0f ? movie.FrameInfo.Fps : 30f;

            var loaded = new UvClip
            {
                BundleName = name,
                Texture = texture,
                Frames = frames,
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
                    if (fallbackClip == null && staticImg == null) continue;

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

                    var slot = new MonitorSlot
                    {
                        Renderer = screen,
                        OriginalMaterial = origMat,
                        InstanceMaterial = instMat,
                        WasEnabled = screen.enabled,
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

            // No monitor mesh on stage (or bare scene): create fallback UV quad behind dancers
            var quadClip = _manualClip ?? _primaryClip;
            if (quadClip != null)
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
            // In CGSS Cutt monitorControlList, dispID is 1-based into uvmovie00..uvmovie15
            int idx = dispId - 1;
            if (idx >= 0 && idx < _songUvSlots.Length && _songUvSlots[idx] != null)
                return _songUvSlots[idx];
            if (dispId >= 0 && dispId < _songUvSlots.Length && _songUvSlots[dispId] != null)
                return _songUvSlots[dispId];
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

            if (_manualClip == null && _timeline != null &&
                _timeline.EvaluateMonitor(slot.Channel, time, out var key, out float localTime))
            {
                var fromDisp = ResolveDispClip(key.DispId);
                if (fromDisp != null)
                {
                    clip = fromDisp;
                    sampleTime = localTime;
                }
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
            if (mat == null || clip == null || clip.Frames <= 0) return;

            int frame = Mathf.FloorToInt(Mathf.Max(0f, time) * clip.Fps);
            if (clip.IsLoop)
                frame = ((frame % clip.Frames) + clip.Frames) % clip.Frames;
            else
                frame = Mathf.Clamp(frame, 0, clip.Frames - 1);

            if (frame == lastFrame) return;
            lastFrame = frame;

            int columns = Mathf.Max(1, clip.Columns);
            int rows = Mathf.Max(1, clip.Rows);
            int column = frame % columns;
            int row = frame / columns;
            float cellW = 1f / columns;
            float cellH = 1f / rows;

            mat.mainTextureScale = new Vector2(cellW, cellH);
            mat.mainTextureOffset = new Vector2(column * cellW, 1f - (row + 1) * cellH);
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
                string matName = mat != null ? mat.name : "";
                string combined = (objectName + " " + matName).ToLowerInvariant();

                // Skip additive overlay Movie_D
                if (combined.Contains("movie_d")) continue;

                bool isStageMonitor = shaderName.IndexOf("StageMonitor", StringComparison.OrdinalIgnoreCase) >= 0
                    || combined.Contains("movie_a")
                    || combined.Contains("movie_b")
                    || combined.Contains("movie_c")
                    || combined.Contains("movie")
                    || combined.Contains("monitor")
                    || combined.Contains("screen");

                if (isStageMonitor)
                    result.Add(renderer);
            }
            return result;
        }

        static string ClassifyMonitorChannel(Renderer renderer)
        {
            string matName = renderer.sharedMaterial != null ? renderer.sharedMaterial.name : "";
            string combined = (renderer.gameObject.name + " " + matName).ToLowerInvariant();
            if (combined.Contains("movie_c") || combined.Contains("monitor_c") || combined.Contains("monitorc"))
                return "MonitorC";
            if (combined.Contains("movie_b") || combined.Contains("monitor_b") || combined.Contains("monitorb"))
                return "MonitorB";
            if (combined.Contains("movie_d") || combined.Contains("monitor_d") || combined.Contains("monitord"))
                return "MonitorD";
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

        bool AttachCyalume()
        {
            ClearCyalume();

            var source = CyalumeSource();
            if (source == null)
            {
                Debug.LogWarning("[fx] cyalume: no audience texture in the cache");
                return false;
            }

            try
            {
                _cyalumeTexture = MaskedCyalume(source);
                _cyalumeTextureOwned = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] cyalume mask: {e.Message}");
                _cyalumeTexture = source;
                _cyalumeTextureOwned = false;
            }

            try
            {
                _cyalumeMaterial = NewCyalumeMaterial(_cyalumeTexture);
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

            BuildCyalumeMesh();

            _cyalumeRoot = new GameObject(OwnPrefix + " cyalume");
            _cyalumeRoot.transform.SetParent(
                _stageRoot != null ? _stageRoot.transform : null, false);
            _cyalumeRoot.transform.localPosition = Vector3.zero;

            var filter = _cyalumeRoot.AddComponent<MeshFilter>();
            filter.sharedMesh = _cyalumeMesh;

            var renderer = _cyalumeRoot.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _cyalumeMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

            return true;
        }

        Texture2D CyalumeSource()
        {
            string name = CyalumeBundle;
            if (!_index.TryGet(name, out var info) || !info.Present)
            {
                name = null;
                foreach (string candidate in _index.Names)
                {
                    if (!candidate.StartsWith("3d_cyalume_m", StringComparison.Ordinal)) continue;
                    if (candidate.IndexOf("_hq", StringComparison.Ordinal) >= 0) continue;
                    if (!_index.TryGet(candidate, out info) || !info.Present) continue;
                    name = candidate;
                    break;
                }
                if (name == null) return null;
            }

            try
            {
                var textures = _host.Textures(name);
                return textures.FirstOrDefault(t => t != null &&
                           t.name.EndsWith("_001", StringComparison.Ordinal)) ??
                       textures.FirstOrDefault(t => t != null);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] cyalume {name}: {e.Message}");
                return null;
            }
        }

        static Texture2D MaskedCyalume(Texture2D source)
        {
            var pixels = source.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 pixel = pixels[i];
                int brightness = Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b));
                pixel.a = (byte)Mathf.Clamp(brightness, 0, 255);
                pixels[i] = pixel;
            }

            var texture = new Texture2D(source.width, source.height,
                TextureFormat.RGBA32, false)
            {
                name = source.name + "_mask",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }

        void BuildCyalumeMesh()
        {
            const int rows = 3;
            const int perRow = 40;
            const int atlasColumns = 8;
            const int atlasRows = 16;
            const float penWidth = 0.14f;
            const float penHeight = 0.6f;

            int count = rows * perRow;
            _pens = new Pen[count];
            _cyalumeVertices = new Vector3[count * 4];
            _cyalumeColors = new Color32[count * 4];
            var uvs = new Vector2[count * 4];
            var triangles = new int[count * 6];

            var random = new System.Random(12345);
            int at = 0;
            for (int row = 0; row < rows; row++)
            {
                for (int i = 0; i < perRow; i++)
                {
                    var pen = new Pen
                    {
                        X = -8.8f + i * 0.45f + row * 0.22f,
                        Y = 0.20f + row * 0.16f,
                        Z = 7.8f + row * 1.2f,
                        Phase = i * 0.55f + row * 1.7f,
                        Color = PenColors[random.Next(PenColors.Length)],
                    };
                    _pens[at] = pen;

                    int cell = random.Next(atlasColumns * atlasRows);
                    int cellColumn = cell % atlasColumns;
                    int cellRow = cell / atlasColumns;
                    float u0 = cellColumn / (float)atlasColumns;
                    float u1 = (cellColumn + 1) / (float)atlasColumns;
                    float v0 = 1f - (cellRow + 1) / (float)atlasRows;
                    float v1 = 1f - cellRow / (float)atlasRows;

                    int v = at * 4;
                    _cyalumeVertices[v + 0] = new Vector3(pen.X - penWidth * 0.5f, pen.Y, pen.Z);
                    _cyalumeVertices[v + 1] = new Vector3(pen.X - penWidth * 0.5f, pen.Y + penHeight, pen.Z);
                    _cyalumeVertices[v + 2] = new Vector3(pen.X + penWidth * 0.5f, pen.Y + penHeight, pen.Z);
                    _cyalumeVertices[v + 3] = new Vector3(pen.X + penWidth * 0.5f, pen.Y, pen.Z);

                    uvs[v + 0] = new Vector2(u0, v0);
                    uvs[v + 1] = new Vector2(u0, v1);
                    uvs[v + 2] = new Vector2(u1, v1);
                    uvs[v + 3] = new Vector2(u1, v0);

                    _cyalumeColors[v + 0] = pen.Color;
                    _cyalumeColors[v + 1] = pen.Color;
                    _cyalumeColors[v + 2] = pen.Color;
                    _cyalumeColors[v + 3] = pen.Color;

                    triangles[at * 6 + 0] = v + 0;
                    triangles[at * 6 + 1] = v + 1;
                    triangles[at * 6 + 2] = v + 2;
                    triangles[at * 6 + 3] = v + 0;
                    triangles[at * 6 + 4] = v + 2;
                    triangles[at * 6 + 5] = v + 3;
                    at++;
                }
            }

            _cyalumeMesh = new Mesh { name = "live cyalume" };
            _cyalumeMesh.MarkDynamic();
            _cyalumeMesh.vertices = _cyalumeVertices;
            _cyalumeMesh.uv = uvs;
            _cyalumeMesh.colors32 = _cyalumeColors;
            _cyalumeMesh.triangles = triangles;
            _cyalumeMesh.bounds = new Bounds(
                new Vector3(0f, 1f, 9f), new Vector3(26f, 4f, 8f));
        }

        void AnimateCyalume(float time)
        {
            if (_cyalumeMesh == null || _pens == null) return;

            var vertices = _cyalumeVertices;
            var colors = _cyalumeColors;
            for (int i = 0; i < _pens.Length; i++)
            {
                Pen pen = _pens[i];
                float sway = Mathf.Sin(time * 2.1f + pen.Phase) * 0.09f;
                float bob = Mathf.Sin(time * 3.7f + pen.Phase * 1.3f) * 0.035f;
                float pulse = 0.72f + 0.28f * Mathf.Sin(time * 4.6f + pen.Phase);

                float half = 0.07f;
                float bottom = pen.Y + bob * 0.3f;
                float top = pen.Y + 0.6f + bob;
                int v = i * 4;
                vertices[v + 0] = new Vector3(pen.X - half + sway * 0.25f, bottom, pen.Z);
                vertices[v + 1] = new Vector3(pen.X - half + sway, top, pen.Z);
                vertices[v + 2] = new Vector3(pen.X + half + sway, top, pen.Z);
                vertices[v + 3] = new Vector3(pen.X + half + sway * 0.25f, bottom, pen.Z);

                if (_cyalumeVertexColors)
                {
                    Color32 color = Scale(pen.Color, pulse);
                    colors[v + 0] = color;
                    colors[v + 1] = color;
                    colors[v + 2] = color;
                    colors[v + 3] = color;
                }
            }

            _cyalumeMesh.vertices = vertices;
            if (_cyalumeVertexColors) _cyalumeMesh.colors32 = colors;
        }

        void ClearCyalume()
        {
            if (_cyalumeRoot != null) UnityEngine.Object.Destroy(_cyalumeRoot);
            _cyalumeRoot = null;

            if (_cyalumeMesh != null) UnityEngine.Object.Destroy(_cyalumeMesh);
            _cyalumeMesh = null;

            if (_cyalumeMaterial != null) UnityEngine.Object.Destroy(_cyalumeMaterial);
            _cyalumeMaterial = null;

            if (_cyalumeTexture != null && _cyalumeTextureOwned)
                UnityEngine.Object.Destroy(_cyalumeTexture);
            _cyalumeTexture = null;
            _cyalumeTextureOwned = false;

            _pens = null;
            _cyalumeVertices = null;
            _cyalumeColors = null;
        }

        static Color32 Scale(Color32 color, float scale)
        {
            return new Color32(
                (byte)Mathf.Clamp(color.r * scale, 0f, 255f),
                (byte)Mathf.Clamp(color.g * scale, 0f, 255f),
                (byte)Mathf.Clamp(color.b * scale, 0f, 255f),
                color.a);
        }

        static Material NewScreenMaterial(Texture texture)
        {
            var stageMon = Resources.Load<Shader>("CGSSStageMonitor") ?? Shader.Find("CGSS/StageMonitor");
            if (stageMon != null) return new Material(stageMon) { mainTexture = texture };
            var shader = Shader.Find("Unlit/Texture");
            if (shader != null) return new Material(shader) { mainTexture = texture };
            return CharacterBuilder.NewMaterial(texture);
        }

        Material NewCyalumeMaterial(Texture texture)
        {
            var sprites = Shader.Find("Sprites/Default");
            if (sprites != null)
            {
                _cyalumeVertexColors = true;
                return new Material(sprites) { mainTexture = texture };
            }

            _cyalumeVertexColors = false;
            var transparent = Shader.Find("Unlit/Transparent");
            if (transparent != null) return new Material(transparent) { mainTexture = texture };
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
            public float StartOffsetSec;
        }

        [Serializable]
        sealed class UvMovieInfo
        {
            public UvFrameInfo FrameInfo;
            public int FremePerImage;
            public int FremePerWidth;
            public int ImageCount;
            public string Name;
        }

        sealed class SongRow
        {
            public int Id;
            public int MusicId;
            public readonly List<string> Uv = new List<string>();
        }

        struct Pen
        {
            public float X;
            public float Y;
            public float Z;
            public float Phase;
            public Color32 Color;
        }

        static readonly Color32[] PenColors =
        {
            new Color32(255, 255, 255, 255),
            new Color32(160, 240, 255, 255),
            new Color32(255, 170, 230, 255),
            new Color32(255, 240, 170, 255),
            new Color32(180, 255, 190, 255),
            new Color32(255, 200, 150, 255),
            new Color32(170, 190, 255, 255),
        };
    }
}
