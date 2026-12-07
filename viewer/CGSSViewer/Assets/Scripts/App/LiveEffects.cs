using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.Assets;
using UnityEngine;
using UnityEngine.Rendering;

namespace CGSSViewer.App
{
    /// <summary>
    /// The live stage's screens and its audience: the song's UV movie, the
    /// jacket art, and three rows of penlights in front of the stage.
    ///
    /// Every image comes through <see cref="BundleHost.Textures"/>, because the
    /// game's ETC1 textures are blank when Unity loads them in a player build.
    /// The host owns those textures; this class only creates and destroys its
    /// own materials, meshes and quads, and never calls
    /// <see cref="BundleHost.UnloadAll"/> -- the stage is using the same cache.
    ///
    /// A UV bundle is one 512x512 atlas plus a JSON frame table:
    ///
    ///     3d_uvm_uv_movie_&lt;id&gt;_001.unity3d
    ///     uv_movie_&lt;id&gt;_tex_00        512x512, 8x8 frames
    ///     {"FrameInfo":{"Count":60,"Fps":30,"IsLoop":true,
    ///                   "Size":{"x":0.125,"y":0.125},...},
    ///      "FremePerImage":64,"FremePerWidth":8,"ImageCount":1,...}
    ///
    /// The misspelled FremePerImage/FremePerWidth keys are the game's own and
    /// are parsed as they are.
    /// </summary>
    public sealed class LiveEffects : IDisposable
    {
        const string SongTableBundle = "3d_live.unity3d";
        const string CyalumeBundle = "3d_cyalume_m000.unity3d";
        const string UvBundlePrefix = "3d_uvm_";
        const string OwnPrefix = "live fx";

        readonly BundleIndex _index;
        readonly BundleHost _host;

        readonly Dictionary<int, Texture2D> _jackets = new Dictionary<int, Texture2D>();

        GameObject _stageRoot;
        bool _attached;
        bool _disposed;
        string _status = "live effects: ready";

        // The movie screen. _uvRenderer is set when an existing stage screen
        // was bound; _uvScreen is set when a quad had to be created instead.
        Material _uvMaterial;
        GameObject _uvScreen;
        Renderer _uvRenderer;
        Material _uvRendererOriginal;
        bool _uvRendererWasEnabled;
        bool _hasUv;
        int _uvFrames;
        int _uvColumns;
        int _uvRows;
        float _uvFps;
        bool _uvLoop;
        int _uvFrame = -1;

        // The jacket board.
        Material _jacketMaterial;
        Texture2D _jacketTexture;
        GameObject _jacketBoard;
        Renderer _jacketRenderer;
        Material _jacketRendererOriginal;
        bool _jacketRendererWasEnabled;

        // The audience. One mesh and one material hold every penlight; the
        // texture is a private alpha-masked copy so the atlas's black gaps do
        // not draw as black rectangles.
        Material _cyalumeMaterial;
        Texture2D _cyalumeTexture;
        bool _cyalumeTextureOwned;
        GameObject _cyalumeRoot;
        Mesh _cyalumeMesh;
        Vector3[] _cyalumeVertices;
        Color32[] _cyalumeColors;
        Pen[] _pens;
        bool _cyalumeVertexColors;

        // The 3d_live song table, read lazily the first time a song is asked
        // for. LiveStage reads the same CSV; this copy only needs the UV
        // columns, so the two do not depend on each other.
        bool _songTableTried;
        List<SongRow> _songs;

        public LiveEffects(BundleIndex index, BundleHost host)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
            _host = host ?? throw new ArgumentNullException(nameof(host));
        }

        /// <summary>True while a UV movie is open and has a screen to draw on.</summary>
        public bool HasUv => _hasUv && _uvMaterial != null;

        /// <summary>What the last operation did, for the log or the status bar.</summary>
        public string Status => _status;

