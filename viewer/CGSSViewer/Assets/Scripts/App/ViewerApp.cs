using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// The viewer itself: pick an idol from the game's own asset cache, see her
    /// assembled and lit, turn her around, change costume, take a picture.
    ///
    /// It is a plain player application -- no EditorWindow -- and it reads the
    /// downloaded cache directly; <see cref="BundleHost"/> retargets the Android
    /// bundles in memory, so nothing has to be converted first.
    ///
    ///     CGSSViewer.exe [--chara 0020] [--costume 9001] [--shot out.png]
    ///
    /// Drag with the right mouse button to orbit, wheel to zoom.
    /// </summary>
    public sealed class ViewerApp : MonoBehaviour
    {
        BundleIndex _index;
        BundleHost _host;
        CharacterBuilder _builder;

        readonly Dictionary<string, string> _bodies = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, List<string>> _headsById = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        readonly List<string> _idols = new List<string>();

        int _idolAt = -1;
        int _costumeAt;
        string _status = "starting";
        string _wantChara;
        string _wantCostume;
        string _wantFace;
        string _wantAcc;
        string _shot;
        string _facesDir;
        string _accsDir;
        string _face = "normal";
        string _wantSong;
        string _wantComic;
        string _livesDir;
        bool _wantSongs;

        LiveStage _live;
        MasterLabels _labels;
        AudioPlayer _audio;
        StoryAudio _storyAudio;
        StoryVisuals _storyVisuals;
        CardGallery _cards;
        SpriteViewer _sprites;
        RoomViewer _room;
        AssetBrowser _browser;
        LiveEffects _liveEffects;
        Light _keyLight;
        float _lightIntensity = 1.2f;
        float _lightElevation = 40f;
        float _lightAzimuth = 25f;
        int _bgPreset;
        bool _showSceneControls;
        string _exportGltfDir;
        string _exportFbxDir;
        string _benchOut;
        float _startupSec;
        Coroutine _audioPlayback;
        bool _jukebox;
        bool _wantCards;
        bool _wantSprites;
        bool _wantRoom;
        string _wantSprite;
        string _wantUv;
        int _wantRoomAt;
        int _wantCardAt;
        string _storyName;
        int _songAt = -1;
        Vector2 _songScroll;
        bool _showSongs;
        bool _liveCam;

        readonly List<string> _comics = new List<string>();
        int _comicAt = -1;
        Texture2D _comicTex;
        bool _comicMode;
        string _comicsDir;

        readonly List<string> _stories = new List<string>();
        StoryScript _story;
        int _storyAt;
        bool _storyMode;
        string _wantStory;
        bool _wantStories;

        readonly List<string> _accessories = new List<string>();
        int _accAt = -1;
        int _attachAt;
        string _attachBone;

        Camera _cam;
        Vector3 _pivot;
        float _yaw = 160f;
        float _pitch = 8f;
        float _distance = 3f;
        float _fit = 3f;
        bool _dragging;
        Vector3 _dragFrom;

        Vector2 _scroll;
        bool _showList = true;

        void Start()
        {
            _cam = Camera.main;
            if (_cam == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                _cam = go.AddComponent<Camera>();
            }
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.07f, 0.08f, 0.10f);
            _cam.fieldOfView = 26f;
            _cam.nearClipPlane = 0.02f;
            _cam.farClipPlane = 200f;
            if (_cam.GetComponent<AudioListener>() == null)
                _cam.gameObject.AddComponent<AudioListener>();
            _audio = new AudioPlayer(gameObject);

            ParseArgs();

            try
            {
                _index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                _host = new BundleHost(_index);
            }
            catch (Exception e)
            {
                _status = "assets: " + e.Message;
                Debug.LogException(e);
                return;
            }

            BuildCatalog();
            Debug.Log($"[viewer] {_idols.Count} idols, {_headsById.Values.Sum(l => l.Count)} costumes, " +
                      $"{_bodies.Count} bodies from {ViewerPaths.Index}");

            _live = new LiveStage(_index, _host);
            if (_live.LoadCatalog())
                Debug.Log($"[live] {_live.Songs.Count} songs from 3d_live");
            else
                Debug.Log($"[live] song table: {_live.Error}");

            string master = Path.Combine(ViewerPaths.Data, "master");
            var labelClock = System.Diagnostics.Stopwatch.StartNew();
            _labels = MasterLabels.Load(
                Path.Combine(master, "labels.bin"),
                Path.Combine(master, "labels.json"),
                _idols, _live.Songs.Select(s => s.MusicId));
            Debug.Log($"[labels] ready in {labelClock.ElapsedMilliseconds} ms");

            // Overlays (Cards, Sprites, Room, AssetBrowser, StoryVisuals) are
            // created lazily on first open so startup stays fast.
            _storyAudio = Safe(() => new StoryAudio(gameObject, _host), "story-audio");
            _liveEffects = Safe(() => new LiveEffects(_index, _host), "live-effects");
            EnsureKeyLight();

            if (_wantStories)
            {
                string wanted = StoryName(_wantStory);
                if (wanted != null && LoadStory(wanted))
                {
                    foreach (var line in _story.Lines) Debug.Log("[story] " + line.Label);
                    Debug.Log($"[story] {_stories.Count} scripts, {_story.Rows.Count} rows, " +
                              $"{_story.Lines.Count} lines from {wanted}");
                }
                else Debug.Log($"[story] no script like {_wantStory ?? "(none)"}");
                Application.Quit();
                return;
            }

            if (_wantSongs)
            {
                foreach (var song in _live.Songs.Take(40))
                    Debug.Log($"[song] {song.Id},{song.Cutt},{song.Motion},{song.Camera},{song.Background}," +
                              $"{song.MusicId},{_labels.SongName(song.MusicId) ?? ""}");
                Debug.Log($"[song] {_live.Songs.Count} total");
                Application.Quit();
                return;
            }

            if (_idols.Count == 0)
            {
                _status = "no characters in the cache -- check " + ViewerPaths.Cache;
                return;
            }

            int at = _idols.IndexOf(_wantChara ?? "");
            LoadIdol(at >= 0 ? at : 0, 0, _wantCostume);

            if (!string.IsNullOrEmpty(_wantFace)) ApplyFace(_wantFace);
            if (!string.IsNullOrEmpty(_wantAcc))
            {
                int accessoryAt = _accessories.IndexOf(_wantAcc);
                if (accessoryAt >= 0) ApplyAccessory(accessoryAt);
                else Debug.Log($"[acc] no accessory {_wantAcc}");
            }
            if (!string.IsNullOrEmpty(_shot)) StartCoroutine(Capture());
            if (!string.IsNullOrEmpty(_facesDir)) StartCoroutine(CaptureFaces());
            if (!string.IsNullOrEmpty(_accsDir)) StartCoroutine(CaptureAccessories());
            if (!string.IsNullOrEmpty(_wantSong) && int.TryParse(_wantSong, out int songId)) StartSong(songId);
            if (!string.IsNullOrEmpty(_livesDir)) StartCoroutine(CaptureLive());

            if (!string.IsNullOrEmpty(_wantComic))
            {
                int comicAt = _comics.FindIndex(c => c.Contains(_wantComic));
                if (comicAt >= 0)
                {
                    _comicMode = true;
                    LoadComic(comicAt);
                }
                else Debug.Log($"[comic] no panel like {_wantComic}");
            }
            if (!string.IsNullOrEmpty(_comicsDir)) StartCoroutine(CaptureComics());

            if (!string.IsNullOrEmpty(_wantStory))
            {
                string wanted = StoryName(_wantStory);
                if (wanted != null && LoadStory(wanted)) EnterStory();
                else Debug.Log($"[story] no script like {_wantStory}");
            }

            if (_jukebox)
            {
                var first = _live.Songs.FirstOrDefault(s => _audio.HasAudio(s.MusicId));
                if (first != null) StartSong(first.Id);
                else Debug.Log("[audio] no decoded songs; run tools/export_song_audio.py");
                _showSongs = true;
            }

            if (!string.IsNullOrEmpty(_wantUv) && _liveEffects != null)
            {
                if (int.TryParse(_wantUv, out int uvSong)) _liveEffects.FindUvForSong(uvSong);
                else _liveEffects.OpenUv(_wantUv);
            }

            if (_wantCards && EnsureCards() != null)
            {
                _cards.Visible = true;
                _cards.Open(Mathf.Max(0, _wantCardAt));
            }
            if (_wantSprites && EnsureSprites() != null)
            {
                _sprites.Visible = true;
                _sprites.Open(_wantSprite ?? _wantChara);
            }
            if (_wantRoom && EnsureRoom() != null)
            {
                _room.Visible = true;
                _room.Open(Mathf.Max(0, _wantRoomAt));
            }
            if (!string.IsNullOrEmpty(_benchOut))
                StartCoroutine(RunBenchmark(_benchOut));
            if (!string.IsNullOrEmpty(_exportGltfDir) && _builder?.Root != null)
            {
                if (ModelExporter.ExportGltf(_builder.Root, _exportGltfDir, _builder.CharaId ?? "model", out string p, out string err))
                    Debug.Log($"[export] gltf -> {p}");
                else
                    Debug.LogError($"[export] gltf failed: {err}");
                Application.Quit();
                return;
            }
            if (!string.IsNullOrEmpty(_exportFbxDir) && _builder?.Root != null)
            {
                if (ModelExporter.ExportFbxAscii(_builder.Root, _exportFbxDir, _builder.CharaId ?? "model", out string p, out string err))
                    Debug.Log($"[export] fbx -> {p}");
                else
                    Debug.LogError($"[export] fbx failed: {err}");
                Application.Quit();
                return;
            }
        }

        string StoryName(string want)
        {
            if (string.IsNullOrEmpty(want)) return _stories.FirstOrDefault();
            if (want.EndsWith(".unity3d", StringComparison.Ordinal))
                return _stories.Contains(want) ? want : null;
            if (int.TryParse(want, out int id))
            {
                string exact = $"story_storydata_{id:D7}.unity3d";
                if (_stories.Contains(exact)) return exact;
            }
            return _stories.FirstOrDefault(s => s.IndexOf(want, StringComparison.Ordinal) >= 0);
        }

        /// <summary>Reads and decodes the TextAsset of one story bundle.</summary>
        bool LoadStory(string name)
        {
            try
            {
                var bundle = _host.Load(name);
                var text = bundle.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
                if (text == null)
                {
                    Debug.Log($"[story] {name}: no TextAsset");
                    return false;
                }

                var script = new StoryScript();
                if (!script.Parse(text.bytes))
                {
                    Debug.Log($"[story] {name}: {script.Error}");
                    return false;
                }

                _story = script;
                _storyName = name;
                _storyAt = 0;
                _status = $"{name}  ·  {script.Rows.Count} commands  ·  {script.Lines.Count} lines";
                Debug.Log("[story] " + _status);
                return true;
            }
            catch (Exception e)
            {
                Debug.Log($"[story] {name}: {e.Message}");
                return false;
            }
        }

        /// <summary>Opens the reader with its art, voice bank and opening BGM.</summary>
        void EnterStory()
        {
            if (_story == null) return;

            CloseOverlays();
            _storyMode = true;
            _comicMode = false;

            int storyId = StoryId(_storyName);
            _storyAudio?.LoadStory(storyId);
            EnsureStoryVisuals()?.SetStory(storyId, _story);

            var bgm = _story.Lines.FirstOrDefault(l => !string.IsNullOrEmpty(l.Bgm));
            if (bgm != null) _storyAudio?.PlayBgm(bgm.Bgm);

            ShowStoryLine(0);
        }

        void ShowStoryLine(int at)
        {
            if (_story == null || _story.Lines.Count == 0) return;
            _storyAt = Mathf.Clamp(at, 0, _story.Lines.Count - 1);
            _storyAudio?.PlayLine(_story.Lines[_storyAt]);
        }

        static int StoryId(string name)
        {
            const string prefix = "story_storydata_";
            if (name == null || !name.StartsWith(prefix, StringComparison.Ordinal)) return 0;
            int end = name.LastIndexOf('.');
            if (end < 0) end = name.Length;
            return int.TryParse(name.Substring(prefix.Length, end - prefix.Length), out int id) ? id : 0;
        }

        /// <summary>Starts a song by its id, on the character already built.</summary>
        void StartSong(int songId)
        {
            if (_live == null) return;
            if (_builder?.Body == null)
            {
                Debug.Log("[live] no body to dance");
                return;
            }

            var song = _live.Songs.FirstOrDefault(s => s.Id == songId);
            if (song == null)
            {
                Debug.Log($"[live] no song {songId}");
                return;
            }

            if (!_live.Play(song, _builder.Body))
            {
                Debug.Log($"[live] {_live.Error}");
                return;
            }

            _songAt = -1;
            for (int i = 0; i < _live.Songs.Count; i++)
                if (_live.Songs[i].Id == song.Id) { _songAt = i; break; }

            // The stage is the choreography's own rig plus its geometry, and its
            // camera animation is what makes this an MV rather than a dance in
            // an empty room.
            _live.LoadStage(song);
            if (_liveEffects != null && _live.StageRoot != null)
                _liveEffects.Attach(_live.StageRoot, song.Id, song.MusicId);

            if (_audioPlayback != null) StopCoroutine(_audioPlayback);
            _audioPlayback = StartCoroutine(_audio.Play(song.MusicId));

            // The game's camera clip targets a camera object outside this rig,
            // so the viewer's own orbit stays the default. C tries the rig
            // camera on songs where its bindings do resolve.
            _liveCam = false;
            string title = _labels?.SongName(song.MusicId);
            _status = title != null
                ? $"live {song.Id}  ·  {title}  ·  {_live.Length:F1}s"
                : $"live {song.Id}  ·  {song.Cutt}  ·  {_live.Length:F1}s";
            Debug.Log($"[live] {song.Id} {song.Motion} {_live.Length:F2}s " +
                      $"formation={_live.Formation().Count} stage={_live.HasStage}");
            Frame();
            PlaceCamera();
        }

        void CycleSong(int step)
        {
            if (_live == null || _live.Songs.Count == 0) return;
            int at = (_songAt < 0 ? (step > 0 ? -1 : 0) : _songAt) + step;
            at = (at % _live.Songs.Count + _live.Songs.Count) % _live.Songs.Count;
            StartSong(_live.Songs[at].Id);
        }

        void ParseArgs()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--shot": _shot = Next(args, ref i); break;
                    case "--chara": _wantChara = Next(args, ref i); break;
                    case "--costume": _wantCostume = Next(args, ref i); break;
                    case "--face": _wantFace = Next(args, ref i); break;
                    case "--faces": _facesDir = Next(args, ref i); break;
                    case "--acc": _wantAcc = Next(args, ref i); break;
                    case "--accs": _accsDir = Next(args, ref i); break;
                    case "--song": _wantSong = Next(args, ref i); break;
                    case "--lives": _livesDir = Next(args, ref i); break;
                    case "--songs": _wantSongs = true; break;
                    case "--jukebox": _jukebox = true; break;
                    case "--comic": _wantComic = Next(args, ref i); break;
                    case "--comics": _comicsDir = Next(args, ref i); break;
                    case "--story": _wantStory = Next(args, ref i); break;
                    case "--stories": _wantStories = true; break;
                    case "--cards": _wantCards = true; break;
                    case "--card": _wantCards = true; _wantCardAt = Int(Next(args, ref i)); break;
                    case "--sprites": _wantSprites = true; break;
                    case "--sprite": _wantSprites = true; _wantSprite = Next(args, ref i); break;
                    case "--room": _wantRoom = true; _wantRoomAt = Int(Next(args, ref i)); break;
                    case "--uv": _wantUv = Next(args, ref i); break;
                    case "--export-gltf": _exportGltfDir = Next(args, ref i); break;
                    case "--export-fbx": _exportFbxDir = Next(args, ref i); break;
                    case "--bench": _benchOut = Next(args, ref i); break;
                }
            }
        }

        static string Next(string[] args, ref int i)
        {
            if (i + 1 >= args.Length) return null;
            return args[++i];
        }

        static int Int(string value)
        {
            return int.TryParse(value, out int parsed) ? parsed : 0;
        }

        /// <summary>Keeps an optional mode from taking the whole viewer down.</summary>
        static T Safe<T>(Func<T> make, string label) where T : class
        {
            try
            {
                return make();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[{label}] unavailable: {e.Message}");
                return null;
            }
        }

        void BuildCatalog()
        {
            foreach (var name in _index.Names)
            {
                if (!_index.TryGet(name, out var info) || !info.Present) continue;

                if (name.StartsWith("3d_chara_head_", StringComparison.Ordinal) &&
                    name.EndsWith(".unity3d", StringComparison.Ordinal))
                {
                    // Costume heads are `..._<chara>_<costume>.unity3d`. The
                    // bare `..._<chara>.unity3d` files are head-only card art,
                    // and _flare/_hq/_sub are variants of a costume already
                    // listed; none of them can be assembled into a full body.
                    string stem = name.Substring(0, name.Length - ".unity3d".Length);
                    var parts = stem.Split('_');
                    if (parts.Length != 5 ||
                        parts[3].Length != 4 || !parts[3].All(char.IsDigit) ||
                        parts[4].Length != 4 || !parts[4].All(char.IsDigit)) continue;

                    string id = parts[3];
                    if (!_headsById.TryGetValue(id, out var list))
                        _headsById[id] = list = new List<string>();
                    list.Add(name);
                }
                else if (name.StartsWith("3d_md_body", StringComparison.Ordinal) &&
                         name.EndsWith(".unity3d", StringComparison.Ordinal))
                {
                    if (name.Contains("_flare") || name.Contains("_hq")) continue;
                    string id = BodyIdOf(name);
                    if (id == null) continue;
                    if (!_bodies.TryGetValue(id, out var best) || string.CompareOrdinal(name, best) < 0)
                        _bodies[id] = name;
                }
                else if (name.StartsWith("3d_md_acc", StringComparison.Ordinal) &&
                         name.EndsWith(".unity3d", StringComparison.Ordinal))
                {
                    // _hq is the same accessory at higher tessellation, _flare
                    // is its glowing twin, _sub01 extra parts of another one.
                    if (name.Contains("_hq") || name.Contains("_flare") || name.Contains("_sub")) continue;
                    string id = name.Substring(9, name.Length - 9 - ".unity3d".Length);
                    if (id.Length == 0 || !id.All(char.IsDigit)) continue;
                    _accessories.Add(id);
                }
                else if (name.StartsWith("comic_", StringComparison.Ordinal) &&
                         name.EndsWith("_m.unity3d", StringComparison.Ordinal))
                {
                    // The _s files are 74x56 thumbnails; _m is the 368x276
                    // panel the comic viewer actually shows.
                    _comics.Add(name);
                }
                else if (name.StartsWith("story_storydata_", StringComparison.Ordinal) &&
                         name.EndsWith(".unity3d", StringComparison.Ordinal))
                {
                    string id = name.Substring(16, name.Length - 16 - ".unity3d".Length);
                    if (id.Length > 0 && id.All(char.IsDigit)) _stories.Add(name);
                }
            }

            foreach (var list in _headsById.Values) list.Sort(StringComparer.Ordinal);
            _idols.AddRange(_headsById.Keys.OrderBy(k => k, StringComparer.Ordinal));
            _accessories.Sort(StringComparer.Ordinal);
            _comics.Sort(StringComparer.Ordinal);
            _stories.Sort(StringComparer.Ordinal);
        }

        /// <summary>"3d_md_body0020_0_0_0.unity3d" -> "0020".</summary>
        static string BodyIdOf(string bodyName)
        {
            const string prefix = "3d_md_body";
            int start = prefix.Length;
            int end = bodyName.IndexOf('_', start);
            return end > start ? bodyName.Substring(start, end - start) : null;
        }

        void LoadIdol(int at, int costume, string costumeHint = null)
        {
            if (_idols.Count == 0) return;
            _idolAt = (at % _idols.Count + _idols.Count) % _idols.Count;

            var costumes = _headsById[_idols[_idolAt]];
            if (costumeHint != null)
            {
                int found = costumes.FindIndex(c => c.Contains("_" + costumeHint));
                if (found >= 0) costume = found;
            }
            _costumeAt = (costume % costumes.Count + costumes.Count) % costumes.Count;

            Load(costumes[_costumeAt]);
        }

        void Load(string headName)
        {
            _status = "loading " + headName;
            var song = _live?.Current;
            Unload();

            _builder = new CharacterBuilder(_index, _host, _bodies);
            if (!_builder.Build(headName))
            {
                _status = headName + ": " + (_builder.Error ?? "failed");
                _builder.Dispose();
                _builder = null;
                return;
            }

            _builder.Root.transform.position = Vector3.zero;
            Frame();
            PlaceCamera();

            string costume = Path.GetFileNameWithoutExtension(headName);
            string idolName = _labels?.IdolName(_builder.CharaId);
            _status = (idolName != null ? idolName + "  ·  " : "") +
                      $"{_builder.CharaId}  ·  {costume}  ·  " +
                      (_builder.BodyName != null ? "full body" : "head only");
            Debug.Log("[viewer] " + _status);

            ApplyFace(_face);
            if (_accAt >= 0) ApplyAccessory(_accAt, _attachBone);

            // A costume change rebuilds the body, so the dance starts over on
            // the new one rather than dying with the old.
            if (song != null && _builder.Body != null && _live.Play(song, _builder.Body))
                _status += $"  ·  live {song.Id}";
        }

        /// <summary>Shows one 4-koma panel from the game's own comic bundles.</summary>
        void LoadComic(int at)
        {
            if (_comics.Count == 0) return;

            _comicAt = (at % _comics.Count + _comics.Count) % _comics.Count;
            Unload();

            string name = _comics[_comicAt];
            _comicTex = _host.Textures(name).FirstOrDefault();
            _status = $"{name}   [{_comicAt + 1}/{_comics.Count}]" +
                      (_comicTex != null ? $"  {_comicTex.width}x{_comicTex.height}" : "  (no panel)");
            Debug.Log("[comic] " + _status);
        }

        IEnumerator CaptureComics()
        {
            yield return new WaitForSeconds(0.5f);
            if (_comics.Count == 0)
            {
                Debug.Log("[comics] no comic bundles");
                Application.Quit();
                yield break;
            }

            _comicMode = true;
            Directory.CreateDirectory(_comicsDir);

            const int count = 24;
            for (int i = 0; i < count && i < _comics.Count; i++)
            {
                LoadComic(i);
                yield return null;

                if (_comicTex == null) continue;
                var rt = RenderTexture.GetTemporary(_comicTex.width * 2, _comicTex.height * 2, 0);
                Graphics.Blit(_comicTex, rt);
                TextureExport.Save(rt, Path.Combine(_comicsDir, Path.GetFileNameWithoutExtension(_comics[i]) + ".png"));
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }

            Debug.Log($"[comics] wrote {Mathf.Min(count, _comics.Count)} panels to {_comicsDir}");
            Application.Quit();
        }

        /// <summary>Hangs an accessory by index in the catalogue.</summary>
        void ApplyAccessory(int at, string bone = null)
        {
            if (_builder == null || _accessories.Count == 0) return;

            if (at < 0) at += _accessories.Count;
            _accAt = at % _accessories.Count;

            // The previous accessory is destroyed with the builder's objects,
            // so hanging a second one means reloading the character's parts.
            ClearAccessory();

            string id = _accessories[_accAt];
            if (!_builder.AddAccessory(id, 0, bone ?? _attachBone))
            {
                Debug.Log($"[acc] {id}: {_builder.Error}");
                _accAt = -1;
                return;
            }

            _attachBone = bone ?? _attachBone;
            Debug.Log($"[acc] acc{id} on {_builder.LastAttachBone}");
        }

        void ClearAccessory()
        {
            if (_builder == null) return;
            _builder.RemoveAccessory();
        }

        void CycleAccessory(int step)
        {
            if (_accessories.Count == 0) return;
            ApplyAccessory((_accAt < 0 ? (step > 0 ? -1 : 0) : _accAt) + step);
        }

        void CycleAttachBone(int step)
        {
            var bones = _builder?.AttachBones();
            if (bones == null || bones.Count == 0) return;

            _attachAt = ((_attachAt + step) % bones.Count + bones.Count) % bones.Count;
            _attachBone = bones[_attachAt];
            if (_accAt >= 0) ApplyAccessory(_accAt, _attachBone);
            else Debug.Log($"[acc] attach point {_attachBone}");
        }

        /// <summary>Poses the face; the name is one of <see cref="FaceSet.Presets"/>.</summary>
        void ApplyFace(string name)
        {
            if (_builder?.Face == null) return;
            if (_builder.Face.ApplyPreset(name)) _face = name;
            else Debug.Log($"[viewer] no expression {name}");
        }

        void CycleFace(int step)
        {
            var presets = FaceSet.Presets;
            int at = Array.FindIndex(presets, p => p.Name == _face);
            int next = ((at < 0 ? 0 : at) + step) % presets.Length;
            if (next < 0) next += presets.Length;
            ApplyFace(presets[next].Name);
        }

        /// <summary>Puts the camera on the eyes, for looking at expressions.</summary>
        void FaceCloseUp()
        {
            if (_builder?.Root == null) return;

            var eyes = _builder.Root.GetComponentsInChildren<Transform>(true)
                .Where(t => t.name == "Eye_L" || t.name == "Eye_R").ToArray();
            if (eyes.Length != 2) return;

            _pivot = (eyes[0].position + eyes[1].position) * 0.5f + Vector3.down * 0.02f;
            _distance = 0.52f;
            _pitch = 4f;
            _yaw = 180f;
            PlaceCamera();
        }

        /// <summary>
        /// With --accs DIR, hangs every accessory on the head in turn and writes
        /// a picture of each. The attach point is a guess without the game's
        /// master data, so these pictures are how the guess gets checked.
        /// </summary>
        IEnumerator CaptureAccessories()
        {
            yield return new WaitForSeconds(0.6f);

            if (_builder?.Root == null)
            {
                Debug.Log("[accs] no character");
                Application.Quit();
                yield break;
            }

            Directory.CreateDirectory(_accsDir);
            HeadShot();
            yield return null;

            Debug.Log($"[accs] {_accessories.Count} accessories");
            int written = 0;
            for (int i = 0; i < _accessories.Count; i++)
            {
                ApplyAccessory(i);
                if (_accAt < 0) continue;               // it would not load
                yield return null;
                yield return null;
                if (SavePng(Path.Combine(_accsDir, "acc" + _accessories[i] + ".png"))) written++;
            }

            ClearAccessory();
            Debug.Log($"[accs] wrote {written} pictures to {_accsDir}");
            Application.Quit();
        }

        /// <summary>Frames the whole head, wide enough to show a hair ornament.</summary>
        void HeadShot()
        {
            if (_builder?.Root == null) return;

            var attach = _builder.Root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "Head_Attach");
            var head = _builder.Root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "Head" && t.parent != null && t.parent.name == "Neck");

            _pivot = attach != null ? attach.position
                : head != null ? head.position + Vector3.up * 0.15f
                : _builder.Root.transform.position + Vector3.up * 1.4f;
            _distance = 0.95f;
            _pitch = 6f;
            _yaw = 180f;
            PlaceCamera();
        }

        /// <summary>
        /// With --lives DIR, steps a song's dance through its length and writes
        /// a picture at each step. This is the only way to see the pose, since
        /// Editor batchmode cannot render a posed skinned mesh.
        /// </summary>
        IEnumerator CaptureLive()
        {
            yield return new WaitForSeconds(0.6f);

            if (_builder?.Body == null)
            {
                Debug.Log("[lives] no character");
                Application.Quit();
                yield break;
            }

            if (_live.Current == null)
            {
                if (_live.Songs.Count == 0)
                {
                    Debug.Log("[lives] no songs");
                    Application.Quit();
                    yield break;
                }
                StartSong(_live.Songs[0].Id);
            }

            if (_live.Current == null)
            {
                Debug.Log($"[lives] {_live.Error}");
                Application.Quit();
                yield break;
            }

            Directory.CreateDirectory(_livesDir);
            Frame();
            PlaceCamera();

            const int steps = 8;
            float length = _live.Length;
            _live.Pause();
            for (int i = 0; i < steps; i++)
            {
                _live.Seek(length * i / steps);
                if (_liveCam && _live.CameraPose(out Vector3 camAt, out Quaternion camRot))
                    _cam.transform.SetPositionAndRotation(camAt, camRot);
                yield return null;
                yield return null;
                SavePng(Path.Combine(_livesDir, $"t{i:00}.png"));
            }

            Debug.Log($"[lives] song {_live.Current.Id} {_live.Current.Motion} " +
                      $"{length:F2}s, wrote {steps} pictures to {_livesDir}");
            Application.Quit();
        }

        bool SavePng(string path)
        {
            var rt = RenderTexture.GetTemporary(1024, 1024, 24);
            var previous = _cam.targetTexture;
            _cam.targetTexture = rt;
            _cam.Render();
            _cam.targetTexture = previous;

            bool ok = TextureExport.Save(rt, path);
            RenderTexture.ReleaseTemporary(rt);
            return ok;
        }

        /// <summary>
        /// With --faces DIR, writes one picture per expression and quits: every
        /// preset, then each eye and mouth shape on its own. It has to run in
        /// the player rather than the Editor — the skinning matrices a camera
        /// render uses are only refreshed by the player loop, so in an Editor
        /// script every pose would come out looking like the resting face.
        /// </summary>
        IEnumerator CaptureFaces()
        {
            yield return new WaitForSeconds(0.6f);

            var face = _builder?.Face;
            if (face == null)
            {
                Debug.Log("[faces] this head has no expression clips");
                Application.Quit();
                yield break;
            }

            Directory.CreateDirectory(_facesDir);
            FaceCloseUp();
            yield return null;

            var shots = new List<string> { "rest" };
            shots.AddRange(FaceSet.Presets.Select(p => p.Name));
            shots.AddRange(face.Keys("eyeL").Select(k => "eyeL_" + k));
            shots.AddRange(face.Keys("mouth").Select(k => "mouth_" + k));

            foreach (string shot in shots)
            {
                if (shot == "rest") face.Apply(null, null, null);
                else if (shot.StartsWith("eyeL_", StringComparison.Ordinal))
                    face.Apply(shot.Substring(5), "face00_eyeR_open", "face00_mouth_close");
                else if (shot.StartsWith("mouth_", StringComparison.Ordinal))
                    face.Apply("face00_eyeL_open", "face00_eyeR_open", shot.Substring(6));
                else face.ApplyPreset(shot);

                // Two frames: one for the pose to reach the skinning matrices,
                // one to be sure the render picked them up.
                yield return null;
                yield return null;

                bool ok = SavePng(Path.Combine(_facesDir, shot + ".png"));
                if (!ok) Debug.Log($"[faces] FAILED {shot}");
            }

            Debug.Log($"[faces] wrote {shots.Count} pictures to {_facesDir}");
            Application.Quit();
        }

        void Unload()
        {
            // The dance graph holds a reference to the body's Animator, so it
            // has to go before the body does.
            _liveEffects?.Detach();
            _live?.Stop();
            _audio?.Stop();

            if (_builder != null)
            {
                if (_builder.Root != null) DestroyImmediate(_builder.Root);
                _builder.Dispose();
                _builder = null;
            }
            // A gallery may still be showing textures from the same host; do
            // not pull the bundles out from under it.
            bool overlay = (_cards != null && _cards.Visible) ||
                           (_sprites != null && _sprites.Visible) ||
                           (_room != null && _room.Visible) ||
                           (_browser != null && _browser.Visible);
            if (!overlay) _host.UnloadAll();
        }

        void OnDestroy()
        {
            _storyAudio?.Dispose();
            _storyVisuals?.Dispose();
            _cards?.Dispose();
            _sprites?.Dispose();
            _room?.Dispose();
            _browser?.Dispose();
            _liveEffects?.Dispose();
        }

        void Frame()
        {
            if (_builder?.Root == null) return;

            var bounds = CharacterBuilder.WorldBounds(_builder.Root);
            _pivot = bounds.center;
            float radius = Mathf.Max(bounds.extents.magnitude, 0.02f);

            // Fit the bounding sphere to the vertical field of view.
            float halfFov = _cam.fieldOfView * 0.5f * Mathf.Deg2Rad;
            _fit = radius / Mathf.Sin(halfFov) * 1.05f;
            _distance = _fit;
        }

        void PlaceCamera()
        {
            var rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            _cam.transform.rotation = rotation;
            _cam.transform.position = _pivot + rotation * Vector3.back * _distance;
        }

        void CloseOverlays()
        {
            if (_cards != null) _cards.Visible = false;
            if (_sprites != null) _sprites.Visible = false;
            if (_room != null) _room.Visible = false;
            if (_browser != null) _browser.Visible = false;
        }

        void Update()
        {
            if (_index == null) return;

            if (_cards != null && _cards.Visible)
            {
                _cards.Tick();
                if (_cards.Visible) return;
            }
            if (_sprites != null && _sprites.Visible)
            {
                _sprites.Tick();
                if (_sprites.Visible) return;
            }
            if (_room != null && _room.Visible)
            {
                _room.Tick();
                if (_room.Visible) return;
            }
            if (_browser != null && _browser.Visible)
            {
                _browser.Tick();
                if (_browser.Visible) return;
            }

            if (_storyMode && _story != null)
            {
                _storyVisuals?.Tick();
                if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.RightArrow) ||
                    Input.GetKeyDown(KeyCode.Return))
                    ShowStoryLine(_storyAt + 1);
                if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.Backspace))
                    ShowStoryLine(_storyAt - 1);
                if (Input.GetKeyDown(KeyCode.Y))
                {
                    _storyMode = false;
                    _storyAudio?.Stop();
                    _status = _builder != null ? "viewer" : "story closed";
                }
                if (Input.GetKeyDown(KeyCode.F11) ||
                ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.Return)))
            {
                Screen.fullScreen = !Screen.fullScreen;
            }
            if (Input.GetKeyDown(KeyCode.Escape)) Application.Quit();
                return;
            }

            if (_comicMode)
            {
                if (Input.GetKeyDown(KeyCode.RightArrow)) LoadComic(_comicAt + 1);
                if (Input.GetKeyDown(KeyCode.LeftArrow)) LoadComic(_comicAt - 1);
                if (Input.GetKeyDown(KeyCode.M))
                {
                    _comicMode = false;
                    _comicTex = null;
                    LoadIdol(_idolAt < 0 ? 0 : _idolAt, 0);
                }
                if (Input.GetKeyDown(KeyCode.F11) ||
                ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.Return)))
            {
                Screen.fullScreen = !Screen.fullScreen;
            }
            if (Input.GetKeyDown(KeyCode.Escape)) Application.Quit();
                return;
            }

            if (Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
            {
                _dragging = true;
                _dragFrom = Input.mousePosition;
                _liveCam = false;                   // the hand wins over the rig
            }
            if (Input.GetMouseButtonUp(1) || Input.GetMouseButtonUp(2)) _dragging = false;

            if (_dragging)
            {
                Vector3 delta = Input.mousePosition - _dragFrom;
                _dragFrom = Input.mousePosition;
                bool pan = Input.GetMouseButton(2) || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                if (pan)
                {
                    float scale = _distance * 0.0018f;
                    _pivot -= _cam.transform.right * (delta.x * scale) + _cam.transform.up * (delta.y * scale);
                }
                else
                {
                    _yaw += delta.x * 0.4f;
                    _pitch = Mathf.Clamp(_pitch - delta.y * 0.4f, -85f, 85f);
                }
                PlaceCamera();
            }

            float wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f)
            {
                _distance = Mathf.Clamp(_distance * (1f - wheel * 0.12f), _fit * 0.25f, _fit * 4f);
                _liveCam = false;
                PlaceCamera();
            }

            if (Input.GetKeyDown(KeyCode.RightArrow)) LoadIdol(_idolAt + 1, 0);
            if (Input.GetKeyDown(KeyCode.LeftArrow)) LoadIdol(_idolAt - 1, 0);
            if (Input.GetKeyDown(KeyCode.UpArrow)) LoadIdol(_idolAt, _costumeAt + 1);
            if (Input.GetKeyDown(KeyCode.DownArrow)) LoadIdol(_idolAt, _costumeAt - 1);
            if (Input.GetKeyDown(KeyCode.R)) { Frame(); PlaceCamera(); }
            if (Input.GetKeyDown(KeyCode.F)) CycleFace(1);
            if (Input.GetKeyDown(KeyCode.G)) CycleFace(-1);
            if (Input.GetKeyDown(KeyCode.A)) CycleAccessory(1);
            if (Input.GetKeyDown(KeyCode.Z)) CycleAccessory(-1);
            if (Input.GetKeyDown(KeyCode.RightBracket)) CycleAttachBone(1);
            if (Input.GetKeyDown(KeyCode.LeftBracket)) CycleAttachBone(-1);
            if (Input.GetKeyDown(KeyCode.Tab)) _showList = !_showList;
            if (Input.GetKeyDown(KeyCode.Y))
            {
                if (_story == null && _stories.Count > 0) LoadStory(_stories[0]);
                EnterStory();
            }
            if (Input.GetKeyDown(KeyCode.K) && EnsureCards() != null)
            {
                CloseOverlays();
                _cards.Visible = true;
                _cards.Open(0);
            }
            if (Input.GetKeyDown(KeyCode.P) && EnsureSprites() != null)
            {
                CloseOverlays();
                _sprites.Visible = true;
                _sprites.Open(_idolAt >= 0 && _idolAt < _idols.Count ? _idols[_idolAt] : _wantChara);
            }
            if (Input.GetKeyDown(KeyCode.O) && EnsureRoom() != null)
            {
                CloseOverlays();
                _room.Visible = true;
                _room.Open(0);
            }
            if (Input.GetKeyDown(KeyCode.F11) ||
                ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.Return)))
            {
                Screen.fullScreen = !Screen.fullScreen;
            }
            if (Input.GetKeyDown(KeyCode.Escape)) Application.Quit();

            if (_live?.Current != null)
            {
                _live.Tick(Time.deltaTime);
                _liveEffects?.Tick(_live.Time, _live.Playing);
                _audio?.Sync(_live.Playing, _live.Time);
                if (Input.GetKeyDown(KeyCode.Space))
                {
                    if (_live.Playing) _live.Pause();
                    else _live.Resume();
                }
                if (Input.GetKeyDown(KeyCode.Comma)) _live.Seek(_live.Time - 0.25f);
                if (Input.GetKeyDown(KeyCode.Period)) _live.Seek(_live.Time + 0.25f);
                if (Input.GetKeyDown(KeyCode.N)) CycleSong(1);
                if (Input.GetKeyDown(KeyCode.B)) CycleSong(-1);
                if (Input.GetKeyDown(KeyCode.L)) _showSongs = !_showSongs;
                if (Input.GetKeyDown(KeyCode.C)) _liveCam = !_liveCam;
                if (Input.GetKeyDown(KeyCode.M) && _comics.Count > 0)
                {
                    _comicMode = true;
                    LoadComic(_comicAt < 0 ? 0 : _comicAt);
                    return;
                }

                if (_liveCam && _live.CameraPose(out Vector3 camAt, out Quaternion camRot))
                    _cam.transform.SetPositionAndRotation(camAt, camRot);
            }
        }

        /// <summary>One row of buttons, so every mode is reachable with the mouse.</summary>
        void DrawModeBar()
        {
            string[] labels = { "Idol", "Assets", "Cards", "Sprites", "Room", "Story", "Comic", "Jukebox", "Scene", "glTF", "FBX" };
            float x = 8f, y = 31f, w = 66f, h = 22f;
            GUI.color = new Color(0, 0, 0, 0.58f);
            GUI.DrawTexture(new Rect(0, y - 3, Screen.width, h + 6), Texture2D.whiteTexture);
            GUI.color = Color.white;

            for (int i = 0; i < labels.Length; i++)
            {
                if (!GUI.Button(new Rect(x + i * (w + 4), y, w, h), labels[i])) continue;

                switch (i)
                {
                    case 0:
                        CloseOverlays();
                        _storyMode = false;
                        _comicMode = false;
                        _storyAudio?.Stop();
                        if (_builder == null) LoadIdol(_idolAt < 0 ? 0 : _idolAt, 0);
                        break;
                    case 1:
                        if (EnsureBrowser() != null) { CloseOverlays(); _browser.Visible = true; }
                        break;
                    case 2:
                        if (EnsureCards() != null)
                        {
                            CloseOverlays();
                            _cards.Visible = true;
                            if (_cards.Count > 0) _cards.Open(0);
                        }
                        break;
                    case 3:
                        if (EnsureSprites() != null)
                        {
                            CloseOverlays();
                            _sprites.Visible = true;
                            _sprites.Open(_idolAt >= 0 && _idolAt < _idols.Count ? _idols[_idolAt] : _wantChara);
                        }
                        break;
                    case 4:
                        if (EnsureRoom() != null) { CloseOverlays(); _room.Visible = true; _room.Open(0); }
                        break;
                    case 5:
                        if (_story == null && _stories.Count > 0) LoadStory(_stories[0]);
                        EnterStory();
                        break;
                    case 6:
                        if (_comics.Count > 0)
                        {
                            CloseOverlays();
                            _storyMode = false;
                            _storyAudio?.Stop();
                            _comicMode = true;
                            LoadComic(_comicAt < 0 ? 0 : _comicAt);
                        }
                        break;
                    case 7:
                        CloseOverlays();
                        _storyMode = false;
                        _comicMode = false;
                        _storyAudio?.Stop();
                        _showSongs = true;
                        if (_live?.Current == null)
                        {
                            var first = _live?.Songs.FirstOrDefault(s => _audio.HasAudio(s.MusicId));
                            if (first != null) StartSong(first.Id);
                        }
                        break;
                    case 8:
                        _showSceneControls = !_showSceneControls;
                        break;
                    case 9:
                        ExportCurrentModel(false);
                        break;
                    case 10:
                        ExportCurrentModel(true);
                        break;
                }
            }
        }

        void OnGUI()
        {
            GUI.color = new Color(0, 0, 0, 0.72f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, 28), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(12, 6, Screen.width - 24, 22), _status);
            DrawModeBar();

            if (_cards != null && _cards.Visible)
            {
                _cards.Draw();
                return;
            }
            if (_sprites != null && _sprites.Visible)
            {
                _sprites.Draw();
                return;
            }
            if (_room != null && _room.Visible)
            {
                _room.Draw();
                return;
            }
            if (_browser != null && _browser.Visible)
            {
                _browser.Draw();
                return;
            }

            if (_comicMode)
            {
                if (_comicTex != null)
                {
                    float w = _comicTex.width, h = _comicTex.height;
                    float scale = Mathf.Min((Screen.width - 24f) / w, (Screen.height - 64f) / h);
                    var rect = new Rect((Screen.width - w * scale) * 0.5f,
                                        36f + (Screen.height - 64f - h * scale) * 0.5f,
                                        w * scale, h * scale);
                    GUI.DrawTexture(rect, _comicTex, ScaleMode.ScaleToFit, true);
                }

                GUI.color = new Color(0, 0, 0, 0.55f);
                GUI.DrawTexture(new Rect(0, Screen.height - 24, Screen.width, 24), Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(new Rect(12, Screen.height - 21, Screen.width - 24, 20),
                    "←/→ panel · M back to the idol · Esc quit");
                return;
            }

            if (_storyMode && _story != null && _story.Lines.Count > 0)
            {
                _storyVisuals?.DrawBackdrop();
                float width = Mathf.Min(Screen.width - 48f, 900f);
                var area = new Rect((Screen.width - width) * 0.5f, Screen.height - 218f, width, 170f);
                GUI.color = new Color(0, 0, 0, 0.82f);
                GUI.DrawTexture(area, Texture2D.whiteTexture);
                GUI.color = Color.white;

                var line = _story.Lines[_storyAt];
                GUI.Label(new Rect(area.x + 14, area.y + 8, area.width - 28, 22),
                    $"{_storyAt + 1}/{_story.Lines.Count}" +
                    (line.Speaker != null ? "  ·  " + line.Speaker : ""));
                GUI.Label(new Rect(area.x + 14, area.y + 34, area.width - 28, area.height - 62),
                          line.Text, new GUIStyle(GUI.skin.label) { wordWrap = true });
                GUI.Label(new Rect(area.x + 14, area.y + area.height - 22, area.width - 28, 18),
                    "space/→ next · ← back · Y viewer · Esc quit");
                return;
            }

            if (_showList) DrawIdolList();
            if (_builder?.Face != null) DrawFaceList();
            if (_showSceneControls) DrawSceneControls();
            if (_showSongs && _live != null) DrawSongList();
            if (_live?.Current != null) DrawTransport();

            GUI.color = new Color(0, 0, 0, 0.55f);
            GUI.DrawTexture(new Rect(0, Screen.height - 24, Screen.width, 24), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(12, Screen.height - 21, Screen.width - 24, 20),
                "right-drag orbit · wheel zoom · ←/→ idol · ↑/↓ costume · F/G expression · A/Z accessory · [/] attach · L songs · M comics · Y story · C camera · R reframe · Esc quit");
        }

        /// <summary>The song list, one row per row of the game's own table.</summary>
        void DrawSongList()
        {
            const float width = 260f;
            var area = new Rect(8, 36, width, Mathf.Min(Screen.height - 120, 460));
            GUI.color = new Color(0, 0, 0, 0.62f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUILayout.BeginArea(new Rect(area.x + 4, area.y + 4, area.width - 8, area.height - 8));
            GUILayout.Label($"{_live.Songs.Count} songs");

            _songScroll = GUILayout.BeginScrollView(_songScroll);
            for (int i = 0; i < _live.Songs.Count; i++)
            {
                var song = _live.Songs[i];
                bool current = i == _songAt;
                if (GUILayout.Button((current ? "▶ " : "") + SongLabel(song)))
                {
                    StartSong(song.Id);
                    _showSongs = true;
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        string SongLabel(LiveStage.Song song)
        {
            string name = _labels?.SongName(song.MusicId);
            string label = name != null ? $"{song.Id}  {name}" : song.Label;
            return _audio != null && _audio.HasAudio(song.MusicId) ? "♪ " + label : label;
        }

        /// <summary>Playhead, pause and scrub for the song that is playing.</summary>
        void DrawTransport()
        {
            float width = Mathf.Min(Screen.width - 32f, 560f);
            var area = new Rect((Screen.width - width) * 0.5f, Screen.height - 84f, width, 52f);
            GUI.color = new Color(0, 0, 0, 0.62f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            var song = _live.Current;
            var jacket = _liveEffects?.Jacket(song.MusicId);
            if (jacket != null)
                GUI.DrawTexture(new Rect(area.x + area.width - 54, area.y + 3, 48, 48),
                                jacket, ScaleMode.ScaleToFit, true);

            GUI.Label(new Rect(area.x + 8, area.y + 4, area.width - (jacket != null ? 72 : 16), 18),
                $"{SongLabel(song)}  ·  {song.Motion}  ·  {_live.Time:F2} / {_live.Length:F2}s" +
                (_audio != null && _audio.HasClip ? "  ·  " + _audio.Status : ""));

            if (GUI.Button(new Rect(area.x + 8, area.y + 24, 54, 20), _live.Playing ? "pause" : "play"))
            {
                if (_live.Playing) _live.Pause();
                else _live.Resume();
            }
            if (GUI.Button(new Rect(area.x + 66, area.y + 24, 48, 20), _live.Loop ? "loop" : "once"))
                _live.Loop = !_live.Loop;
            if (GUI.Button(new Rect(area.x + 118, area.y + 24, 48, 20), $"{_live.Speed:0.##}x"))
            {
                float[] speeds = { 0.25f, 0.5f, 1f, 1.5f, 2f };
                int cur = Array.FindIndex(speeds, s => Mathf.Abs(s - _live.Speed) < 0.05f);
                _live.Speed = speeds[(cur + 1) % speeds.Length];
            }

            float track = area.width - 178f;
            float at = _live.Length > 0.001f ? _live.Time / _live.Length : 0f;
            float seek = GUI.HorizontalSlider(new Rect(area.x + 172, area.y + 30, track, 16), at, 0f, 1f);
            if (Mathf.Abs(seek - at) > 0.001f) _live.Seek(seek * _live.Length);
        }

        void EnsureKeyLight()
        {
            _keyLight = FindObjectOfType<Light>();
            if (_keyLight == null)
            {
                var go = new GameObject("Key Light");
                _keyLight = go.AddComponent<Light>();
                _keyLight.type = LightType.Directional;
            }
            ApplySceneSettings();
        }

        void ApplySceneSettings()
        {
            if (_keyLight != null)
            {
                _keyLight.intensity = _lightIntensity;
                _keyLight.transform.rotation = Quaternion.Euler(_lightElevation, _lightAzimuth, 0f);
            }
            if (_cam != null)
            {
                Color[] bgs =
                {
                    new Color(0.07f, 0.08f, 0.10f),
                    new Color(0.22f, 0.23f, 0.25f),
                    new Color(0.92f, 0.92f, 0.92f),
                    new Color(0.05f, 0.55f, 0.15f),
                    Color.black,
                };
                _cam.backgroundColor = bgs[_bgPreset % bgs.Length];
            }
        }

        void DrawSceneControls()
        {
            var area = new Rect(Screen.width - 230f, 36f, 222f, 148f);
            GUI.color = new Color(0, 0, 0, 0.72f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            GUILayout.BeginArea(new Rect(area.x + 8, area.y + 6, area.width - 16, area.height - 12));
            GUILayout.Label($"Light intensity: {_lightIntensity:F2}");
            float ni = GUILayout.HorizontalSlider(_lightIntensity, 0f, 3f);
            GUILayout.Label($"Light angle: {_lightElevation:F0}° / {_lightAzimuth:F0}°");
            float ne = GUILayout.HorizontalSlider(_lightElevation, -20f, 85f);
            float na = GUILayout.HorizontalSlider(_lightAzimuth, -180f, 180f);
            if (Mathf.Abs(ni - _lightIntensity) > 0.01f || Mathf.Abs(ne - _lightElevation) > 0.5f || Mathf.Abs(na - _lightAzimuth) > 0.5f)
            {
                _lightIntensity = ni;
                _lightElevation = ne;
                _lightAzimuth = na;
                ApplySceneSettings();
            }
            string[] bgNames = { "Dark", "Gray", "White", "Green", "Black" };
            if (GUILayout.Button($"Background: {bgNames[_bgPreset % bgNames.Length]}"))
            {
                _bgPreset = (_bgPreset + 1) % bgNames.Length;
                ApplySceneSettings();
            }
            GUILayout.EndArea();
        }

        CardGallery EnsureCards() => _cards ??= Safe(() =>
            new CardGallery(_index, _host, Path.Combine(ViewerPaths.Data, "master", "cards.json")), "cards");
        SpriteViewer EnsureSprites() => _sprites ??= Safe(() =>
            new SpriteViewer(_index, _host, _labels), "sprites");
        RoomViewer EnsureRoom() => _room ??= Safe(() =>
            new RoomViewer(_index, _host), "room");
        AssetBrowser EnsureBrowser() => _browser ??= Safe(() =>
            new AssetBrowser(_index, _host), "browser");
        StoryVisuals EnsureStoryVisuals() => _storyVisuals ??= Safe(() =>
            new StoryVisuals(_index, _host, Path.Combine(ViewerPaths.Data, "master", "story_art.json")), "story-art");

        IEnumerator RunBenchmark(string outPath)
        {
            yield return null;
            var swWarm = System.Diagnostics.Stopwatch.StartNew();
            if (_idols.Count > 0) LoadIdol(0, 0);
            swWarm.Stop();

            var swFps = System.Diagnostics.Stopwatch.StartNew();
            const int frames = 60;
            for (int i = 0; i < frames; i++) yield return null;
            swFps.Stop();
            float fps = frames / Mathf.Max(0.001f, (float)swFps.Elapsed.TotalSeconds);
            long memMb = UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / (1024L * 1024L);

            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath,
                "# Performance Benchmark Report\n\n" +
                $"| Metric | Measured |\n|---|---|\n" +
                $"| Warm model load | {swWarm.ElapsedMilliseconds} ms |\n" +
                $"| Interactive FPS (60 frames) | {fps:F1} |\n" +
                $"| Total allocated memory | {memMb} MB |\n");
            Debug.Log($"[bench] warm={swWarm.ElapsedMilliseconds}ms fps={fps:F1} mem={memMb}MB -> {outPath}");
            Application.Quit();
        }

        void ExportCurrentModel(bool fbx)
        {
            if (_builder?.Root == null) { _status = "export: no model loaded"; return; }
            string dir = Path.Combine(ViewerPaths.Root, "work", "export_viewer", _builder.CharaId ?? "model");
            string stem = _builder.CharaId ?? "model";
            bool ok = fbx
                ? ModelExporter.ExportFbxAscii(_builder.Root, dir, stem, out string path, out string err)
                : ModelExporter.ExportGltf(_builder.Root, dir, stem, out path, out err);
            _status = ok ? $"exported {(fbx ? "FBX" : "glTF")} -> {path}" : $"export failed: {err}";
            Debug.Log("[export] " + _status);
        }

        void DrawFaceList()
        {
            const float width = 150f;
            var presets = FaceSet.Presets;
            var area = new Rect(Screen.width - width - 8, 36, width, presets.Length * 22f + 8);
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            for (int i = 0; i < presets.Length; i++)
            {
                var row = new Rect(area.x + 4, area.y + 4 + i * 22f, width - 8, 20f);
                if (presets[i].Name == _face)
                {
                    GUI.color = new Color(0.25f, 0.5f, 0.9f, 0.6f);
                    GUI.DrawTexture(row, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                }

                if (GUI.Button(row, presets[i].Name, GUIStyle.none)) ApplyFace(presets[i].Name);
            }
        }

        void DrawIdolList()
        {
            const float width = 220f;
            var area = new Rect(8, 36, width, Screen.height - 72);
            GUI.color = new Color(0, 0, 0, 0.6f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            GUI.color = Color.white;

            var view = new Rect(area.x + 4, area.y + 4, area.width - 8, area.height - 8);
            float rowHeight = 22f;
            var content = new Rect(0, 0, view.width - 20, _idols.Count * rowHeight);

            _scroll = GUI.BeginScrollView(view, _scroll, content);
            for (int i = 0; i < _idols.Count; i++)
            {
                var row = new Rect(0, i * rowHeight, content.width, rowHeight);
                if (i == _idolAt)
                {
                    GUI.color = new Color(0.25f, 0.5f, 0.9f, 0.6f);
                    GUI.DrawTexture(row, Texture2D.whiteTexture);
                    GUI.color = Color.white;
                }

                string id = _idols[i];
                int costumes = _headsById[id].Count;
                string name = _labels?.IdolName(id);
                string rowText = name != null ? $"{name}  {id}  ({costumes})" : $"{id}   ({costumes})";
                if (GUI.Button(row, rowText, GUIStyle.none))
                {
                    _scroll.y = Mathf.Max(0f, i * rowHeight - view.height * 0.5f);
                    LoadIdol(i, 0);
                }
            }
            GUI.EndScrollView();

            GUI.Label(new Rect(area.x + 6, area.y + area.height - 20, area.width - 12, 18),
                $"{_idols.Count} idols");
        }

        IEnumerator Capture()
        {
            yield return new WaitForSeconds(0.4f);

            DumpTextures();

            var rt = RenderTexture.GetTemporary(1024, 1024, 24);
            var previous = _cam.targetTexture;
            _cam.targetTexture = rt;
            _cam.Render();
            _cam.targetTexture = previous;

            bool ok = TextureExport.Save(rt, _shot);
            RenderTexture.ReleaseTemporary(rt);
            Debug.Log($"[shot] {(ok ? "wrote" : "FAILED")} {_shot}");

            yield return new WaitForSeconds(0.2f);
            Application.Quit();
        }

        /// <summary>
        /// With --shot, also report what each material is actually bound to and
        /// save the first two textures, so a white render can be blamed on the
        /// texture or on the shader instead of guessed at.
        /// </summary>
        void DumpTextures()
        {
            if (_builder?.Root == null) return;

            int saved = 0;
            foreach (var renderer in _builder.Root.GetComponentsInChildren<Renderer>(true))
            {
                var material = renderer.sharedMaterials.FirstOrDefault(m => m != null);
                var texture = material != null ? material.mainTexture : null;
                Debug.Log($"[tex] {renderer.name}: shader={(material != null ? material.shader.name : "none")} " +
                          $"texture={(texture != null ? texture.name : "none")}" +
                          (texture is Texture2D t ? $" {t.width}x{t.height} {t.format}" : ""));

                if (texture is Texture2D t2)
                {
                    Debug.Log($"[tex] {t2.name}: readable={t2.isReadable}");
                    try
                    {
                        var raw = t2.GetRawTextureData();
                        Debug.Log($"[tex] {t2.name}: raw {raw.Length} bytes, first={(raw.Length > 0 ? raw[0].ToString("X2") : "none")}");
                    }
                    catch (Exception e)
                    {
                        Debug.Log($"[tex] {t2.name}: raw failed {e.GetType().Name} {e.Message}");
                    }
                }

                if (texture != null && saved < 2)
                {
                    TextureExport.Save(texture, Path.ChangeExtension(_shot, $"_tex{saved}.png"));
                    saved++;
                }
            }
        }
    }
}