        /// <summary>
        /// The jacket texture for a music id, or null when the song has none.
        /// The 264x264 _m texture is preferred over the 128x128 _s. Textures
        /// belong to the host and stay cached there; this is just a lookup.
        /// </summary>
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
                    textures.FirstOrDefault(t => t != null &&
                        t.name.EndsWith("_m", StringComparison.Ordinal)) ??
                    textures.FirstOrDefault(t => t != null &&
                        t.name.EndsWith("_s", StringComparison.Ordinal)) ??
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
        /// Opens one UV movie bundle and puts it on the stage's screen. The
        /// name may be a bundle name ("3d_uvm_uv_movie_1000_001.unity3d"), the
        /// short form ("uv_movie_1000_001") or either without the extension.
        ///
        /// The screen is the first stage renderer whose name looks like a
        /// display (CGSS calls them movie_A/movie_B/movie_C); if the stage has
        /// none, an 8m x 4.5m quad is created behind the stage at local
        /// (0, 2.5, 6), facing -Z toward the dancers and the camera.
        /// </summary>
        public bool OpenUv(string bundleName)
        {
            if (_disposed) return false;

            string name = UvBundleName(bundleName);
            if (name == null)
            {
                _status = "uv: no bundle name";
                return false;
            }

            if (!_index.TryGet(name, out var info) || !info.Present)
            {
                _status = "uv " + name + ": not in the cache";
                return false;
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
                    _status = "uv " + name + ": no frame data";
                    return false;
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
                _status = "uv " + name + ": " + e.Message;
                Debug.LogWarning($"[fx] {_status}");
                return false;
            }

            if (movie == null || movie.FrameInfo == null || movie.FrameInfo.Count <= 0)
            {
                _status = "uv " + name + ": frame data is empty";
                return false;
            }
            if (texture == null)
            {
                _status = "uv " + name + ": no texture decoded";
                return false;
            }

            int columns = movie.FremePerWidth;
            int rows = movie.FremePerImage > 0 && columns > 0
                ? movie.FremePerImage / columns
                : 0;
            if (columns <= 0 || rows <= 0)
            {
                // Older tables omit the two Freme* fields; the frame size in
                // FrameInfo.Size is the same information.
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

            Material material;
            try
            {
                material = NewScreenMaterial(texture);
            }
            catch (Exception e)
            {
                _status = "uv " + name + ": no usable shader: " + e.Message;
                Debug.LogWarning($"[fx] {_status}");
                return false;
            }
            if (material == null || material.shader == null)
            {
                if (material != null) UnityEngine.Object.Destroy(material);
                _status = "uv " + name + ": no usable shader";
                return false;
            }

            ClearUv();

            _uvMaterial = material;
            _uvFrames = frames;
            _uvColumns = columns;
            _uvRows = rows;
            _uvFps = fps;
            _uvLoop = movie.FrameInfo.IsLoop;
            _uvFrame = 0;

            // Show frame zero immediately, so a paused stage is not showing
            // the whole atlas for one frame before Tick runs.
            float cellW = 1f / columns;
            float cellH = 1f / rows;
            _uvMaterial.mainTextureScale = new Vector2(cellW, cellH);
            _uvMaterial.mainTextureOffset = new Vector2(0f, 1f - cellH);

            var screen = FindScreenRenderer(_stageRoot, null, _jacketRenderer);
            if (screen != null)
            {
                _uvRenderer = screen;
                _uvRendererOriginal = screen.sharedMaterial;
                _uvRendererWasEnabled = screen.enabled;
                screen.sharedMaterial = _uvMaterial;
                screen.enabled = true;
            }
            else
            {
                _uvScreen = NewQuad(OwnPrefix + " uv screen", _uvMaterial,
                    _stageRoot != null ? _stageRoot.transform : null,
                    new Vector3(0f, 2.5f, 6f), new Vector2(8f, 4.5f));
            }

            _hasUv = true;
            _status = $"uv {name}: {frames} frames @ {fps:0.##} fps, " +
                      $"{columns}x{rows} grid, {texture.width}x{texture.height}" +
                      (screen != null ? " -> " + screen.name : " -> quad");
            Debug.Log($"[fx] {_status}");
            return true;
        }

        /// <summary>
        /// Finds the song's movie in 3d_live's uv_movie00..uv_movie15 columns.
        /// The id may be the song row's id or its music id; when the table has
        /// no usable row the numeric fallback uv_movie_&lt;id&gt;_001 is tried.
        /// </summary>
        public bool FindUvForSong(int songId)
        {
            if (_disposed) return false;
            if (songId <= 0)
            {
                _status = "uv: no song id";
                return false;
            }

            if (EnsureSongTable())
            {
                var row = _songs.FirstOrDefault(s => s.Id == songId) ??
                          _songs.FirstOrDefault(s => s.MusicId == songId);
                if (row != null)
                {
                    foreach (string value in row.Uv)
                    {
                        string name = UvBundleName(value);
                        if (name == null) continue;
                        if (!_index.TryGet(name, out var info) || !info.Present) continue;
                        if (OpenUv(name)) return true;
                    }
                }
            }

            // A few songs point at movie bundles that were never published;
            // a numeric id sometimes still has its own movie.
            string numeric = "3d_uvm_uv_movie_" + songId + "_001.unity3d";
            if (_index.TryGet(numeric, out var direct) && direct.Present && OpenUv(numeric))
                return true;
            string named = "3d_uvm_uv_movie_music" + songId + "_001.unity3d";
            if (_index.TryGet(named, out var music) && music.Present && OpenUv(named))
                return true;

            _status = "uv: no movie for song " + songId;
            return false;
        }

        /// <summary>
        /// Puts the song's effects on a stage: the UV screen, the jacket art
        /// and the audience. Calling this again replaces the previous song's
        /// effects. A movie chosen earlier with <see cref="OpenUv"/> is kept,
        /// so --uv can override the song's own choice.
        /// </summary>
        public void Attach(GameObject stageRoot, int songId, int musicId)
        {
            if (_disposed) return;

            if (_attached) Detach();
            _stageRoot = stageRoot;
            _attached = true;

            var parts = new List<string>();

            if (HasUv)
            {
                // A movie opened before the stage was known was drawn on a
                // scene-root quad; move it onto the stage's own screen now.
                if (_uvScreen != null && _stageRoot != null)
                {
                    _uvScreen.transform.SetParent(_stageRoot.transform, false);
                    BindUvToStage();
                }
                parts.Add("uv " + _uvFrames + "f");
            }
            else
            {
                bool opened = false;
                if (songId > 0) opened = FindUvForSong(songId);
                if (!opened && musicId > 0 && musicId != songId)
                    opened = FindUvForSong(musicId);
                parts.Add(opened ? "uv " + _uvFrames + "f" : "uv none");
            }

            _jacketTexture = musicId > 0 ? Jacket(musicId) : null;
            bool jacket = _jacketTexture != null && AttachJacketBoard();
            parts.Add(jacket ? "jacket " + musicId : "no jacket");

            bool cyalume = AttachCyalume();
            parts.Add(cyalume ? "cyalume " + (_pens != null ? _pens.Length : 0) : "no cyalume");

            _status = string.Join(" | ", parts);
            Debug.Log($"[fx] attach song={songId} music={musicId}: {_status}");
        }

        /// <summary>
        /// Advances the movie and the audience. The movie follows the song's
        /// absolute playhead, so scrubbing works even while paused; the
        /// penlights only move while the song is playing.
        /// </summary>
        public void Tick(float time, bool playing)
        {
            if (_disposed) return;
            if (float.IsNaN(time) || float.IsInfinity(time)) return;

            TickUv(time);
            if (playing) AnimateCyalume(time);
        }

        /// <summary>Removes the effects from the stage and frees their objects.</summary>
        public void Detach()
        {
            ClearUv();
            ClearJacketBoard();
            ClearCyalume();
            _jacketTexture = null;
            _stageRoot = null;
            _attached = false;
            _status = "live effects: detached";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
            _jackets.Clear();
            _songs = null;
        }

        // ---------------------------------------------------------------- UV

        void TickUv(float time)
        {
            if (_uvMaterial == null || _uvFrames <= 0) return;

            int frame = Mathf.FloorToInt(Mathf.Max(0f, time) * _uvFps);
            if (_uvLoop)
                frame = ((frame % _uvFrames) + _uvFrames) % _uvFrames;
            else
                frame = Mathf.Clamp(frame, 0, _uvFrames - 1);
            if (frame == _uvFrame) return;
            _uvFrame = frame;

            int columns = Mathf.Max(1, _uvColumns);
            int rows = Mathf.Max(1, _uvRows);
            int column = frame % columns;
            int row = frame / columns;
            float cellW = 1f / columns;
            float cellH = 1f / rows;

            _uvMaterial.mainTextureScale = new Vector2(cellW, cellH);
            _uvMaterial.mainTextureOffset =
                new Vector2(column * cellW, 1f - (row + 1) * cellH);
        }

        void BindUvToStage()
        {
            if (_uvMaterial == null || _uvScreen == null || _stageRoot == null) return;

            var screen = FindScreenRenderer(_stageRoot, null, _jacketRenderer);
            if (screen == null) return;

            _uvRenderer = screen;
            _uvRendererOriginal = screen.sharedMaterial;
            _uvRendererWasEnabled = screen.enabled;
            screen.sharedMaterial = _uvMaterial;
            screen.enabled = true;

            UnityEngine.Object.Destroy(_uvScreen);
            _uvScreen = null;
        }

        void ClearUv()
        {
            if (_uvRenderer != null)
            {
                if (_uvRendererOriginal != null)
                    _uvRenderer.sharedMaterial = _uvRendererOriginal;
                _uvRenderer.enabled = _uvRendererWasEnabled;
            }
            _uvRenderer = null;
            _uvRendererOriginal = null;

            if (_uvScreen != null) UnityEngine.Object.Destroy(_uvScreen);
            _uvScreen = null;

            if (_uvMaterial != null) UnityEngine.Object.Destroy(_uvMaterial);
            _uvMaterial = null;

            _hasUv = false;
            _uvFrame = -1;
            _uvFrames = 0;
        }

        /// <summary>"uv_movie_1000_001" -> "3d_uvm_uv_movie_1000_001.unity3d".</summary>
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

        bool AttachJacketBoard()
        {
            ClearJacketBoard();
            if (_jacketTexture == null) return false;

            Material material;
            try
            {
                material = NewScreenMaterial(_jacketTexture);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[fx] jacket material: {e.Message}");
                return false;
            }
            if (material == null || material.shader == null)
            {
                if (material != null) UnityEngine.Object.Destroy(material);
                return false;
            }
            _jacketMaterial = material;

            var screen = FindScreenRenderer(_stageRoot, _uvRenderer, null);
            if (screen != null)
            {
                _jacketRenderer = screen;
                _jacketRendererOriginal = screen.sharedMaterial;
                _jacketRendererWasEnabled = screen.enabled;
                screen.sharedMaterial = _jacketMaterial;
                screen.enabled = true;
            }
            else
            {
                _jacketBoard = NewQuad(OwnPrefix + " jacket", _jacketMaterial,
                    _stageRoot != null ? _stageRoot.transform : null,
                    new Vector3(7.5f, 2.2f, 5f), new Vector2(2.4f, 2.4f));
            }
            return true;
        }

        void ClearJacketBoard()
        {
            if (_jacketRenderer != null)
            {
                if (_jacketRendererOriginal != null)
                    _jacketRenderer.sharedMaterial = _jacketRendererOriginal;
                _jacketRenderer.enabled = _jacketRendererWasEnabled;
            }
            _jacketRenderer = null;
            _jacketRendererOriginal = null;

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
                // GetPixels32 needs a readable texture; the decoded ones are,
                // but if that ever changes a flat black background is better
                // than losing the whole audience.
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

        /// <summary>
        /// The audience's penlight texture. 3d_cyalume_m000 has one 512x512
        /// atlas of penlights, 8 cells across and 16 down; the other bundles
        /// carry several, so the _001 one is preferred.
        /// </summary>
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

        /// <summary>
        /// A copy of the atlas whose alpha follows brightness. The penlights
        /// are bright strokes on black; without this the black gaps between
        /// them would draw as black quads.
        /// </summary>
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
                    // The audience stands in front of the stage (+Z), three staggered rows deep.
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
            // A fixed bound covers the sway; recalculating it every frame
            // would be wasted work for 120 quads.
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

        // ------------------------------------------------------------ shared

        /// <summary>
        /// The first renderer under the stage whose name reads as a display.
        /// CGSS names its screens movie_A/movie_B/movie_C; screen, monitor and
        /// uv are accepted too so a re-authored stage still binds.
        /// </summary>
        static Renderer FindScreenRenderer(GameObject root, Renderer excludeA, Renderer excludeB)
        {
            if (root == null) return null;

            Renderer best = null;
            int bestScore = 0;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || !renderer.enabled || renderer == excludeA || renderer == excludeB)
                    continue;

                string objectName = renderer.gameObject.name;
                if (objectName.StartsWith(OwnPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                string matName = renderer.sharedMaterial != null ? renderer.sharedMaterial.name.ToLowerInvariant() : "";
                string name = (objectName + " " + matName).ToLowerInvariant();
                int score = 0;
                if (name.Contains("movie_a")) score = 6;
                else if (name.Contains("movie")) score = 5;
                else if (name.Contains("screen")) score = 3;
                else if (name.Contains("monitor")) score = 3;
                else if (name.Contains("uv")) score = 2;
                if (score > bestScore)
                {
                    best = renderer;
                    bestScore = score;
                }
            }
            return best;
        }

        static Material NewScreenMaterial(Texture texture)
        {
            var shader = Shader.Find("Unlit/Texture");
            if (shader != null) return new Material(shader) { mainTexture = texture };
            return CharacterBuilder.NewMaterial(texture);
        }

        Material NewCyalumeMaterial(Texture texture)
        {
            // Sprites/Default is the one built-in unlit shader that multiplies
            // the vertex colours used for the per-penlight tints.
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
            // Built by hand rather than with CreatePrimitive: a primitive comes
            // with a MeshCollider, and the viewer does not ship the Physics
            // module just to delete it again.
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

        /// <summary>A 1x1 quad centred on the origin, facing -Z, shared by every screen.</summary>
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

                foreach (int column in uvColumns)
                    if (column < cells.Count && cells[column].Trim().Length > 0)
                        row.Uv.Add(cells[column].Trim());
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

        // ------------------------------------------------------------ data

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
