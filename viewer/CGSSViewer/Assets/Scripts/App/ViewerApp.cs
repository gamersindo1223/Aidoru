using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CGSSViewer.Assets;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Main CGSS desktop viewer &amp; 3D Live MV theater.
    /// </summary>
    public sealed partial class ViewerApp : MonoBehaviour
    {
        static readonly string[] SlotShortLabels = { "C", "L1", "R1", "L2", "R2" };
        readonly CuttTimeline.FacialState[] _liveFaces = new CuttTimeline.FacialState[5];

        BundleIndex _index;
        BundleHost _host;
        BodyCatalog _bodyCatalog;
        CharacterBuilder _builder;
        readonly CharacterBuilder[] _unitBuilders = new CharacterBuilder[4];

        readonly Dictionary<string, string> _bodies = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, List<string>> _headsById = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        readonly List<string> _idols = new List<string>();
        readonly List<int> _filteredIdols = new List<int>();
        readonly List<int> _filteredSongs = new List<int>();

        int _idolAt = -1;
        int _costumeAt;
        string _status = "starting";
        string _wantChara;
        string _wantCostume;
        string _wantFace;
        string _wantAcc;
        string _shot;
        string _shotGui;
        string _facesDir;
        string _accsDir;
        string _face = "normal";
        string _wantSong;
        float _wantSeek = -1f;
        string _multiSeekSpec;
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
        float _lightIntensity = 1.15f;
        float _lightElevation = 36f;
        float _lightAzimuth = 22f;
        int _bgPreset;
        float _freeFov = 26f;

        string _exportGlbDir;
        string _exportGltfDir;
        string _exportFbxDir;
        string _exportObjDir;
        string _recordPath;
        float _recordSecs = 3f;
        int _recordCliFps = 30;
        int _recordCliW = 1280;
        int _recordCliH = 720;
        bool _recordCliRealtime;
        bool _cliRecordingActive;
        bool _recordingFullMv;
        bool _recSavedLoop = true;
        VideoRecorder _recorder;
        int _recordFps = 30;
        bool _record1080p;
        string _benchOut;
        Coroutine _audioPlayback;
        bool _jukebox;
        bool _wantCards;
        bool _wantSprites;
        bool _wantRoom;
        string _wantSprite;
        string _wantUv;
        string _switchSong;
        float _captureWait = 0.8f;
        int _wantRoomAt;
        int _wantCardAt;

        // UI state (strictly non-overlapping docks)
        bool _hideUi;
        bool _wantHideUi;
        float _hideUiHintUntil;
        int _leftTab;           // 0 = Idols & Costumes, 1 = Live MV & Unit
        int _rightTab;          // 0 = Face & Gear, 1 = Cam & Export
        bool _collapseLeft;
        bool _collapseRight;
        string _idolSearch = "";
        string _songSearch = "";
        bool _audioOnlySongs;
        bool _unitMode = true;
        bool? _forceUnit;
        bool _autoCast = true;
        int _editingUnitSlot = -1;
        readonly string[] _unitHeads = new string[5];

        string _storyName;
        int _songAt = -1;
        Vector2 _songScroll;
        Vector2 _costumeScroll;
        bool _liveCam = true;

        readonly List<string> _comics = new List<string>();
        int _comicAt = -1;
        Texture2D _comicTex;
        bool _comicMode;
        string _comicsDir;

        readonly List<string> _stories = new List<string>();
        StoryCatalog _storyCatalog;
        readonly List<StoryCatalog.Entry> _filteredStories = new List<StoryCatalog.Entry>();
        StoryCatalog.CategoryKind _storyCat = StoryCatalog.CategoryKind.All;
        string _storySearch = "";
        bool _storyVoicedOnly;
        bool _storyBrowserOpen = true;
        bool _storyLogOpen;
        bool _storyAuto;
        float _storyAutoWait;
        Vector2 _storyBrowserScroll;
        Vector2 _storyLogScroll;
        readonly List<int> _storyHistory = new List<int>();
        StoryScript _story;
        int _storyAt;
        bool _storyMode;
        string _wantStory;
        int _wantStoryLine = -1;
        bool _wantStoryHideBrowser;
        bool _wantStories;

        readonly List<string> _accessories = new List<string>();
        int _accAt = -1;
        int _attachAt = -1;
        string _attachBone;
        bool _wantHeadShot;
        float _wantPitch = float.NaN;
        float _wantYaw = float.NaN;
        float _wantDist = float.NaN;

        Camera _cam;
        LivePostEffects _livePost;
        Vector3 _pivot;
        float _yaw = 180f;
        float _pitch = 6f;
        float _distance = 3f;
        float _fit = 3f;
        bool _dragging;
        Vector3 _dragFrom;

        Vector2 _idolScroll;
        Vector2 _rightScroll;

        bool _bootReady;
        string _bootStatus = "Starting CGSSViewer...";
        float _bootProgress;
        readonly HashSet<int> _audioAvailable = new HashSet<int>();

        void Start()
        {
            Application.runInBackground = true;
            UmaModels.CaptureMainThreadPaths();
            ExternalModelCatalog.CaptureMainThreadPaths();

            _cam = Camera.main;
            if (_cam == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                _cam = go.AddComponent<Camera>();
            }
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.07f, 0.08f, 0.10f);
            _cam.fieldOfView = _freeFov;
            _cam.nearClipPlane = 0.03f;
            _cam.farClipPlane = 250f;
            _cam.allowHDR = true;
            _livePost = _cam.GetComponent<LivePostEffects>() ?? _cam.gameObject.AddComponent<LivePostEffects>();
            _livePost.ResetState();
            if (_cam.GetComponent<AudioListener>() == null)
                _cam.gameObject.AddComponent<AudioListener>();
            _audio = new AudioPlayer(gameObject);

            ParseArgs();
            _bootReady = false;
            _bootStatus = "Loading asset index...";
            _bootProgress = 0.08f;
            StartCoroutine(BootRoutine());
        }

        IEnumerator BootRoutine()
        {
            // Paint Frame 1 immediately so Windows never marks the window "(Not Responding)".
            yield return null;

            string indexPath = ViewerPaths.Index;
            string cachePath = ViewerPaths.Cache;
            string master = Path.Combine(ViewerPaths.Data, "master");

            BundleIndex loadedIndex = null;
            BodyCatalog loadedBody = null;
            Exception bootErr = null;
            var indexTask = Task.Run(() =>
            {
                try
                {
                    loadedIndex = BundleIndex.Load(indexPath, cachePath);
                    loadedBody = new BodyCatalog(loadedIndex, master);
                }
                catch (Exception e) { bootErr = e; }
            });
            while (!indexTask.IsCompleted) yield return null;

            if (bootErr != null || loadedIndex == null)
            {
                _status = "assets: " + (bootErr?.Message ?? "index load failed");
                if (bootErr != null) Debug.LogException(bootErr);
                _bootReady = true;
                yield break;
            }

            _index = loadedIndex;
            _bodyCatalog = loadedBody;
            _host = new BundleHost(_index);

            _bootStatus = "Building idol catalog...";
            _bootProgress = 0.28f;
            yield return null;

            BuildCatalog();
            Debug.Log($"[viewer] {_idols.Count} idols, {_headsById.Values.Sum(l => l.Count)} costumes, " +
                      $"{_bodyCatalog.MeshDressCount} body dresses from {indexPath}");

            _bootStatus = "Loading song catalog...";
            _bootProgress = 0.44f;
            yield return null;

            _live = new LiveStage(_index, _host);
            _live.Seeked += () =>
            {
                if (_cliRecordingActive) return;
                foreach (var guest in _guests) guest?.ResetSprings();
                _builder?.Face?.ResetFades();
                foreach (var builder in _unitBuilders) builder?.Face?.ResetFades();
            };
            if (_live.LoadCatalog())
                Debug.Log($"[live] {_live.Songs.Count} songs from 3d_live");
            else
                Debug.Log($"[live] song table: {_live.Error}");

            _bootStatus = "Loading idol & song names...";
            _bootProgress = 0.60f;
            yield return null;

            var idolsSnapshot = _idols.ToArray();
            var musicIdsSnapshot = _live.Songs.Select(s => s.MusicId).Distinct().ToArray();
            MasterLabels loadedLabels = null;
            var audioIds = new List<int>();
            var labelClock = System.Diagnostics.Stopwatch.StartNew();
            var labelsTask = Task.Run(() =>
            {
                loadedLabels = MasterLabels.Load(
                    Path.Combine(master, "labels.bin"),
                    Path.Combine(master, "labels.json"),
                    idolsSnapshot, musicIdsSnapshot);
                for (int i = 0; i < musicIdsSnapshot.Length; i++)
                {
                    int mid = musicIdsSnapshot[i];
                    if (File.Exists(AudioPlayer.PathFor(mid))) audioIds.Add(mid);
                }
            });
            while (!labelsTask.IsCompleted) yield return null;

            _labels = loadedLabels;
            _audioAvailable.Clear();
            foreach (int mid in audioIds) _audioAvailable.Add(mid);
            Debug.Log($"[labels] ready in {labelClock.ElapsedMilliseconds} ms");

            if (HasCommandModelArgs())
            {
                _bootStatus = "Preparing custom models...";
                _bootProgress = 0.74f;
                yield return null;
                var cmdTask = Task.Run(() => CommandModels());
                while (!cmdTask.IsCompleted) yield return null;
            }
            else
            {
                CommandModels();
                PrepareRestoredStageFormation();
            }

            RebuildIdolFilter();
            RebuildSongFilter();

            _storyAudio = Safe(() => new StoryAudio(gameObject, _host), "story-audio");
            _liveEffects = Safe(() => new LiveEffects(_index, _host), "live-effects");
            if (_liveEffects != null) _liveEffects.SlotVisible = _live.IsSlotVisible;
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
                yield break;
            }

            if (_wantSongs)
            {
                foreach (var song in _live.Songs.Take(40))
                    Debug.Log($"[song] {song.Id},{song.Cutt},{song.Motion},{song.Camera},{song.Background}," +
                              $"{song.MusicId},{_labels.SongName(song.MusicId) ?? ""}");
                Debug.Log($"[song] {_live.Songs.Count} total");
                Application.Quit();
                yield break;
            }

            if (_idols.Count == 0)
            {
                _status = "no characters in the cache -- check " + ViewerPaths.Cache;
                _bootReady = true;
                yield break;
            }

            _bootStatus = "Loading idol...";
            _bootProgress = 0.88f;
            yield return null;

            int defaultAt = _idols.IndexOf("0101"); // Shimamura Uzuki when no --chara passed
            int at = !string.IsNullOrEmpty(_wantChara) ? _idols.IndexOf(_wantChara) : defaultAt;
            LoadIdol(at >= 0 ? at : 0, 0, _wantCostume);
            InitDefaultUnitHeads();
            ApplyRestoredUnitHeads();

            if (!string.IsNullOrEmpty(_wantFace)) ApplyFace(_wantFace);
            if (!string.IsNullOrEmpty(_wantAcc))
            {
                int accessoryAt = _accessories.IndexOf(_wantAcc);
                if (accessoryAt >= 0) ApplyAccessory(accessoryAt);
                else Debug.Log($"[acc] no accessory {_wantAcc}");
            }
            if (_wantHeadShot)
            {
                HeadShot();
                if (!float.IsNaN(_wantPitch)) _pitch = _wantPitch;
                if (!float.IsNaN(_wantYaw)) _yaw = _wantYaw;
                if (!float.IsNaN(_wantDist)) _distance = _wantDist;
                PlaceCamera();
            }
            else if (!float.IsNaN(_wantPitch) || !float.IsNaN(_wantYaw) || !float.IsNaN(_wantDist))
            {
                if (!float.IsNaN(_wantPitch)) _pitch = _wantPitch;
                if (!float.IsNaN(_wantYaw)) _yaw = _wantYaw;
                if (!float.IsNaN(_wantDist)) _distance = _wantDist;
                PlaceCamera();
            }
            if (!string.IsNullOrEmpty(_wantSong) && int.TryParse(_wantSong, out int songId))
            {
                _bootStatus = "Loading Live MV stage...";
                _bootProgress = 0.94f;
                yield return null;
                _leftTab = 1;
                StartSong(songId);
                if (_wantSeek >= 0f && _live?.Current != null)
                {
                    _live.Pause();
                    _live.Seek(_wantSeek);
                    _liveEffects?.Tick(_wantSeek, true);
                    TickLiveFaces(_wantSeek);
                    SyncLiveFrameVisuals(_wantSeek);
                }
            }
            if (!string.IsNullOrEmpty(_shot)) StartCoroutine(Capture());
            if (!string.IsNullOrEmpty(_shotGui)) StartCoroutine(CaptureWithGui());
            if (!string.IsNullOrEmpty(_facesDir)) StartCoroutine(CaptureFaces());
            if (!string.IsNullOrEmpty(_accsDir)) StartCoroutine(CaptureAccessories());
            if (!string.IsNullOrEmpty(_multiSeekSpec)) StartCoroutine(CaptureMultiSeek());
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
                if (wanted != null && LoadStory(wanted))
                {
                    if (_wantStoryHideBrowser) _storyBrowserOpen = false;
                    EnterStory(_wantStoryLine >= 0 ? _wantStoryLine : 0);
                }
                else Debug.Log($"[story] no script like {_wantStory}");
            }

            if (_jukebox)
            {
                _leftTab = 1;
                var first = _live.Songs.FirstOrDefault(s => HasSongAudio(s.MusicId)) ?? _live.Songs.FirstOrDefault();
                if (first != null) StartSong(first.Id);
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
            if (_wantHideUi)
            {
                _hideUi = true;
                _hideUiHintUntil = 0f;
            }
            if (!string.IsNullOrEmpty(_recordPath))
            {
                _bootProgress = 1f;
                _bootReady = true;
                StartCoroutine(CaptureRecording());
                yield break;
            }
            bool didExport = false;
            if (ResolveExportTarget(out var exportRoot, out var exportStem, out var exportFace))
            {
                // Native CLI consumers expect <chara>.<ext>, not the UI's costume suffix.
                if (exportRoot == _builder.Root) exportStem = _builder.CharaId ?? "model";
                if (!string.IsNullOrEmpty(_exportGlbDir))
                {
                    didExport = true;
                    if (ModelExporter.ExportGlb(exportRoot, _exportGlbDir, exportStem, out string p, out string err, exportFace))
                        Debug.Log($"[export] glb -> {p}");
                    else
                        Debug.LogError($"[export] glb failed: {err}");
                }
                if (!string.IsNullOrEmpty(_exportGltfDir))
                {
                    didExport = true;
                    if (ModelExporter.ExportGltf(exportRoot, _exportGltfDir, exportStem, out string p, out string err, exportFace))
                        Debug.Log($"[export] gltf -> {p}");
                    else
                        Debug.LogError($"[export] gltf failed: {err}");
                }
                if (!string.IsNullOrEmpty(_exportFbxDir))
                {
                    didExport = true;
                    if (ModelExporter.ExportFbxAscii(exportRoot, _exportFbxDir, exportStem, out string p, out string err, exportFace))
                        Debug.Log($"[export] fbx -> {p}");
                    else
                        Debug.LogError($"[export] fbx failed: {err}");
                }
                if (!string.IsNullOrEmpty(_exportObjDir))
                {
                    didExport = true;
                    if (ModelExporter.ExportObj(exportRoot, _exportObjDir, exportStem, out string p, out string err))
                        Debug.Log($"[export] obj -> {p}");
                    else
                        Debug.LogError($"[export] obj failed: {err}");
                }
            }
            _bootProgress = 1f;
            _bootReady = true;
            if (didExport)
            {
                Application.Quit();
                yield break;
            }
        }

        bool HasSongAudio(int musicId) =>
            _audioAvailable.Count > 0 ? _audioAvailable.Contains(musicId) : (_audio != null && _audio.HasAudio(musicId));

        void InitDefaultUnitHeads()
        {
            string[] iconic = { "0101", "0167", "0234", "0134", "0271" };
            for (int i = 0; i < 5; i++)
            {
                if (i == 0 && _idolAt >= 0 && _idolAt < _idols.Count)
                {
                    var list = _headsById[_idols[_idolAt]];
                    _unitHeads[0] = list[Mathf.Clamp(_costumeAt, 0, list.Count - 1)];
                    continue;
                }
                string pickId = _headsById.ContainsKey(iconic[i])
                    ? iconic[i]
                    : _idols[(Mathf.Max(0, _idolAt) + i * 7) % _idols.Count];
                _unitHeads[i] = _headsById[pickId][0];
            }
        }

        void ApplySongLineupToUnit(int songId)
        {
            var lineup = _bodyCatalog?.GetLiveLineup(songId);
            var used = new HashSet<string>(StringComparer.Ordinal);
            string[] fallback = { "0101", "0167", "0234", "0134", "0271", "0111", "0198", "0127" };

            for (int slot = 0; slot < 5; slot++)
            {
                string head = null;
                if (slot == 0 && !string.IsNullOrEmpty(_wantChara) && _idolAt >= 0 && _idolAt < _idols.Count)
                {
                    // Explicit CLI --chara / --costume selection overrides default center lineup
                    string curId = _idols[_idolAt];
                    var list = _headsById[curId];
                    head = list[Mathf.Clamp(_costumeAt, 0, list.Count - 1)];
                    used.Add(curId);
                }
                else if (lineup != null && slot < lineup.Length && !string.IsNullOrEmpty(lineup[slot].CharaId))
                {
                    string cid = lineup[slot].CharaId;
                    string did = lineup[slot].DressId;
                    if (_headsById.TryGetValue(cid, out var cHeads) && cHeads.Count > 0)
                    {
                        if (!string.IsNullOrEmpty(did))
                        {
                            head = cHeads.FirstOrDefault(h => h.Contains("_" + did)) ?? cHeads[0];
                        }
                        else if (slot == 0 && _idolAt >= 0 && _idolAt < _idols.Count && _idols[_idolAt] == cid)
                        {
                            // Preserve user's chosen costume when the idol is already selected and song dress is 0
                            head = cHeads[Mathf.Clamp(_costumeAt, 0, cHeads.Count - 1)];
                        }
                        else
                        {
                            head = cHeads[0];
                        }
                        used.Add(cid);
                    }
                }

                if (head == null)
                {
                    if (slot == 0 && _idolAt >= 0 && _idolAt < _idols.Count)
                    {
                        string curId = _idols[_idolAt];
                        var list = _headsById[curId];
                        head = list[Mathf.Clamp(_costumeAt, 0, list.Count - 1)];
                        used.Add(curId);
                    }
                    else
                    {
                        string chosenId = fallback.FirstOrDefault(fid => _headsById.ContainsKey(fid) && !used.Contains(fid));
                        if (chosenId == null)
                        {
                            for (int k = 0; k < _idols.Count; k++)
                            {
                                string cand = _idols[(Mathf.Max(0, _idolAt) + k * 5 + slot) % _idols.Count];
                                if (!used.Contains(cand)) { chosenId = cand; break; }
                            }
                        }
                        chosenId ??= _idols[slot % _idols.Count];
                        used.Add(chosenId);
                        head = _headsById[chosenId][0];
                    }
                }
                _unitHeads[slot] = head;
            }
        }

        StoryCatalog EnsureStoryCatalog()
        {
            if (_storyCatalog != null) return _storyCatalog;
            _storyCatalog = Safe(() => StoryCatalog.Load(
                _stories, _host, Path.Combine(ViewerPaths.Data, "master")), "story-catalog");
            RebuildStoryFilter();
            return _storyCatalog;
        }

        void RebuildStoryFilter()
        {
            if (_storyCatalog == null) return;
            _storyCatalog.Filter(_storyCat, _storySearch, _storyVoicedOnly, _filteredStories);
        }

        string StoryName(string want)
        {
            if (string.IsNullOrEmpty(want)) return _stories.FirstOrDefault();
            if (want.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal))
                return _stories.Contains(want) ? want : null;
            if (int.TryParse(want, out int id))
            {
                string exact = $"{CgssBundles.StoryScriptPrefix}{id:D7}{CgssBundles.Unity3dExt}";
                if (_stories.Contains(exact)) return exact;
            }
            return _stories.FirstOrDefault(s => s.IndexOf(want, StringComparison.Ordinal) >= 0);
        }

        bool LoadStory(string name)
        {
            try
            {
                var bundle = _host.Load(name);
                var text = bundle.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
                if (text == null) return false;

                var script = new StoryScript();
                if (!script.Parse(text.bytes)) return false;

                _story = script;
                _storyName = name;
                _storyAt = 0;
                _storyHistory.Clear();
                _status = $"{name}  ·  {script.Rows.Count} commands  ·  {script.Lines.Count} lines";
                return true;
            }
            catch (Exception e)
            {
                Debug.Log($"[story] {name}: {e.Message}");
                return false;
            }
        }

        void OpenStoryByBundle(string bundleName, int startLine = 0)
        {
            if (string.IsNullOrEmpty(bundleName)) return;
            if (LoadStory(bundleName))
                EnterStory(startLine);
        }

        void EnterStory(int startLine = 0)
        {
            EnsureStoryCatalog();
            if (_story == null && _stories.Count > 0)
            {
                string first = _filteredStories.Count > 0 ? _filteredStories[0].BundleName : _stories[0];
                LoadStory(first);
            }
            if (_story == null) return;

            CloseOverlays();
            if (_live?.Current != null)
            {
                _live.Pause();
                _audio?.Stop();
            }

            _storyMode = true;
            _comicMode = false;
            _storyLogOpen = false;
            _storyAuto = false;
            _storyAutoWait = 0f;
            _storyHistory.Clear();

            int storyId = StoryId(_storyName);
            _storyAudio?.LoadStory(storyId, _story.VoiceBankId);
            EnsureStoryVisuals()?.SetStory(storyId, _story);

            ShowStoryLine(startLine, pushHistory: true);
        }

        void ExitStory()
        {
            _storyMode = false;
            _storyLogOpen = false;
            _storyAuto = false;
            _storyAudio?.Stop();
            RefreshStatus();
        }

        void ShowStoryLine(int at, bool pushHistory = true)
        {
            if (_story == null || _story.Lines.Count == 0) return;
            _storyAt = Mathf.Clamp(at, 0, _story.Lines.Count - 1);
            _storyAutoWait = 0f;

            if (pushHistory && (_storyHistory.Count == 0 || _storyHistory[_storyHistory.Count - 1] != _storyAt))
                _storyHistory.Add(_storyAt);

            StoryScript.Line line = _story.Lines[_storyAt];
            _storyVisuals?.SetLine(line);
            _storyAudio?.PlayLine(line);
            RefreshStoryStatus();
        }

        void AdvanceStoryLine()
        {
            if (_story == null || _story.Lines.Count == 0) return;
            StoryScript.Line cur = _story.Lines[_storyAt];

            if (cur.Choices != null && cur.Choices.Count > 0)
                return;

            if (!string.IsNullOrEmpty(cur.JumpTargetLabel) &&
                _story.LabelToLine.TryGetValue(cur.JumpTargetLabel, out int jumpIdx))
            {
                if (jumpIdx >= 0 && jumpIdx < _story.Lines.Count)
                {
                    ShowStoryLine(jumpIdx, pushHistory: true);
                    return;
                }
                _storyAuto = false;
                return;
            }

            if (_storyAt + 1 < _story.Lines.Count)
                ShowStoryLine(_storyAt + 1, pushHistory: true);
            else
                _storyAuto = false;
        }

        void SelectStoryChoice(StoryScript.ChoiceOption choice)
        {
            if (_story == null || _story.Lines.Count == 0) return;
            if (choice != null && !string.IsNullOrEmpty(choice.TargetLabel) &&
                _story.LabelToLine.TryGetValue(choice.TargetLabel, out int jumpIdx) &&
                jumpIdx >= 0 && jumpIdx < _story.Lines.Count)
            {
                ShowStoryLine(jumpIdx, pushHistory: true);
                return;
            }
            if (_storyAt + 1 < _story.Lines.Count)
                ShowStoryLine(_storyAt + 1, pushHistory: true);
        }

        void PreviousStoryLine()
        {
            if (_story == null || _story.Lines.Count == 0) return;
            if (_storyHistory.Count >= 2)
            {
                _storyHistory.RemoveAt(_storyHistory.Count - 1);
                ShowStoryLine(_storyHistory[_storyHistory.Count - 1], pushHistory: false);
                return;
            }
            if (_storyAt > 0)
                ShowStoryLine(_storyAt - 1, pushHistory: false);
        }

        void RefreshStoryStatus()
        {
            if (_story == null) return;
            int id = StoryId(_storyName);
            var entry = _storyCatalog?.FindById(id);
            string title = entry != null
                ? $"[{entry.CategoryTag}] {entry.DisplayTitle}"
                : (!string.IsNullOrEmpty(_story.Title) ? _story.Title : _storyName);
            string voiceInfo = _storyAudio != null && _storyAudio.HasVoiceBank
                ? $"{_storyAudio.VoiceCueCount} voices"
                : "text only";
            _status = $"Story  ·  {title}  ·  {_storyAt + 1}/{_story.Lines.Count}  ·  {voiceInfo}";
        }

        static int StoryId(string name)
        {
            string prefix = CgssBundles.StoryScriptPrefix;
            if (name == null || !name.StartsWith(prefix, StringComparison.Ordinal)) return 0;
            int end = name.LastIndexOf('.');
            if (end < 0) end = name.Length;
            return int.TryParse(name.Substring(prefix.Length, end - prefix.Length), out int id) ? id : 0;
        }

        void ClearUnitFollowers()
        {
            for (int i = 0; i < _unitBuilders.Length; i++)
            {
                if (_unitBuilders[i] != null)
                {
                    RemoveGuest(i + 1);
                    _unitBuilders[i].Dispose();
                    _unitBuilders[i] = null;
                }
            }
        }

        public void StopLiveMv()
        {
            _liveEffects?.Detach();
            _live?.Stop();
            _live?.ClearStage();
            _audio?.Stop();
            ClearUnitFollowers();

            if (_builder?.Root != null)
            {
                _builder.SetCharaColor(Color.white);
                _builder.SetCheekEnabled(false);
                _builder.Root.transform.SetParent(null, false);
                _builder.Root.transform.position = Vector3.zero;
                _builder.Root.transform.rotation = Quaternion.identity;
            }

            _livePost?.ResetState();
            ApplySceneSettings();
            _cam.fieldOfView = _freeFov;
            _liveCam = false;
            ApplyFace(_face);
            Frame();
            PlaceCamera();
            RefreshStatus();
        }

        void StartSong(int songId, bool keepPlayback = false)
        {
            if (_live == null) return;

            var song = _live.Songs.FirstOrDefault(s => s.Id == songId);
            if (song == null)
            {
                Debug.Log($"[live] no song {songId}");
                return;
            }

            // Captured before Stop() clears Current: re-starting the same song (unit toggle,
            // slot re-cast, costume change) must keep the user's Solo / 5-Idol choice.
            bool songChanged = _live.Current == null || _live.Current.Id != song.Id;
            float resumeTime = keepPlayback && !songChanged ? _live.Time : 0f;
            bool resumePlaying = !keepPlayback || songChanged || _live.Playing;

            _liveEffects?.Detach();
            _live.Stop();
            ClearUnitFollowers();

            var lineup = _bodyCatalog?.GetLiveLineup(song.Id);
            if (songChanged && _forceUnit.HasValue)
            {
                _unitMode = _forceUnit.Value;
            }
            else if (songChanged && _autoCast)
            {
                // Solo MVs (one motion, one-idol lineup, e.g. Song 203 Step!) default to
                // Solo Idol; everything else to the 5-Idol unit. The button still toggles.
                bool soloMv = song.CharaMotionNum <= 1 && lineup != null && lineup.Length == 1;
                _unitMode = !soloMv;
            }

            if (_autoCast)
                ApplySongLineupToUnit(song.Id);

            // Ensure Center dancer matches _unitHeads[0] (or current _builder)
            string wantedCenter = !string.IsNullOrEmpty(_unitHeads[0])
                ? _unitHeads[0]
                : (_idolAt >= 0 ? _headsById[_idols[_idolAt]][_costumeAt] : null);

            if (_builder?.Body == null || (!string.IsNullOrEmpty(wantedCenter) &&
                _autoCast && !CurrentBuilderMatches(wantedCenter)))
            {
                BodyCatalog.ParseHeadName(wantedCenter, out string cid, out string did);
                int idx = cid != null ? _idols.IndexOf(cid) : -1;
                if (idx >= 0) LoadIdol(idx, 0, did);
            }

            if (_builder?.Body == null)
            {
                _status = "live: no character body available";
                Debug.LogWarning("[live] no body to dance");
                return;
            }

            var bodies = new List<GameObject>(5) { _builder.Body };
            var metrics = new List<CuttTimeline.DancerMetrics>(5) { _builder.DancerMetrics };
            if (_unitMode)
            {
                // 5-Idol Unit always fills the five slots shown in the panel, except
                // auto-cast songs whose official lineup has 2..4 idols.
                int maxSlots = (_autoCast && lineup != null && lineup.Length > 1 && lineup.Length < 5)
                    ? lineup.Length
                    : 5;

                for (int slot = 1; slot < maxSlots; slot++)
                {
                    string followerHead = _unitHeads[slot];
                    if (string.IsNullOrEmpty(followerHead))
                    {
                        bodies.Add(null);
                        metrics.Add(default);
                        continue;
                    }
                    var fb = new CharacterBuilder(_index, _host, _bodyCatalog);
                    if (fb.Build(followerHead) && fb.Body != null)
                    {
                        AttachGuest(slot, fb);
                        fb.Face?.ApplyPreset("smile");
                        _unitBuilders[slot - 1] = fb;
                        bodies.Add(fb.Body);
                        metrics.Add(fb.DancerMetrics);
                    }
                    else
                    {
                        fb.Dispose();
                        bodies.Add(null);
                        metrics.Add(default);
                    }
                }
            }

            // Cutt selects worksheets using the actual cast, not the suggested lineup.
            _live.LoadStage(song, metrics);
            if (!_live.PlayFormation(song, bodies, metrics))
            {
                _status = "live: " + (_live.Error ?? "failed to start motion");
                Debug.LogWarning($"[live] {_live.Error}");
                return;
            }

            _songAt = -1;
            for (int i = 0; i < _live.Songs.Count; i++)
                if (_live.Songs[i].Id == song.Id) { _songAt = i; break; }

            if (_liveEffects != null && _live.StageRoot != null)
                _liveEffects.Attach(_live.StageRoot, song.Id, song.MusicId, _live.Timeline, _live.StageInfo);

            SyncLiveCharaLighting();

            if (_audioPlayback != null) StopCoroutine(_audioPlayback);
            _audioPlayback = StartCoroutine(_audio.Play(song.MusicId));

            // Engage the authentic 60fps Cutt director camera automatically!
            _liveCam = _live.HasDirectorCamera;
            if (!_liveCam)
            {
                _cam.fieldOfView = 32f;
                _pivot = new Vector3(0f, 1.05f, -0.4f);
                _yaw = 180f;
                _pitch = 6f;
                _distance = (_unitMode && _live.ActiveDancerCount > 1) ? 6.2f : 3.6f;
                PlaceCamera();
            }
            TickLiveFaces(0f);
            SyncLiveFrameVisuals(0f);

            if (resumeTime > 0f)
            {
                _live.Seek(resumeTime);
                if (!resumePlaying) _live.Pause();
                _liveEffects?.Tick(resumeTime, resumePlaying);
                TickLiveFaces(resumeTime);
                SyncLiveFrameVisuals(resumeTime);
            }
            else if (keepPlayback && !resumePlaying)
            {
                _live.Pause();
                _liveEffects?.Tick(0f, false);
                TickLiveFaces(0f);
                SyncLiveFrameVisuals(0f);
            }

            RefreshStatus();
            Debug.Log($"[live] {song.Id} {song.Motion} {_live.Length:F2}s " +
                      $"dancers={_live.ActiveDancerCount} stage={_live.HasStage} cuttCam={_live.HasDirectorCamera}");
        }

        bool CurrentBuilderMatches(string headName)
        {
            if (_builder == null || string.IsNullOrEmpty(headName)) return false;
            BodyCatalog.ParseHeadName(headName, out string cid, out string did);
            return _builder.CharaId == cid && _builder.DressId == did;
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
                    case "--shot-gui": _shotGui = Next(args, ref i); break;
                    case "--chara": _wantChara = Next(args, ref i); break;
                    case "--costume": _wantCostume = Next(args, ref i); break;
                    case "--face": _wantFace = Next(args, ref i); break;
                    case "--faces": _facesDir = Next(args, ref i); break;
                    case "--acc": _wantAcc = Next(args, ref i); break;
                    case "--accs": _accsDir = Next(args, ref i); break;
                    case "--headshot": _wantHeadShot = true; break;
                    case "--pitch":
                        if (float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float pt)) _wantPitch = pt;
                        break;
                    case "--yaw":
                        if (float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float yw)) _wantYaw = yw;
                        break;
                    case "--dist":
                        if (float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float ds) && ds > 0.05f) _wantDist = ds;
                        break;
                    case "--song": _wantSong = Next(args, ref i); break;
                    case "--unit": _forceUnit = Next(args, ref i) != "0"; break;
                    case "--switch-song": _switchSong = Next(args, ref i); break;
                    case "--wait":
                        if (float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float wt) && wt > 0f)
                            _captureWait = wt;
                        break;
                    case "--seek":
                        if (float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float sk))
                            _wantSeek = sk;
                        break;
                    case "--multi-seek": _multiSeekSpec = Next(args, ref i); break;
                    case "--lives": _livesDir = Next(args, ref i); break;
                    case "--songs": _wantSongs = true; break;
                    case "--jukebox": _jukebox = true; break;
                    case "--comic": _wantComic = Next(args, ref i); break;
                    case "--comics": _comicsDir = Next(args, ref i); break;
                    case "--story": _wantStory = Next(args, ref i); break;
                    case "--story-line": _wantStoryLine = Int(Next(args, ref i)); break;
                    case "--story-hide-browser": _wantStoryHideBrowser = true; break;
                    case "--stories": _wantStories = true; break;
                    case "--cards": _wantCards = true; break;
                    case "--card": _wantCards = true; _wantCardAt = Int(Next(args, ref i)); break;
                    case "--sprites": _wantSprites = true; break;
                    case "--sprite": _wantSprites = true; _wantSprite = Next(args, ref i); break;
                    case "--room": _wantRoom = true; _wantRoomAt = Int(Next(args, ref i)); break;
                    case "--uv": _wantUv = Next(args, ref i); break;
                    case "--hide-ui": _wantHideUi = true; break;
                    case "--export-glb": _exportGlbDir = Next(args, ref i); break;
                    case "--export-gltf": _exportGltfDir = Next(args, ref i); break;
                    case "--export-fbx": _exportFbxDir = Next(args, ref i); break;
                    case "--export-obj": _exportObjDir = Next(args, ref i); break;
                    case "--record": _recordPath = Next(args, ref i); break;
                    case "--record-secs":
                        if (float.TryParse(Next(args, ref i), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float rs) && rs > 0.1f)
                            _recordSecs = rs;
                        break;
                    case "--record-fps":
                        if (int.TryParse(Next(args, ref i), out int rfps) && rfps >= 10 && rfps <= 120)
                            _recordCliFps = rfps;
                        break;
                    case "--record-res":
                        ParseResArg(Next(args, ref i));
                        break;
                    case "--record-realtime":
                        _recordCliRealtime = true;
                        break;
                    case "--bench": _benchOut = Next(args, ref i); break;
                }
            }
        }

        static string Next(string[] args, ref int i) => i + 1 >= args.Length ? null : args[++i];
        static int Int(string value) => int.TryParse(value, out int parsed) ? parsed : 0;

        void ParseResArg(string spec)
        {
            if (string.IsNullOrEmpty(spec)) return;
            var parts = spec.ToLowerInvariant().Split('x');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h) &&
                w >= 160 && h >= 120)
            {
                _recordCliW = w;
                _recordCliH = h;
            }
        }

        static T Safe<T>(Func<T> make, string label) where T : class
        {
            try { return make(); }
            catch (Exception e)
            {
                Debug.LogWarning($"[{label}] unavailable: {e.Message}");
                return null;
            }
        }

        void BuildCatalog()
        {
            var headMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var accSet = new HashSet<string>(StringComparer.Ordinal);

            foreach (var name in _index.Names)
            {
                if (!_index.TryGet(name, out var info) || !info.Present) continue;

                if (name.StartsWith(CgssBundles.CharaHeadPrefix, StringComparison.Ordinal) &&
                    name.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal))
                {
                    if (name.Contains("_flare") || name.Contains("_sub")) continue;
                    string stem = name.Substring(0, name.Length - CgssBundles.Unity3dExt.Length);
                    bool isHq = stem.EndsWith("_hq", StringComparison.Ordinal);
                    if (isHq) stem = stem.Substring(0, stem.Length - 3);

                    var parts = stem.Split('_');
                    if (parts.Length != 5 ||
                        parts[3].Length != 4 || !parts[3].All(char.IsDigit) ||
                        parts[4].Length < 4 || !parts[4].All(char.IsDigit)) continue;

                    string id = parts[3];
                    string dress = parts[4];
                    if (!headMap.TryGetValue(id, out var byDress))
                        headMap[id] = byDress = new Dictionary<string, string>(StringComparer.Ordinal);

                    // Prefer Rich (_hq) head bundle per (chara, dress) so mesh UVs & HQ textures match
                    if (!byDress.TryGetValue(dress, out string existing) || (isHq && !existing.Contains("_hq")))
                        byDress[dress] = name;
                }
                else if (name.StartsWith(CgssBundles.BodyMeshPrefix, StringComparison.Ordinal) &&
                         name.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal))
                {
                    if (name.Contains("_flare") || ModelVariant.IsChibi(name)) continue;
                    string id = BodyIdOf(name);
                    if (id == null) continue;
                    if (!_bodies.TryGetValue(id, out var best) || string.CompareOrdinal(name, best) < 0)
                        _bodies[id] = name;
                }
                else if (name.StartsWith(CgssBundles.AccessoryMeshPrefix, StringComparison.Ordinal) &&
                         name.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal))
                {
                    if (name.Contains("_flare") || name.Contains("_sub")) continue;
                    int pLen = CgssBundles.AccessoryMeshPrefix.Length;
                    string id = name.Substring(pLen, name.Length - pLen - CgssBundles.Unity3dExt.Length);
                    if (id.EndsWith("_hq", StringComparison.Ordinal))
                        id = id.Substring(0, id.Length - 3);
                    if (id.Length == 0 || !id.All(char.IsDigit)) continue;
                    accSet.Add(id);
                }
                else if (name.StartsWith(CgssBundles.ComicPrefix, StringComparison.Ordinal) &&
                         name.EndsWith("_m.unity3d", StringComparison.Ordinal))
                {
                    _comics.Add(name);
                }
                else if (name.StartsWith(CgssBundles.StoryScriptPrefix, StringComparison.Ordinal) &&
                         name.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal))
                {
                    int pLen = CgssBundles.StoryScriptPrefix.Length;
                    string id = name.Substring(pLen, name.Length - pLen - CgssBundles.Unity3dExt.Length);
                    if (id.Length > 0 && id.All(char.IsDigit)) _stories.Add(name);
                }
            }

            foreach (var kv in headMap)
            {
                var sorted = kv.Value.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList();
                _headsById[kv.Key] = sorted;
            }

            _idols.AddRange(_headsById.Keys.OrderBy(k => k, StringComparer.Ordinal));
            _accessories.AddRange(accSet.OrderBy(k => k, StringComparer.Ordinal));
            _comics.Sort(StringComparer.Ordinal);
            _stories.Sort(StringComparer.Ordinal);
        }

        static string BodyIdOf(string bodyName)
        {
            int start = CgssBundles.BodyMeshPrefix.Length;
            string stem = bodyName.EndsWith(CgssBundles.Unity3dExt, StringComparison.Ordinal)
                ? bodyName.Substring(start, bodyName.Length - start - CgssBundles.Unity3dExt.Length)
                : bodyName.Substring(start);
            int sep = stem.IndexOf('_');
            return sep > 0 ? stem.Substring(0, sep) : (stem.Length > 0 ? stem : null);
        }

        void RebuildIdolFilter()
        {
            _filteredIdols.Clear();
            string q = (_idolSearch ?? "").Trim();
            for (int i = 0; i < _idols.Count; i++)
            {
                string id = _idols[i];
                if (q.Length > 0)
                {
                    string nm = _labels?.IdolName(id) ?? "";
                    if (id.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        nm.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                _filteredIdols.Add(i);
            }
        }

        void RebuildSongFilter()
        {
            _filteredSongs.Clear();
            if (_live == null) return;
            string q = (_songSearch ?? "").Trim();
            for (int i = 0; i < _live.Songs.Count; i++)
            {
                var s = _live.Songs[i];
                if (_audioOnlySongs && !HasSongAudio(s.MusicId))
                    continue;
                if (q.Length > 0)
                {
                    string title = _labels?.SongName(s.MusicId) ?? "";
                    string idStr = s.Id.ToString();
                    if (title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        s.Cutt.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                        idStr.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                _filteredSongs.Add(i);
            }
        }

        void LoadIdol(int at, int costume, string costumeHint = null)
        {
            if (_idols.Count == 0) return;
            _idolAt = (at % _idols.Count + _idols.Count) % _idols.Count;

            var costumes = _headsById[_idols[_idolAt]];
            if (!string.IsNullOrEmpty(costumeHint))
            {
                int found = costumes.FindIndex(c =>
                {
                    BodyCatalog.ParseHeadName(c, out _, out string did);
                    return !string.IsNullOrEmpty(did)
                        ? string.Equals(did, costumeHint, StringComparison.OrdinalIgnoreCase)
                        : c.Contains("_" + costumeHint);
                });
                if (found >= 0) costume = found;
            }
            _costumeAt = (costume % costumes.Count + costumes.Count) % costumes.Count;

            string headName = costumes[_costumeAt];
            _unitHeads[0] = headName;
            Load(headName);
        }

        void Load(string headName)
        {
            _status = "loading " + headName;
            var activeSong = _live?.Current;
            bool wasAutoCast = _autoCast;
            UnloadPrimaryOnly();

            _builder = new CharacterBuilder(_index, _host, _bodyCatalog);
            if (!_builder.Build(headName))
            {
                _status = headName + ": " + (_builder.Error ?? "failed");
                _builder.Dispose();
                _builder = null;
                return;
            }

            _builder.Root.transform.position = Vector3.zero;
            AttachGuest(0, _builder);
            ApplyFace(_face);
            if (_accAt >= 0) ApplyAccessory(_accAt, _attachBone);

            if (activeSong != null && _builder.Body != null)
            {
                _autoCast = false;
                _unitHeads[0] = headName;
                StartSong(activeSong.Id);
                _autoCast = wasAutoCast;
            }
            else
            {
                _cam.fieldOfView = _freeFov;
                Frame();
                PlaceCamera();
                RefreshStatus();
            }
            Debug.Log("[viewer] " + _status);
        }

        void RefreshStatus()
        {
            if (_live?.Current != null)
            {
                var s = _live.Current;
                string title = _labels?.SongName(s.MusicId) ?? s.Cutt;
                _status = $"Live MV  ·  #{s.Id} {title}  ·  {_live.ActiveDancerCount}-Idol Stage  ·  " +
                          (_liveCam ? "Director Cam" : "Free Orbit Cam");
                return;
            }
            if (_builder != null)
            {
                string idolName = _labels?.IdolName(_builder.CharaId);
                _status = (idolName != null ? idolName + "  ·  " : "") +
                          $"ID {_builder.CharaId}  ·  Dress {_builder.DressId}  ·  " +
                          (_builder.BodyName != null ? "Full Body" : "Head Only");
            }
        }

        void LoadComic(int at)
        {
            if (_comics.Count == 0) return;

            _comicAt = (at % _comics.Count + _comics.Count) % _comics.Count;
            StopLiveMv();
            UnloadPrimaryOnly();

            string name = _comics[_comicAt];
            _comicTex = _host.Textures(name).FirstOrDefault();
            _status = $"4-Koma Comic  ·  {name}  [{_comicAt + 1}/{_comics.Count}]";
        }

        void ExitComic()
        {
            _comicMode = false;
            _comicTex = null;
            if (_builder == null && _idols.Count > 0)
                LoadIdol(_idolAt < 0 ? 0 : _idolAt, _costumeAt);
            else
                RefreshStatus();
        }

        IEnumerator CaptureComics()
        {
            yield return new WaitForSeconds(0.5f);
            if (_comics.Count == 0) { Application.Quit(); yield break; }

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
            Application.Quit();
        }

        void ApplyAccessory(int at, string bone = null)
        {
            if (_builder == null || _accessories.Count == 0) return;
            if (at < 0) at += _accessories.Count;
            _accAt = at % _accessories.Count;

            ClearAccessory();
            string id = _accessories[_accAt];
            if (!_builder.AddAccessory(id, 0, bone ?? _attachBone))
            {
                _accAt = -1;
                return;
            }
            _attachBone = bone ?? _attachBone;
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
            int totalModes = bones.Count + 1; // index 0 = Auto (AccParam), 1..N = manual bones
            int curMode = _attachBone == null ? 0 : (_attachAt + 1);
            int nextMode = ((curMode + step) % totalModes + totalModes) % totalModes;
            if (nextMode == 0)
            {
                _attachAt = -1;
                _attachBone = null;
            }
            else
            {
                _attachAt = nextMode - 1;
                _attachBone = bones[_attachAt];
            }
            if (_accAt >= 0) ApplyAccessory(_accAt, _attachBone);
        }

        void ApplyFace(string name)
        {
            if (_builder?.Face == null) return;
            if (_builder.Face.ApplyPreset(name)) _face = name;
        }

        void CycleFace(int step)
        {
            var presets = FaceSet.Presets;
            int at = Array.FindIndex(presets, p => p.Name == _face);
            int next = ((at < 0 ? 0 : at) + step) % presets.Length;
            if (next < 0) next += presets.Length;
            ApplyFace(presets[next].Name);
        }

        void FaceCloseUp()
        {
            if (_builder?.Root == null) return;
            var eyes = _builder.Root.GetComponentsInChildren<Transform>(true)
                .Where(t => t.name == CgssSkeleton.EyeBones[0] || t.name == CgssSkeleton.EyeBones[1]).ToArray();
            if (eyes.Length != 2) return;

            _liveCam = false;
            _pivot = (eyes[0].position + eyes[1].position) * 0.5f + Vector3.down * 0.02f;
            _distance = 0.52f;
            _pitch = 4f;
            _yaw = 180f;
            PlaceCamera();
        }

        void HeadShot()
        {
            if (_builder?.Root == null) return;
            var attach = _builder.Root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == CgssSkeleton.DefaultAttachBone);
            var head = _builder.Root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == CgssSkeleton.HeadBone && t.parent != null && t.parent.name == CgssSkeleton.NeckBone);

            _liveCam = false;
            _pivot = attach != null ? attach.position
                : head != null ? head.position + Vector3.up * 0.15f
                : _builder.Root.transform.position + Vector3.up * 1.4f;
            _distance = 0.95f;
            _pitch = 6f;
            _yaw = 180f;
            PlaceCamera();
        }

        IEnumerator CaptureAccessories()
        {
            yield return new WaitForSeconds(0.6f);
            if (_builder?.Root == null) { Application.Quit(); yield break; }

            Directory.CreateDirectory(_accsDir);
            HeadShot();
            yield return null;

            for (int i = 0; i < _accessories.Count; i++)
            {
                ApplyAccessory(i);
                if (_accAt < 0) continue;
                yield return null;
                yield return null;
                SavePng(Path.Combine(_accsDir, "acc" + _accessories[i] + ".png"));
            }
            ClearAccessory();
            Application.Quit();
        }

        IEnumerator CaptureLive()
        {
            yield return new WaitForSeconds(0.6f);
            if (_builder?.Body == null) { Application.Quit(); yield break; }

            if (_live.Current == null)
            {
                if (_live.Songs.Count == 0) { Application.Quit(); yield break; }
                StartSong(_live.Songs[0].Id);
            }
            if (_live.Current == null) { Application.Quit(); yield break; }

            Directory.CreateDirectory(_livesDir);
            const int steps = 8;
            float length = _live.Length;
            _live.Pause();
            for (int i = 0; i < steps; i++)
            {
                float t = length * i / steps;
                _live.Seek(t);
                _liveEffects?.Tick(t, true);
                TickLiveFaces(t);
                yield return null;
                SyncLiveFrameVisuals(t);
                yield return null;
                SavePng(Path.Combine(_livesDir, $"t{i:00}.png"));
            }
            Application.Quit();
        }

        IEnumerator CaptureMultiSeek()
        {
            yield return new WaitForSeconds(0.35f);
            if (_live?.Current == null)
            {
                Application.Quit();
                yield break;
            }

            _live.Pause();
            var entries = _multiSeekSpec.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < entries.Length; i++)
            {
                int eq = entries[i].IndexOf('=');
                if (eq <= 0 || eq >= entries[i].Length - 1) continue;
                string tStr = entries[i].Substring(0, eq).Trim();
                string outPath = entries[i].Substring(eq + 1).Trim();
                if (!float.TryParse(tStr, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float t))
                    continue;

                _live.Seek(t);
                _liveEffects?.Tick(t, true);
                TickLiveFaces(t);
                SyncLiveFrameVisuals(t);
                yield return null;
                SyncLiveFrameVisuals(t);
                bool ok = SavePng(outPath);
                Debug.Log($"[multi-seek] t={t:F3}s {(ok ? "wrote" : "FAILED")} {outPath}");
            }
            Application.Quit();
        }

        bool SavePng(string path, int width = 1280, int height = 720)
        {
            var fmt = _cam.allowHDR ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.ARGB32;
            var rt = RenderTexture.GetTemporary(width, height, 24, fmt);
            var previous = _cam.targetTexture;
            try
            {
                _cam.targetTexture = rt;
                _cam.Render();
                return TextureExport.Save(rt, path);
            }
            finally
            {
                _cam.targetTexture = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        IEnumerator CaptureFaces()
        {
            yield return new WaitForSeconds(0.6f);
            var face = _builder?.Face;
            if (face == null) { Application.Quit(); yield break; }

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

                yield return null;
                yield return null;
                SavePng(Path.Combine(_facesDir, shot + ".png"));
            }
            Application.Quit();
        }

        void UnloadPrimaryOnly()
        {
            RemoveGuest(0);
            if (_builder != null)
            {
                _builder.Dispose();
                _builder = null;
            }
        }

        void OnDestroy()
        {
            _recorder?.Dispose();
            _recorder = null;
            ReleaseModelPortraits();
            ClearUnitFollowers();
            UnloadPrimaryOnly();
            _liveEffects?.Dispose();
            _live?.Dispose();
            _storyAudio?.Dispose();
            _storyVisuals?.Dispose();
            _cards?.Dispose();
            _sprites?.Dispose();
            _room?.Dispose();
            _browser?.Dispose();
        }

        void Frame()
        {
            if (_builder?.Root == null) return;
            var bounds = CharacterBuilder.WorldBounds(_builder.Root);
            _pivot = bounds.center;
            float radius = Mathf.Max(bounds.extents.magnitude, 0.05f);
            float halfFov = _cam.fieldOfView * 0.5f * Mathf.Deg2Rad;
            _fit = radius / Mathf.Sin(halfFov) * 1.06f;
            _distance = _fit;
            _yaw = 180f;
            _pitch = 5f;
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

        void ToggleFullscreen()
        {
            if (Screen.fullScreen)
            {
                Screen.SetResolution(1440, 860, FullScreenMode.Windowed);
            }
            else
            {
                var res = Screen.currentResolution;
                Screen.SetResolution(res.width, res.height, FullScreenMode.FullScreenWindow);
            }
        }

        void Update()
        {
            if (!_bootReady || _index == null) return;

            if (Input.GetKeyDown(KeyCode.F11) ||
                ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && Input.GetKeyDown(KeyCode.Return)))
            {
                ToggleFullscreen();
            }

            // Fullscreen overlays handle their own Esc -> Visible = false
            if (_cards != null && _cards.Visible) { _cards.Tick(); return; }
            if (_sprites != null && _sprites.Visible) { _sprites.Tick(); return; }
            if (_room != null && _room.Visible) { _room.Tick(); return; }
            if (_browser != null && _browser.Visible) { _browser.Tick(); return; }

            // Story reader & browser: Esc closes log or returns to 3D viewport (NEVER quits!)
            if (_storyMode)
            {
                bool typingStory = GUIUtility.keyboardControl != 0;
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (_hideUi) SetHideUi(false);
                    else if (_storyLogOpen) _storyLogOpen = false;
                    else if (typingStory) GUIUtility.keyboardControl = 0;
                    else ExitStory();
                    return;
                }

                if (!typingStory && _story != null)
                {
                    if (Input.GetKeyDown(KeyCode.H))
                    {
                        SetHideUi(!_hideUi);
                        return;
                    }
                    if (_storyLogOpen)
                    {
                        if (Input.GetKeyDown(KeyCode.L)) _storyLogOpen = false;
                        return;
                    }

                    if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.Return))
                        AdvanceStoryLine();
                    if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.Backspace))
                        PreviousStoryLine();
                    if (Input.GetKeyDown(KeyCode.R))
                        _storyAudio?.ReplayVoice();
                    if (Input.GetKeyDown(KeyCode.A))
                    {
                        _storyAuto = !_storyAuto;
                        _storyAutoWait = 0f;
                    }
                    if (Input.GetKeyDown(KeyCode.L))
                        _storyLogOpen = true;
                    if (Input.GetKeyDown(KeyCode.B))
                        _storyVisuals?.CycleBackdrop(1);
                    if (Input.GetKeyDown(KeyCode.M) && _storyAudio != null)
                        _storyAudio.Muted = !_storyAudio.Muted;
                    if (Input.GetKeyDown(KeyCode.Tab))
                        _storyBrowserOpen = !_storyBrowserOpen;
                }

                if (_storyAuto && !_storyLogOpen && _story != null && _storyAt < _story.Lines.Count)
                {
                    var curLine = _story.Lines[_storyAt];
                    bool waitingChoice = curLine.Choices != null && curLine.Choices.Count > 0;
                    bool voiceBusy = _storyAudio != null && _storyAudio.IsVoicePlaying;
                    if (!waitingChoice && !voiceBusy)
                    {
                        _storyAutoWait += Time.deltaTime;
                        if (_storyAutoWait >= 1.25f)
                        {
                            _storyAutoWait = 0f;
                            AdvanceStoryLine();
                        }
                    }
                }
                return;
            }

            // Comic panel mode: Esc returns to 3D viewport (NEVER quits the app!)
            if (_comicMode)
            {
                if (Input.GetKeyDown(KeyCode.RightArrow)) LoadComic(_comicAt + 1);
                if (Input.GetKeyDown(KeyCode.LeftArrow)) LoadComic(_comicAt - 1);
                if (Input.GetKeyDown(KeyCode.M) || Input.GetKeyDown(KeyCode.Escape))
                    ExitComic();
                return;
            }

            // Hierarchical Esc in main 3D / Live MV workspace:
            // 1. Close Game Data modal or open unit-slot picker if open
            // 2. Toggle UI visibility for clean full-viewport viewing (never quits!)
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (_gameDataModalOpen) _gameDataModalOpen = false;
                else if (_editingUnitSlot >= 0) _editingUnitSlot = -1;
                else SetHideUi(!_hideUi);
            }
            if (Input.GetKeyDown(KeyCode.Tab))
                SetHideUi(!_hideUi);
            if (Input.GetKeyDown(KeyCode.F9))
                ToggleRecording();

            bool overUi = !_hideUi && UiTheme.IsPointerOverUi();

            if (!overUi && (Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2)))
            {
                _dragging = true;
                _dragFrom = Input.mousePosition;
                if (_liveCam)
                {
                    // Initialize free orbit pivot/angles from current camera pose for smooth handoff
                    _liveCam = false;
                    _pivot = _live?.Current != null ? new Vector3(0f, 1.15f, -0.3f) : _pivot;
                    Vector3 offset = _cam.transform.position - _pivot;
                    _distance = Mathf.Clamp(offset.magnitude, 0.4f, 25f);
                    Vector3 euler = _cam.transform.eulerAngles;
                    _yaw = euler.y;
                    _pitch = euler.x > 180f ? euler.x - 360f : euler.x;
                    _cam.fieldOfView = _freeFov;
                    RefreshStatus();
                }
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
                    _yaw += delta.x * 0.38f;
                    _pitch = Mathf.Clamp(_pitch - delta.y * 0.38f, -85f, 85f);
                }
                PlaceCamera();
            }

            float wheel = Input.mouseScrollDelta.y;
            if (!overUi && Mathf.Abs(wheel) > 0.01f)
            {
                float maxDist = _live?.Current != null ? 24f : _fit * 4f;
                _distance = Mathf.Clamp(_distance * (1f - wheel * 0.12f), 0.35f, Mathf.Max(4f, maxDist));
                if (_liveCam)
                {
                    _liveCam = false;
                    _cam.fieldOfView = _freeFov;
                    RefreshStatus();
                }
                PlaceCamera();
            }

            // Keyboard shortcuts (guarded so typing in search fields doesn't trigger hotkeys)
            bool typing = GUIUtility.keyboardControl != 0;
            if (!typing)
            {
                if (Input.GetKeyDown(KeyCode.H)) SetHideUi(!_hideUi);
                if (Input.GetKeyDown(KeyCode.RightArrow)) LoadIdol(_idolAt + 1, 0);
                if (Input.GetKeyDown(KeyCode.LeftArrow)) LoadIdol(_idolAt - 1, 0);
                if (Input.GetKeyDown(KeyCode.UpArrow)) LoadIdol(_idolAt, _costumeAt + 1);
                if (Input.GetKeyDown(KeyCode.DownArrow)) LoadIdol(_idolAt, _costumeAt - 1);
                if (Input.GetKeyDown(KeyCode.R))
                {
                    _liveCam = false;
                    _cam.fieldOfView = _freeFov;
                    Frame();
                    PlaceCamera();
                }
                if (Input.GetKeyDown(KeyCode.F)) CycleFace(1);
                if (Input.GetKeyDown(KeyCode.G)) CycleFace(-1);
                if (Input.GetKeyDown(KeyCode.A)) CycleAccessory(1);
                if (Input.GetKeyDown(KeyCode.Z)) CycleAccessory(-1);
                if (Input.GetKeyDown(KeyCode.RightBracket)) CycleAttachBone(1);
                if (Input.GetKeyDown(KeyCode.LeftBracket)) CycleAttachBone(-1);
                if (Input.GetKeyDown(KeyCode.L))
                {
                    _leftTab = _leftTab == 1 ? 0 : 1;
                    _collapseLeft = false;
                }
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
            }

            if (_live?.Current != null)
            {
                _live.Tick(Time.deltaTime);
                if (!typing)
                {
                    if (Input.GetKeyDown(KeyCode.Space))
                    {
                        if (_live.Playing) _live.Pause();
                        else _live.Resume();
                    }
                    if (Input.GetKeyDown(KeyCode.Comma)) _live.Seek(_live.Time - 1f);
                    if (Input.GetKeyDown(KeyCode.Period)) _live.Seek(_live.Time + 1f);
                    if (Input.GetKeyDown(KeyCode.N)) CycleSong(1);
                    if (Input.GetKeyDown(KeyCode.B)) CycleSong(-1);
                    if (Input.GetKeyDown(KeyCode.C))
                    {
                        _liveCam = !_liveCam;
                        if (!_liveCam) _cam.fieldOfView = _freeFov;
                        RefreshStatus();
                    }
                }
                if (_live.Current == null) return;
                _liveEffects?.Tick(_live.Time, _live.Playing);
                _audio?.Sync(_live.Playing, _live.Time, _live.Speed);
                SyncLiveCharaLighting();
                TickLiveFaces(_live.Time);
            }
        }

        void LateUpdate()
        {
            if (!_bootReady) return;
            PollModelTasks();
            if (_live?.Current != null)
            {
                SyncLiveFrameVisuals(_live.Time);
            }
            else
            {
                if (_livePost != null && _livePost.Active) _livePost.ResetState();
                if (_cam != null)
                {
                    _cam.nearClipPlane = 0.03f;
                    _cam.farClipPlane = 250f;
                }
                PoseGuests(Time.time);
            }

            if (_cam != null)
                Shader.SetGlobalFloat("_CGSSCameraFov", _cam.fieldOfView);

            if (_recorder != null && _recorder.IsRecording && !_cliRecordingActive)
            {
                if (!_recorder.CaptureFrame() && !_recorder.IsRecording)
                {
                    if (_recordingFullMv && _live != null) _live.Loop = _recSavedLoop;
                    _recordingFullMv = false;
                    _status = $"Recording failed: {_recorder.LastError}";
                }
                else if (_recordingFullMv)
                {
                    if (_live?.Current == null || !_live.Playing ||
                        (_live.Length > 0.1f && _live.Time >= _live.Length - 0.02f))
                    {
                        StopRecording();
                    }
                }
            }
        }

        void SyncLiveFrameVisuals(float t)
        {
            if (_live == null || _cam == null) return;

            // 1. Evaluate Cutt director camera AFTER character bone animations are sampled
            if (_liveCam && _live.CameraPose(out Vector3 camPos, out Quaternion camRot, out float camFov, out float camNear, out float camFar))
            {
                // CGSS AlterUpdate_CameraFov: widen vertical FOV when viewport is narrower than 16:9.
                const float baseAspect = 16f / 9f;
                float aspect = _cam.pixelHeight > 0 ? (float)_cam.pixelWidth / _cam.pixelHeight : baseAspect;
                if (aspect > 0.1f && aspect < baseAspect)
                    camFov = Mathf.Clamp(camFov / (aspect / baseAspect), 0.1f, 179f);
                _cam.fieldOfView = camFov;
                _cam.nearClipPlane = Mathf.Clamp(camNear, 0.03f, 20f);
                _cam.farClipPlane = Mathf.Max(camFar, _cam.nearClipPlane + 0.01f);
                _cam.transform.SetPositionAndRotation(camPos, camRot);
            }
            else if (!_liveCam)
            {
                _cam.nearClipPlane = 0.03f;
                _cam.farClipPlane = 250f;
            }

            // 2. Match stadium backdrop to GlobalFog concert haze when distance fog is active
            if (RenderSettings.fog)
            {
                Color fc = RenderSettings.fogColor;
                _cam.backgroundColor = new Color(fc.r * 0.85f, fc.g * 0.85f, fc.b * 0.85f, 1f);
            }
            else
            {
                ApplySceneSettings();
            }

            // 3. Apply Cutt GlobalLight & per-slot CharaColor BEFORE posing guests so guest lighting stays in sync
            _live.ApplyGlobalCharaLight(_cam.transform.rotation);
            SyncLiveCharaLighting();
            if (_live.Timeline != null)
            {
                for (int slot = 0; slot < _liveFaces.Length; slot++)
                {
                    var face = (slot == 0 ? _builder : _unitBuilders[slot - 1])?.Face;
                    face?.ApplyGaze(_live.Timeline, slot, t, _live.DancerRoots, _cam.transform.position);
                }
            }
            PoseGuests(t);
            _live.UpdateBillboards(_cam.transform);
            _liveEffects?.UpdateDancerFloorEffects(t, _live.DancerRoots);

            // 5. Render Jumbotron MonitorCamera (dispID == 0) & planar floor mirror reflection
            _liveEffects?.UpdateMonitorCamera(
                t,
                _live.DancerRoots,
                _live.StageRoot != null ? _live.StageRoot.transform : null,
                _cam.backgroundColor);
            _live.UpdatePlanarMirror(_cam);

            // 6. Configure camera DoF (PostDofBloom_Rich) + FastBloom + PostFilm1 + PostFilm2 from Cutt timeline
            if (_livePost != null)
            {
                var tl = _live.Timeline;
                if (tl != null)
                {
                    _livePost.Active = true;
                    if (tl.EvaluatePostEffect(t, out CuttTimeline.PostEffectKey pe))
                    {
                        _livePost.BloomThreshold = pe.Threshold;
                        _livePost.BloomIntensity = Mathf.Max(0f, pe.Intensity);
                        _livePost.BloomWeight = pe.BloomWeight;
                        _livePost.DofEnabled = !pe.DisableDofBlur && pe.BlurSpread > 0.01f;
                        _livePost.DofFocalSize = pe.FocalSize;
                        _livePost.DofBlurSpread = pe.BlurSpread;
                        _livePost.DofForegroundSize = pe.DofForegroundSize;
                        _livePost.DofQuality = pe.DofQuality;
                        _livePost.DofUseFocalPoint = pe.UseFocalPoint;
                        _livePost.DofFocalPoint = pe.DofFocalPoint;
                        _livePost.DofFocusWorldPos = (pe.UseLookAt && tl.HasCamera)
                            ? tl.LastLookAt
                            : ResolveDofFocusPosition(pe.CharacterMask);
                    }
                    else
                    {
                        _livePost.BloomThreshold = 0.8f;
                        _livePost.BloomIntensity = 0f;
                        _livePost.BloomWeight = 0.2f;
                        _livePost.DofEnabled = false;
                    }
                    _livePost.Film1 = tl.EvaluatePostFilm(0, t, out var f1) ? f1 : default;
                    _livePost.Film2 = tl.EvaluatePostFilm(1, t, out var f2) ? f2 : default;
                    _livePost.Film3 = tl.EvaluatePostFilm(2, t, out var f3) ? f3 : default;
                    _livePost.Film4 = tl.EvaluatePostFilm(3, t, out var f4) ? f4 : default;
                    _livePost.ScreenFade = tl.EvaluateScreenFade(t);
                    _livePost.SetMovieSource(_liveEffects, t);
                    _livePost.UpdateCameras(_live, _liveCam ? t : -1f);
                    _livePost.SyncDepthTextureMode();
                }
                else
                {
                    _livePost.ResetState();
                }
            }
        }

        Vector3 ResolveDofFocusPosition(int charaMask)
        {
            var roots = _live?.DancerRoots;
            if (roots != null && roots.Count > 0)
            {
                int slot = 0;
                if (charaMask > 0)
                {
                    for (int i = 0; i < 5 && i < roots.Count; i++)
                    {
                        if ((charaMask & (1 << i)) != 0 && roots[i] != null && roots[i].gameObject.activeInHierarchy)
                        {
                            slot = i;
                            break;
                        }
                    }
                }
                Transform target = slot < roots.Count ? roots[slot] : roots[0];
                if (target != null)
                {
                    Transform chest = FindBoneQuick(target, "Chest") ?? FindBoneQuick(target, "Head") ?? FindBoneQuick(target, "Waist");
                    if (chest != null) return chest.position;
                    return target.position + Vector3.up * 1.15f;
                }
            }
            return _cam != null ? _cam.transform.position + _cam.transform.forward * 4f : Vector3.zero;
        }

        static Transform FindBoneQuick(Transform root, string boneName)
        {
            if (root == null) return null;
            if (string.Equals(root.name, boneName, StringComparison.OrdinalIgnoreCase)) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                var hit = FindBoneQuick(root.GetChild(i), boneName);
                if (hit != null) return hit;
            }
            return null;
        }

        void SyncLiveCharaLighting()
        {
            if (_live == null) return;
            _builder?.SetCharaColor(_live.EvaluateDancerTint(0));
            for (int i = 0; i < _unitBuilders.Length; i++)
                _unitBuilders[i]?.SetCharaColor(_live.EvaluateDancerTint(i + 1));
        }

        void TickLiveFaces(float t)
        {
            var tl = _live?.Timeline;
            for (int slot = 0; slot < _liveFaces.Length; slot++)
            {
                var builder = slot == 0 ? _builder : _unitBuilders[slot - 1];
                if (tl == null) _liveFaces[slot] = default;
                else tl.EvaluateSlotFacial(slot, t, out _liveFaces[slot]);
                ApplyCuttFace(builder, t, _liveFaces[slot], slot * 1.37f);
            }
        }

        static int CharaIdInt(string charaId)
            => int.TryParse(charaId, out int v) ? v : -1;

        // ------------------------------------------------------------------
        // 3d_chara_data "SpecialFace" and "Cheek" rows:
        //   - SpecialFace: chara_id, faceFlag, faceIdx[slot]...
        //     A Cutt face key with faceFlag > 100 is a per-idol signature face
        //     (LiveTimelineKeyFacialFaceData.isChrSpecialFace) that resolves to
        //     face01/face02/... for the matching idol.
        //   - Cheek: chara_id (idols whose faceFlag 1..8 enables cheek blush).
        // ------------------------------------------------------------------
        Dictionary<long, int[]> _specialFaces;
        HashSet<int> _cheekCharas;

        void EnsureCharaFaceTables()
        {
            if (_specialFaces != null) return;
            _specialFaces = new Dictionary<long, int[]>();
            _cheekCharas = new HashSet<int>();
            try
            {
                var bundle = _host?.Load("3d_chara_data" + CgssBundles.Unity3dExt);
                var text = bundle?.LoadAllAssets().OfType<TextAsset>().FirstOrDefault();
                if (text != null)
                {
                    foreach (string raw in text.text.Split('\n'))
                    {
                        var cells = raw.Trim().Split(',');
                        if (cells.Length < 2) continue;
                        string tag = cells[0].Trim('"');
                        if (tag == "SpecialFace" && cells.Length >= 4)
                        {
                            if (!int.TryParse(cells[1], out int cid) || !int.TryParse(cells[2], out int key)) continue;
                            var faces = new List<int>();
                            for (int c = 3; c < cells.Length; c++)
                                if (int.TryParse(cells[c], out int f)) faces.Add(f);
                            if (faces.Count > 0) _specialFaces[((long)cid << 32) | (uint)key] = faces.ToArray();
                        }
                        else if (tag == "Cheek" && int.TryParse(cells[1], out int cheekCid))
                        {
                            _cheekCharas.Add(cheekCid);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[face] special face table unavailable: {e.Message}");
            }
        }

        int ResolveSpecialFace(int charaId, int faceFlag, int slotIdx)
        {
            EnsureCharaFaceTables();
            if (charaId < 0 || !_specialFaces.TryGetValue(((long)charaId << 32) | (uint)faceFlag, out var list))
                return 0;
            return list[Mathf.Clamp(slotIdx, 0, list.Length - 1)];
        }

        bool IsCheekChara(int charaId)
        {
            EnsureCharaFaceTables();
            return charaId >= 0 && _cheekCharas.Contains(charaId);
        }

        static bool IsPackageFace(int faceFlag) =>
            faceFlag == 1 || faceFlag == 2 || faceFlag == 10 || faceFlag == 11 || faceFlag == 12;

        /// <summary>
        /// LipSyncController.GetBlinkCloseEyeFlag: halfDeep blinks into closeDeep,
        /// openLaugh into closeSmile, everything else into close.
        /// </summary>
        static int BlinkCloseEyeFlag(int cur) => cur == 21 ? 13 : (cur == 3 ? 11 : 10);

        static bool IsOpenEyeFlag(int f) => f == 0 || f == 1 || f == 3 || f == 20 || f == 21;

        /// <summary>
        /// Deterministic stand-in for the game's random 3..5 s auto-blink, which
        /// only runs while no Cutt eye key is driving the eyes.
        /// </summary>
        static bool AutoBlinkClosed(float t, float phase)
        {
            float cycle = 4.0f + Mathf.Repeat(phase * 0.71f, 1f);
            return Mathf.Repeat(t + phase, cycle) > cycle - 0.12f;
        }

        void ApplyCuttFace(CharacterBuilder builder, float t, CuttTimeline.FacialState st, float phase)
        {
            var face = builder?.Face;
            if (face == null) return;

            int charaId = CharaIdInt(builder.CharaId);
            int rawFaceFlag = st.FaceFlag;
            int faceFlag = rawFaceFlag;
            if (faceFlag > 100)
                faceFlag = ResolveSpecialFace(charaId, faceFlag, st.FaceSlotIdx);
            if (faceFlag != 0 && !IsPackageFace(faceFlag)) faceFlag = 0;

            bool cheekOn = (st.FaceCheekControl & 1) != 0
                ? (st.FaceCheekControl & 2) != 0
                : (rawFaceFlag == 12 || (rawFaceFlag >= 1 && rawFaceFlag <= 8 && IsCheekChara(charaId)));
            builder.SetCheekEnabled(cheekOn);

            int eyeL = st.EyeL, eyeR = st.EyeR;
            float frame = t * CuttTimeline.TargetFps;
            bool packageFaceDrivesEyes = faceFlag != 0 &&
                (st.FaceEyeNop || (rawFaceFlag > 100 && (!st.HasEyeKey || st.EyeKeyFrame < st.FaceKeyFrame)));
            if (packageFaceDrivesEyes)
            {
                eyeL = 0;
                eyeR = 0;
            }
            else if (st.HasEyeKey || (st.EyeKeyBlink && frame - st.EyeKeyFrame < 7f))
            {
                // Blink-attributed key: a short close (~7 frames) before settling on the key's eyes.
                if (st.EyeKeyBlink && frame - st.EyeKeyFrame < 7f)
                {
                    eyeL = BlinkCloseEyeFlag(eyeL);
                    eyeR = BlinkCloseEyeFlag(eyeR);
                }
            }
            else if (AutoBlinkClosed(t, phase) && IsOpenEyeFlag(eyeL) && IsOpenEyeFlag(eyeR))
            {
                eyeL = BlinkCloseEyeFlag(eyeL);
                eyeR = BlinkCloseEyeFlag(eyeR);
            }

            string l = ResolveEyeClip(face, faceFlag, "eyeL", eyeL);
            string r = ResolveEyeClip(face, faceFlag, "eyeR", eyeR);
            string m = ResolveMouthClip(face, faceFlag, st.ToMouth.Mouth, st.ToMouth.MouthSize);
            string from = st.MouthBlend < 1f ? ResolveMouthClip(face, faceFlag, st.FromMouth.Mouth, st.FromMouth.MouthSize) : null;
            face.Apply(l, r, m, t, EyeFadeSeconds(st.EyeSpeed), from, st.MouthBlend);
        }

        static float EyeFadeSeconds(int speed)
            => (speed >= 2 ? 12f : speed == 1 ? 6f : 1.25f) / CuttTimeline.TargetFps;

        /// <summary>
        /// The head AnimatorController's eye layer (EyeLFlag/EyeRFlag), transcribed
        /// from the AnyState transitions of ac_chr*: 0 open, 1 openBig, 2 openWink,
        /// 3 openLaugh, 10 close, 11 closeSmile, 12 closeWink, 13 closeDeep,
        /// 20 half, 21 halfDeep. Package faces only know open / close (or wink).
        /// </summary>
        static string ResolveEyeClip(FaceSet face, int faceFlag, string side, int flag)
        {
            if (IsPackageFace(faceFlag))
            {
                string fp = $"face{faceFlag:D2}_{side}_";
                bool closed = flag >= 10 && flag <= 13;
                return ResolveClip(face,
                    faceFlag == 11 ? fp + "wink" : (closed ? fp + "close" : fp + "open"),
                    fp + "wink", fp + "open", fp + "close",
                    closed ? $"face00_{side}_close" : $"face00_{side}_open");
            }

            string p = $"face00_{side}_";
            string name;
            switch (flag)
            {
                case 1: name = "openBig"; break;
                case 2: name = "openWink"; break;
                case 3: name = "openLaugh"; break;
                case 10: name = "close"; break;
                case 11: name = "closeSmile"; break;
                case 12: name = "closeWink"; break;
                case 13: name = "closeDeep"; break;
                case 20: name = "half"; break;
                case 21: name = "halfDeep"; break;
                default: name = "open"; break;
            }
            bool isClosed = flag >= 10 && flag <= 13;
            return ResolveClip(face, p + name, isClosed ? p + "close" : p + "open");
        }

        /// <summary>
        /// The mouth layer (MouthFlag + MouthSizeFlag). Cutt mouth keys and
        /// rip-sync vowels share this value domain: 1..5 = a/i/u/e/o (size 0 = _half),
        /// The native clip named "laugh" is a closed smile (7/13); "smile" is open (8/10).
        /// </summary>
        static string ResolveMouthClip(FaceSet face, int faceFlag, int flag, int size)
        {
            string vowel = null;
            switch (flag)
            {
                case 1: vowel = "a"; break;
                case 2: vowel = "i"; break;
                case 3: vowel = "u"; break;
                case 4: vowel = "e"; break;
                case 5: vowel = "o"; break;
            }
            if (vowel != null)
            {
                string full = "face00_mouth_" + vowel;
                return size == 0
                    ? ResolveClip(face, full + "_half", full, "face00_mouth_close")
                    : ResolveClip(face, full, full + "_half", "face00_mouth_close");
            }

            switch (flag)
            {
                case 6: return ResolveClip(face, "face00_mouth_close");
                case 7: return ResolveClip(face, "face00_mouth_laugh", "face00_mouth_close");
                case 8: return ResolveClip(face, "face00_mouth_smile", "face00_mouth_close");
            }

            if (IsPackageFace(faceFlag))
                return ResolveClip(face, $"face{faceFlag:D2}_mouth_close", "face00_mouth_close");

            switch (flag)
            {
                case 10: return ResolveClip(face, "face00_mouth_smile", "face00_mouth_close");
                case 11: return ResolveClip(face, "face00_mouth_wink", "face00_mouth_smile", "face00_mouth_close");
                case 12: return ResolveClip(face, "face00_mouth_halfDeep", "face00_mouth_close");
                case 13: return ResolveClip(face, "face00_mouth_laugh", "face00_mouth_close");
                default: return ResolveClip(face, "face00_mouth_close");
            }
        }

        static string ResolveClip(FaceSet face, params string[] candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
                if (face.HasClip(candidates[i])) return candidates[i];
            return null;
        }


        // ====================================================================
        // Clean, Non-Overlapping IMGUI Studio Interface
        // ====================================================================

        void OnGUI()
        {
            UiTheme.BeginFrame();

            if (!_bootReady)
            {
                DrawBootLoadingScreen();
                return;
            }

            // Fullscreen modal overlays draw their own header + [← Back (Esc)] button
            if (_cards != null && _cards.Visible) { _cards.Draw(); return; }
            if (_sprites != null && _sprites.Visible) { _sprites.Draw(); return; }
            if (_room != null && _room.Visible) { _room.Draw(); return; }
            if (_browser != null && _browser.Visible)
            {
                DrawTopHeader();
                _browser.Draw();
                return;
            }

            if (_comicMode)
            {
                DrawTopHeader();
                DrawComicOverlay();
                return;
            }

            if (_storyMode)
            {
                if (_hideUi)
                {
                    if (_story != null && _story.Lines.Count > 0)
                        _storyVisuals?.DrawStage(new Rect(0f, 0f, Screen.width, Screen.height),
                                                 _story.Lines[_storyAt], 0f);
                    bool hoverCorner = Input.mousePosition.x >= Screen.width - 200f &&
                                       Input.mousePosition.y >= Screen.height - 56f;
                    if (hoverCorner || Time.unscaledTime < _hideUiHintUntil)
                    {
                        var pill = new Rect(Screen.width - 148f, 10f, 138f, 26f);
                        UiTheme.RegisterRect(pill);
                        if (GUI.Button(pill, "Show UI (H)", UiTheme.Button))
                            SetHideUi(false);
                    }
                    return;
                }
                DrawStoryOverlay();
                DrawTopHeader();
                return;
            }

            if (_hideUi)
            {
                bool hoverCorner = Input.mousePosition.x >= Screen.width - 270f &&
                                   Input.mousePosition.y >= Screen.height - 56f;
                bool showHint = hoverCorner || Time.unscaledTime < _hideUiHintUntil;
                if (showHint)
                {
                    var pill = new Rect(Screen.width - 148f, 10f, 138f, 26f);
                    UiTheme.RegisterRect(pill);
                    if (GUI.Button(pill, "Show UI (H / Tab)", UiTheme.Button))
                        SetHideUi(false);

                    if (_recorder != null && _recorder.IsRecording)
                    {
                        var recPill = new Rect(Screen.width - 284f, 10f, 130f, 26f);
                        UiTheme.RegisterRect(recPill);
                        string pillLabel = _recordingFullMv
                            ? $"■ FULL {FormatClock(_recorder.ElapsedSeconds)}"
                            : $"■ REC {FormatClock(_recorder.ElapsedSeconds)}";
                        if (GUI.Button(recPill, pillLabel, UiTheme.ButtonRecord))
                            StopRecording();
                    }
                }
                return;
            }

            DrawTopHeader();

            float dockTop = 66f;
            bool hasTransport = _live?.Current != null;
            float dockBottomMargin = hasTransport ? 96f : 32f;
            float dockHeight = Mathf.Max(220f, Screen.height - dockTop - dockBottomMargin);

            DrawLeftDock(new Rect(10f, dockTop, _collapseLeft ? 40f : 302f, _collapseLeft ? 34f : dockHeight));
            DrawRightInspector(new Rect(Screen.width - (_collapseRight ? 50f : 254f), dockTop,
                                        _collapseRight ? 40f : 244f, _collapseRight ? 34f : Mathf.Min(dockHeight, 480f)));

            if (hasTransport)
                DrawTransportBar();

            DrawFooterBar();

            if (_gameDataModalOpen)
                DrawGameDataModal();
        }

        void DrawBootLoadingScreen()
        {
            float w = 360f, h = 112f;
            var card = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            UiTheme.DrawBox(card, true);
            GUI.Label(new Rect(card.x + 16f, card.y + 14f, w - 32f, 24f), "CGSSViewer", UiTheme.Title);
            GUI.Label(new Rect(card.x + 16f, card.y + 42f, w - 32f, 20f), _bootStatus ?? "Loading...", UiTheme.Subtitle);
            var barBg = new Rect(card.x + 16f, card.y + 74f, w - 32f, 12f);
            UiTheme.DrawBox(barBg);
            float fillW = Mathf.Clamp01(_bootProgress) * (barBg.width - 2f);
            if (fillW > 1f)
                GUI.DrawTexture(new Rect(barBg.x + 1f, barBg.y + 1f, fillW, barBg.height - 2f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.95f, 0.38f, 0.62f, 1f), 0f, 0f);
        }

        void DrawTopHeader()
        {
            UiTheme.DrawBox(new Rect(0, 0, Screen.width, 58f), true);

            // Row 1: Breadcrumb status + recording & window actions
            bool recActive = _recorder != null && _recorder.IsRecording;
            float rightControlsW = recActive ? 344f : 406f;
            GUI.Label(new Rect(14f, 4f, Mathf.Max(120f, Screen.width - rightControlsW - 22f), 22f), _status, UiTheme.Title);

            float rxTop = Screen.width - 10f;
            float fullW = 102f;
            rxTop -= fullW;
            if (GUI.Button(new Rect(rxTop, 4f, fullW, 22f),
                           Screen.fullScreen ? "Windowed (F11)" : "Fullscreen (F11)", UiTheme.Button))
                ToggleFullscreen();

            float hideW = 86f;
            rxTop -= hideW + 4f;
            if (GUI.Button(new Rect(rxTop, 4f, hideW, 22f), "Hide UI (H)", UiTheme.Button))
                SetHideUi(true);

            if (recActive)
            {
                float stopW = 136f;
                rxTop -= stopW + 4f;
                string tag = _recordingFullMv && _live?.Current != null
                    ? $"■ FULL {FormatClock(_recorder.ElapsedSeconds)}"
                    : $"■ REC {FormatClock(_recorder.ElapsedSeconds)}";
                if (GUI.Button(new Rect(rxTop, 4f, stopW, 22f), tag, UiTheme.ButtonRecord))
                    StopRecording();
            }
            else
            {
                float fullMvW = 94f;
                rxTop -= fullMvW + 4f;
                bool hasSongs = _live != null && _live.Songs.Count > 0;
                GUI.enabled = hasSongs;
                if (GUI.Button(new Rect(rxTop, 4f, fullMvW, 22f),
                               new GUIContent("● Rec Full MV", "Start Live MV from 00:00 and record until the end"),
                               UiTheme.ButtonPink))
                    StartFullMvRecording();
                GUI.enabled = true;

                float clipW = 102f;
                rxTop -= clipW + 4f;
                if (GUI.Button(new Rect(rxTop, 4f, clipW, 22f),
                               new GUIContent("● Rec Clip (F9)", "Record clip from current time (F9 to stop)"),
                               UiTheme.Button))
                    StartRecording();
            }

            // Row 2: Workspace Mode Tabs (left) + Model Exporters (right, adaptive so zero overlap even at 960px)
            string[] modes = { "Idol 3D", "Live MV", "Story", "Cards", "2D Sprites", "3D Room", "Comics", "Assets" };
            int activeMode = ActiveModeIndex();
            bool showExports = _builder?.Root != null && !_storyMode && !_comicMode;
            float exportStripW = showExports ? (Screen.width >= 1060 ? 304f : 254f) : 0f;
            float availTabW = Mathf.Max(420f, Screen.width - 24f - exportStripW);
            float gap = 3f;
            float w = Mathf.Clamp((availTabW - gap * (modes.Length - 1)) / modes.Length, 52f, 84f);
            float x = 12f, y = 30f, h = 24f;

            for (int i = 0; i < modes.Length; i++)
            {
                var style = i == activeMode ? UiTheme.TabActive : UiTheme.Tab;
                if (GUI.Button(new Rect(x + i * (w + gap), y, w, h), modes[i], style))
                    SwitchWorkspaceMode(i);
            }

            if (showExports)
            {
                bool wide = Screen.width >= 1060;
                float glbW = wide ? 82f : 56f;
                float gltfW = wide ? 50f : 44f;
                float fbxW = wide ? 48f : 42f;
                float objW = wide ? 48f : 42f;
                float dirW = wide ? 52f : 46f;
                float rx = Screen.width - 10f;

                rx -= dirW;
                if (GUI.Button(new Rect(rx, y, dirW, h), "Folder", UiTheme.Button))
                    OpenFolder(Path.Combine(ViewerPaths.Root, "work", "export_viewer"));
                rx -= objW + 4f;
                if (GUI.Button(new Rect(rx, y, objW, h), "OBJ", UiTheme.Button))
                    ExportCurrentModel("obj");
                rx -= fbxW + 4f;
                if (GUI.Button(new Rect(rx, y, fbxW, h), "FBX", UiTheme.Button))
                    ExportCurrentModel("fbx");
                rx -= gltfW + 4f;
                if (GUI.Button(new Rect(rx, y, gltfW, h), "glTF", UiTheme.Button))
                    ExportCurrentModel("gltf");
                rx -= glbW + 4f;
                if (GUI.Button(new Rect(rx, y, glbW, h), wide ? "Export GLB" : "GLB", UiTheme.ButtonActive))
                    ExportCurrentModel("glb");
            }
        }

        int ActiveModeIndex()
        {
            if (_browser != null && _browser.Visible) return 7;
            if (_comicMode) return 6;
            if (_room != null && _room.Visible) return 5;
            if (_sprites != null && _sprites.Visible) return 4;
            if (_cards != null && _cards.Visible) return 3;
            if (_storyMode) return 2;
            if (_leftTab == 1 || _live?.Current != null) return 1;
            return 0;
        }

        void SwitchWorkspaceMode(int mode)
        {
            switch (mode)
            {
                case 0: // Idol 3D
                    CloseOverlays();
                    if (_storyMode) ExitStory();
                    if (_comicMode) ExitComic();
                    if (_live?.Current != null) StopLiveMv();
                    _leftTab = 0;
                    _collapseLeft = false;
                    if (_builder == null && _idols.Count > 0)
                        LoadIdol(_idolAt < 0 ? 0 : _idolAt, _costumeAt);
                    break;

                case 1: // Live MV
                    CloseOverlays();
                    if (_storyMode) ExitStory();
                    if (_comicMode) ExitComic();
                    _leftTab = 1;
                    _collapseLeft = false;
                    if (_live?.Current == null && _live != null && _live.Songs.Count > 0)
                    {
                        var first = _live.Songs.FirstOrDefault(s => _audio.HasAudio(s.MusicId)) ?? _live.Songs[0];
                        StartSong(first.Id);
                    }
                    break;

                case 2: // Story
                    if (_storyMode)
                    {
                        _storyBrowserOpen = true;
                        break;
                    }
                    if (_story == null && _stories.Count > 0)
                    {
                        EnsureStoryCatalog();
                        string pick = _filteredStories.Count > 0 ? _filteredStories[0].BundleName : _stories[0];
                        LoadStory(pick);
                    }
                    EnterStory();
                    break;

                case 3: // Cards
                    if (EnsureCards() != null)
                    {
                        CloseOverlays();
                        if (_storyMode) ExitStory();
                        if (_comicMode) ExitComic();
                        _cards.Visible = true;
                        if (_cards.Count > 0) _cards.Open(0);
                    }
                    break;

                case 4: // 2D Sprites
                    if (EnsureSprites() != null)
                    {
                        CloseOverlays();
                        if (_storyMode) ExitStory();
                        if (_comicMode) ExitComic();
                        _sprites.Visible = true;
                        _sprites.Open(_idolAt >= 0 && _idolAt < _idols.Count ? _idols[_idolAt] : _wantChara);
                    }
                    break;

                case 5: // 3D Room
                    if (EnsureRoom() != null)
                    {
                        CloseOverlays();
                        if (_storyMode) ExitStory();
                        if (_comicMode) ExitComic();
                        _room.Visible = true;
                        _room.Open(0);
                    }
                    break;

                case 6: // Comics
                    if (_comics.Count > 0)
                    {
                        CloseOverlays();
                        if (_storyMode) ExitStory();
                        _comicMode = true;
                        LoadComic(_comicAt < 0 ? 0 : _comicAt);
                    }
                    break;

                case 7: // Assets
                    if (EnsureBrowser() != null)
                    {
                        CloseOverlays();
                        if (_storyMode) ExitStory();
                        if (_comicMode) ExitComic();
                        _browser.Visible = true;
                    }
                    break;
            }
        }

        void DrawLeftDock(Rect area)
        {
            if (_collapseLeft)
            {
                UiTheme.RegisterRect(area);
                if (GUI.Button(area, "▶", UiTheme.Button)) _collapseLeft = false;
                return;
            }

            UiTheme.DrawBox(area);

            // Dock tab switcher + collapse button
            float tabW = (area.width - 50f) / 3f;
            if (GUI.Button(new Rect(area.x + 6f, area.y + 6f, tabW, 24f), "Idols",
                           _leftTab == 0 ? UiTheme.TabActive : UiTheme.Tab))
                _leftTab = 0;
            if (GUI.Button(new Rect(area.x + 10f + tabW, area.y + 6f, tabW, 24f), "Live",
                           _leftTab == 1 ? UiTheme.TabActive : UiTheme.Tab))
                _leftTab = 1;
            if (GUI.Button(new Rect(area.x + 14f + tabW * 2, area.y + 6f, tabW, 24f), "Models",
                _leftTab == 2 ? UiTheme.TabActive : UiTheme.Tab)) _leftTab = 2;
            if (GUI.Button(new Rect(area.xMax - 32f, area.y + 6f, 26f, 24f), "◀", UiTheme.Button))
            {
                _collapseLeft = true;
                return;
            }

            var inner = new Rect(area.x + 8f, area.y + 36f, area.width - 16f, area.height - 42f);
            if (_leftTab == 0)
                DrawIdolAndCostumeTab(inner);
            else if (_leftTab == 2)
                DrawModels(inner);
            else
                DrawLiveAndUnitTab(inner);
        }

        void DrawIdolAndCostumeTab(Rect inner)
        {
            // Search box
            GUI.Label(new Rect(inner.x, inner.y + 2f, 48f, 20f), "Search:", UiTheme.Subtitle);
            string nextQ = GUI.TextField(new Rect(inner.x + 50f, inner.y, inner.width - 84f, 22f), _idolSearch, UiTheme.SearchField);
            if (_idolSearch.Length > 0 && GUI.Button(new Rect(inner.xMax - 30f, inner.y, 30f, 22f), "✕", UiTheme.Button))
                nextQ = "";
            if (nextQ != _idolSearch)
            {
                _idolSearch = nextQ;
                RebuildIdolFilter();
            }

            // Reserve bottom 96px for the selected idol's Costumes selector
            float costumeBoxH = 96f;
            float listTop = inner.y + 28f;
            float listH = Mathf.Max(80f, inner.height - 28f - costumeBoxH - 6f);

            var listRect = new Rect(inner.x, listTop, inner.width, listH);
            const float rowH = 24f;
            var contentRect = new Rect(0, 0, listRect.width - 18f, _filteredIdols.Count * rowH);

            _idolScroll = GUI.BeginScrollView(listRect, _idolScroll, contentRect);
            int firstVis = Mathf.Max(0, Mathf.FloorToInt(_idolScroll.y / rowH) - 2);
            int lastVis = Mathf.Min(_filteredIdols.Count - 1, Mathf.CeilToInt((_idolScroll.y + listRect.height) / rowH) + 2);

            for (int f = firstVis; f <= lastVis; f++)
            {
                int idx = _filteredIdols[f];
                var row = new Rect(0, f * rowH, contentRect.width, rowH - 1f);
                if (f % 2 == 1 && idx != _idolAt) UiTheme.DrawRowStripe(row);

                string id = _idols[idx];
                int count = _headsById[id].Count;
                string name = _labels?.IdolName(id);
                string label = name != null ? $"{name}  [{id}]  ({count})" : $"Idol {id}  ({count})";

                if (GUI.Button(row, label, idx == _idolAt ? UiTheme.ListRowSelected : UiTheme.ListRow))
                {
                    if (_editingUnitSlot >= 0)
                    {
                        AssignUnitSlot(_editingUnitSlot, _headsById[id][0]);
                        _editingUnitSlot = -1;
                        _leftTab = 1;
                    }
                    else
                    {
                        _models[0] = default;
                        LoadIdol(idx, 0);
                    }
                }
            }
            GUI.EndScrollView();

            // Costumes strip for currently selected idol
            float cTop = listRect.yMax + 6f;
            GUI.Label(new Rect(inner.x, cTop, inner.width, 18f),
                      $"Costumes ({(_idolAt >= 0 ? _headsById[_idols[_idolAt]].Count : 0)}) — ↑ / ↓",
                      UiTheme.Section);

            if (_idolAt >= 0 && _idolAt < _idols.Count)
            {
                var costumes = _headsById[_idols[_idolAt]];
                var cView = new Rect(inner.x, cTop + 20f, inner.width, costumeBoxH - 22f);
                var cContent = new Rect(0, 0, inner.width - 18f, costumes.Count * 23f);
                _costumeScroll = GUI.BeginScrollView(cView, _costumeScroll, cContent);
                for (int c = 0; c < costumes.Count; c++)
                {
                    BodyCatalog.ParseHeadName(costumes[c], out _, out string dressId);
                    string cLabel = $"Dress {dressId}   ({Path.GetFileNameWithoutExtension(costumes[c])})";
                    var cRow = new Rect(0, c * 23f, cContent.width, 22f);
                    if (GUI.Button(cRow, cLabel, c == _costumeAt ? UiTheme.ListRowSelected : UiTheme.ListRow))
                        LoadIdol(_idolAt, c);
                }
                GUI.EndScrollView();
            }
        }

        void AssignUnitSlot(int slot, string headBundle)
        {
            if (slot < 0 || slot >= 5 || string.IsNullOrEmpty(headBundle)) return;
            _models[slot] = default;
            _unitHeads[slot] = headBundle;
            _autoCast = false;
            SaveStageFormation();
            if (slot == 0)
            {
                BodyCatalog.ParseHeadName(headBundle, out string cid, out string did);
                int idx = cid != null ? _idols.IndexOf(cid) : -1;
                if (idx >= 0) LoadIdol(idx, 0, did);
            }
            else if (_live?.Current != null)
            {
                StartSong(_live.Current.Id);
            }
        }

        void DrawLiveAndUnitTab(Rect inner)
        {
            float y = inner.y;

            // Unit Formation section (UmaViewer-style 5-slot cast selector, auto-saved across sessions)
            GUI.Label(new Rect(inner.x, y, 110f, 20f), "Stage Formation", UiTheme.Section);
            if (GUI.Button(new Rect(inner.x + 110f, y - 1f, 84f, 21f),
                           _unitMode ? "5-Idol Unit" : "Solo Idol",
                           _unitMode ? UiTheme.ButtonActive : UiTheme.Button))
            {
                _unitMode = !_unitMode;
                SaveStageFormation();
                if (_live?.Current != null) StartSong(_live.Current.Id, keepPlayback: true);
            }
            if (GUI.Button(new Rect(inner.x + 198f, y - 1f, inner.width - 198f, 21f),
                           _autoCast ? "Auto Cast ✓" : "Custom Cast",
                           _autoCast ? UiTheme.ButtonActive : UiTheme.Button))
            {
                _autoCast = !_autoCast;
                if (_autoCast)
                {
                    Array.Clear(_models, 0, _models.Length);
                    RemoveGuest(0);
                }
                SaveStageFormation();
                if (_autoCast && _live?.Current != null) StartSong(_live.Current.Id);
            }
            y += 24f;

            int slotsToShow = _unitMode ? 5 : 1;
            for (int s = 0; s < slotsToShow; s++)
            {
                string head = _unitHeads[s];
                BodyCatalog.ParseHeadName(head, out string cid, out string did);
                string nm = cid != null ? (_labels?.IdolName(cid) ?? cid) : "(empty)";
                string slotText = $"{SlotShortLabels[s]}: {nm} · {did ?? "0001"}";

                if (_models[s].Id != null) slotText = $"{SlotShortLabels[s]}: {SlotSummaryLabel(s)}";
                bool picking = _editingUnitSlot == s;
                if (GUI.Button(new Rect(inner.x, y, inner.width - 104f, 21f),
                               picking ? $"Select idol for {SlotShortLabels[s]}..." : slotText,
                               picking ? UiTheme.ButtonPink : UiTheme.ListRow))
                {
                    // Quick-assign currently viewed idol, or open Idol tab to pick any idol
                    if (_editingUnitSlot == s)
                    {
                        _editingUnitSlot = -1;
                    }
                    else
                    {
                        _editingUnitSlot = s;
                        _leftTab = 0;
                    }
                }
                if (GUI.Button(new Rect(inner.xMax - 101f, y, 50f, 21f), "Model",
                               _models[s].Id != null ? UiTheme.ButtonActive : UiTheme.Button))
                {
                    _editingUnitSlot = s;
                    _leftTab = 2;
                }
                if (GUI.Button(new Rect(inner.xMax - 48f, y, 48f, 21f), "Next ▸", UiTheme.Button) && _idols.Count > 0)
                {
                    int curIdx = cid != null ? _idols.IndexOf(cid) : 0;
                    string nextId = _idols[(Mathf.Max(0, curIdx) + 1) % _idols.Count];
                    AssignUnitSlot(s, _headsById[nextId][0]);
                }
                y += 22f;
            }

            y += 6f;
            // Song search + Audio filter
            string nextSq = GUI.TextField(new Rect(inner.x, y, inner.width - 78f, 22f), _songSearch, UiTheme.SearchField);
            bool nextAudio = _audioOnlySongs;
            if (GUI.Button(new Rect(inner.xMax - 74f, y, 74f, 22f), "♪ Audio",
                           _audioOnlySongs ? UiTheme.ButtonActive : UiTheme.Button))
                nextAudio = !_audioOnlySongs;

            if (nextSq != _songSearch || nextAudio != _audioOnlySongs)
            {
                _songSearch = nextSq;
                _audioOnlySongs = nextAudio;
                RebuildSongFilter();
            }
            y += 26f;

            GUI.Label(new Rect(inner.x, y, inner.width, 18f),
                      $"Songs ({_filteredSongs.Count} / {_live?.Songs.Count ?? 0})", UiTheme.Section);
            y += 20f;

            var listRect = new Rect(inner.x, y, inner.width, Mathf.Max(60f, inner.yMax - y));
            const float rowH = 24f;
            var contentRect = new Rect(0, 0, listRect.width - 18f, _filteredSongs.Count * rowH);

            _songScroll = GUI.BeginScrollView(listRect, _songScroll, contentRect);
            int firstVis = Mathf.Max(0, Mathf.FloorToInt(_songScroll.y / rowH) - 2);
            int lastVis = Mathf.Min(_filteredSongs.Count - 1, Mathf.CeilToInt((_songScroll.y + listRect.height) / rowH) + 2);

            for (int f = firstVis; f <= lastVis; f++)
            {
                int sIdx = _filteredSongs[f];
                var song = _live.Songs[sIdx];
                var row = new Rect(0, f * rowH, contentRect.width, rowH - 1f);
                if (f % 2 == 1 && sIdx != _songAt) UiTheme.DrawRowStripe(row);

                bool current = sIdx == _songAt && _live.Current != null;
                string label = (current ? "▶ " : "") + SongLabel(song);
                if (GUI.Button(row, label, current ? UiTheme.ListRowSelected : UiTheme.ListRow))
                    StartSong(song.Id);
            }
            GUI.EndScrollView();
        }

        string SongLabel(LiveStage.Song song)
        {
            string name = _labels?.SongName(song.MusicId);
            string label = name != null ? $"{song.Id}  {name}" : song.Label;
            return HasSongAudio(song.MusicId) ? "♪ " + label : "   " + label;
        }

        void DrawRightInspector(Rect area)
        {
            if (_collapseRight)
            {
                UiTheme.RegisterRect(area);
                if (GUI.Button(area, "◀", UiTheme.Button)) _collapseRight = false;
                return;
            }

            UiTheme.DrawBox(area);

            float tabW = (area.width - 44f) * 0.5f;
            if (GUI.Button(new Rect(area.x + 6f, area.y + 6f, tabW, 24f), "Face & Gear",
                           _rightTab == 0 ? UiTheme.TabActive : UiTheme.Tab))
                _rightTab = 0;
            if (GUI.Button(new Rect(area.x + 10f + tabW, area.y + 6f, tabW, 24f), "Cam & Export",
                           _rightTab == 1 ? UiTheme.TabActive : UiTheme.Tab))
                _rightTab = 1;
            if (GUI.Button(new Rect(area.xMax - 32f, area.y + 6f, 26f, 24f), "▶", UiTheme.Button))
            {
                _collapseRight = true;
                return;
            }

            var inner = new Rect(area.x + 10f, area.y + 36f, area.width - 20f, area.height - 44f);
            if (_rightTab == 0)
                DrawFaceAndAccessoryTab(inner);
            else
                DrawLightingAndCameraTab(inner);
        }

        void DrawFaceAndAccessoryTab(Rect inner)
        {
            float y = inner.y;
            GUI.Label(new Rect(inner.x, y, inner.width, 18f), "Camera Framing", UiTheme.Section);
            y += 20f;

            float bw = (inner.width - 8f) / 3f;
            if (GUI.Button(new Rect(inner.x, y, bw, 22f), "Full (R)", UiTheme.Button))
            {
                _liveCam = false;
                _cam.fieldOfView = _freeFov;
                Frame();
                PlaceCamera();
            }
            if (GUI.Button(new Rect(inner.x + bw + 4f, y, bw, 22f), "Bust", UiTheme.Button))
                HeadShot();
            if (GUI.Button(new Rect(inner.x + (bw + 4f) * 2f, y, bw, 22f), "Face", UiTheme.Button))
                FaceCloseUp();
            y += 28f;

            GUI.Label(new Rect(inner.x, y, inner.width, 18f), "Expressions (F / G)", UiTheme.Section);
            y += 20f;

            var presets = FaceSet.Presets;
            for (int i = 0; i < presets.Length && y + 22f <= inner.yMax - 76f; i++)
            {
                bool active = presets[i].Name == _face;
                if (GUI.Button(new Rect(inner.x, y, inner.width, 21f), presets[i].Name,
                               active ? UiTheme.ListRowSelected : UiTheme.ListRow))
                    ApplyFace(presets[i].Name);
                y += 22f;
            }

            y = Mathf.Max(y + 6f, inner.yMax - 70f);
            GUI.Label(new Rect(inner.x, y, inner.width, 18f),
                      _accAt >= 0 ? $"Accessory: acc{_accessories[_accAt]}" : "Accessories (A / Z)",
                      UiTheme.Section);
            y += 20f;

            if (GUI.Button(new Rect(inner.x, y, bw, 22f), "◀ Prev", UiTheme.Button)) CycleAccessory(-1);
            if (GUI.Button(new Rect(inner.x + bw + 4f, y, bw, 22f), "Next ▶", UiTheme.Button)) CycleAccessory(1);
            if (GUI.Button(new Rect(inner.x + (bw + 4f) * 2f, y, bw, 22f), "Clear", UiTheme.Button))
            {
                _accAt = -1;
                ClearAccessory();
            }
            y += 25f;

            string attachLabel = _attachBone == null
                ? $"Attach: Auto ({_builder?.LastAttachBone ?? "AccParam"})"
                : $"Attach Bone: {_builder?.LastAttachBone ?? _attachBone}";
            if (GUI.Button(new Rect(inner.x, y, inner.width, 21f), attachLabel, UiTheme.Button))
                CycleAttachBone(1);
        }

        void DrawLightingAndCameraTab(Rect inner)
        {
            GUILayout.BeginArea(inner);
            _rightScroll = GUILayout.BeginScrollView(_rightScroll, false, false);

            GUILayout.Label($"Key Light Intensity: {_lightIntensity:F2}", UiTheme.Section);
            float ni = GUILayout.HorizontalSlider(_lightIntensity, 0.2f, 2.5f);
            GUILayout.Space(6f);

            GUILayout.Label($"Elevation: {_lightElevation:F0}°", UiTheme.Subtitle);
            float ne = GUILayout.HorizontalSlider(_lightElevation, -20f, 85f);

            GUILayout.Label($"Azimuth: {_lightAzimuth:F0}°", UiTheme.Subtitle);
            float na = GUILayout.HorizontalSlider(_lightAzimuth, -180f, 180f);

            if (Mathf.Abs(ni - _lightIntensity) > 0.01f ||
                Mathf.Abs(ne - _lightElevation) > 0.5f ||
                Mathf.Abs(na - _lightAzimuth) > 0.5f)
            {
                _lightIntensity = ni;
                _lightElevation = ne;
                _lightAzimuth = na;
                ApplySceneSettings();
            }

            GUILayout.Space(8f);
            GUILayout.Label($"Free Camera FOV: {_freeFov:F0}°", UiTheme.Section);
            float nfov = GUILayout.HorizontalSlider(_freeFov, 14f, 60f);
            if (Mathf.Abs(nfov - _freeFov) > 0.2f)
            {
                _freeFov = nfov;
                if (!_liveCam) _cam.fieldOfView = _freeFov;
            }

            GUILayout.Space(10f);
            string[] bgNames = { "Studio Dark", "Slate Gray", "Pure White", "Chroma Green", "Pitch Black" };
            if (GUILayout.Button($"Backdrop: {bgNames[_bgPreset % bgNames.Length]}", UiTheme.Button, GUILayout.Height(24f)))
            {
                _bgPreset = (_bgPreset + 1) % bgNames.Length;
                ApplySceneSettings();
            }

            if (_live?.Current != null && _live.HasDirectorCamera)
            {
                GUILayout.Space(6f);
                if (GUILayout.Button(_liveCam ? "Camera: Cutt Director (C)" : "Camera: Free Orbit (C)",
                                     _liveCam ? UiTheme.ButtonActive : UiTheme.Button, GUILayout.Height(24f)))
                {
                    _liveCam = !_liveCam;
                    if (!_liveCam) _cam.fieldOfView = _freeFov;
                    RefreshStatus();
                }
            }

            GUILayout.Space(10f);
            bool recActive = _recorder != null && _recorder.IsRecording;
            GUILayout.Label("Video Recording (F9)", UiTheme.Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_record1080p ? "1080p" : "720p", UiTheme.Button, GUILayout.Height(22f)) && !recActive)
                _record1080p = !_record1080p;
            if (GUILayout.Button($"{_recordFps} fps", UiTheme.Button, GUILayout.Height(22f)) && !recActive)
                _recordFps = _recordFps == 30 ? 60 : 30;
            if (GUILayout.Button("Folder", UiTheme.Button, GUILayout.Height(22f)))
                OpenFolder(Path.Combine(ViewerPaths.Root, "work", "recordings"));
            GUILayout.EndHorizontal();

            if (recActive)
            {
                string stopLabel = _recordingFullMv && _live?.Current != null
                    ? $"■ Stop Full MV ({FormatClock(_recorder.ElapsedSeconds)} / {FormatClock(_live.Length)})"
                    : $"■ Stop Clip ({FormatClock(_recorder.ElapsedSeconds)})";
                if (GUILayout.Button(stopLabel, UiTheme.ButtonRecord, GUILayout.Height(24f)))
                    StopRecording();
            }
            else
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("● Rec Clip (F9)", UiTheme.ButtonActive, GUILayout.Height(24f)))
                    StartRecording();
                GUI.enabled = _live != null && _live.Songs.Count > 0;
                if (GUILayout.Button("● Rec Full MV", UiTheme.ButtonPink, GUILayout.Height(24f)))
                    StartFullMvRecording();
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            GUILayout.Label(
                VideoRecorder.HasFfmpeg ? "Encoder: ffmpeg H.264 MP4 (+Song Audio)" : "Encoder: PNG sequence (ffmpeg not on PATH)",
                UiTheme.Hint);

            GUILayout.Space(8f);
            GUILayout.Label("Export 3D Model", UiTheme.Section);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("GLB (Packed)", UiTheme.ButtonActive, GUILayout.Height(23f))) ExportCurrentModel("glb");
            if (GUILayout.Button("glTF 2.0", UiTheme.Button, GUILayout.Height(23f))) ExportCurrentModel("gltf");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("FBX 7.4", UiTheme.Button, GUILayout.Height(23f))) ExportCurrentModel("fbx");
            if (GUILayout.Button("OBJ + MTL", UiTheme.Button, GUILayout.Height(23f))) ExportCurrentModel("obj");
            GUILayout.EndHorizontal();

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        void DrawTransportBar()
        {
            float width = Mathf.Min(Screen.width - 28f, 680f);
            var area = new Rect((Screen.width - width) * 0.5f, Screen.height - 88f, width, 58f);
            UiTheme.DrawBox(area, true);

            var song = _live.Current;
            var jacket = _liveEffects?.Jacket(song.MusicId);
            float leftPad = 10f;
            if (jacket != null)
            {
                GUI.DrawTexture(new Rect(area.x + 6f, area.y + 5f, 48f, 48f), jacket, ScaleMode.ScaleToFit, true);
                leftPad = 62f;
            }

            string timeStr = $"{FormatClock(_live.Time)} / {FormatClock(_live.Length)}";
            GUI.Label(new Rect(area.x + leftPad, area.y + 5f, area.width - leftPad - 210f, 20f),
                      SongLabel(song), UiTheme.Title);
            GUI.Label(new Rect(area.xMax - 204f, area.y + 5f, 92f, 20f), timeStr, UiTheme.Subtitle);

            if (GUI.Button(new Rect(area.xMax - 110f, area.y + 4f, 102f, 22f),
                           _liveCam ? "Director Cam" : "Free Cam",
                           _liveCam ? UiTheme.ButtonActive : UiTheme.Button))
            {
                _liveCam = !_liveCam;
                if (!_liveCam) _cam.fieldOfView = _freeFov;
                RefreshStatus();
            }

            float bx = area.x + leftPad;
            float by = area.y + 30f;
            if (GUI.Button(new Rect(bx, by, 58f, 22f), _live.Playing ? "⏸ Pause" : "▶ Play", UiTheme.ButtonActive))
            {
                if (_live.Playing) _live.Pause();
                else _live.Resume();
            }
            bx += 62f;

            if (GUI.Button(new Rect(bx, by, 52f, 22f), _live.Loop ? "Loop" : "Once",
                           _live.Loop ? UiTheme.ButtonActive : UiTheme.Button))
                _live.Loop = !_live.Loop;
            bx += 56f;

            if (GUI.Button(new Rect(bx, by, 46f, 22f), $"{_live.Speed:0.##}x", UiTheme.Button))
            {
                float[] speeds = { 0.5f, 1f, 1.5f, 2f, 0.25f };
                int cur = Array.FindIndex(speeds, s => Mathf.Abs(s - _live.Speed) < 0.05f);
                _live.Speed = speeds[(cur + 1) % speeds.Length];
            }
            bx += 50f;

            if (GUI.Button(new Rect(bx, by, 50f, 22f), "■ Stop", UiTheme.Button))
            {
                StopLiveMv();
                return;
            }
            bx += 58f;

            float sliderW = Mathf.Max(60f, area.xMax - bx - 12f);
            float ratio = _live.Length > 0.001f ? _live.Time / _live.Length : 0f;
            float seek = GUI.HorizontalSlider(new Rect(bx, by + 5f, sliderW, 16f), ratio, 0f, 1f);
            if (Mathf.Abs(seek - ratio) > 0.002f)
                _live.Seek(seek * _live.Length);
        }

        static string FormatClock(float sec)
        {
            int total = Mathf.Max(0, Mathf.FloorToInt(sec));
            return $"{total / 60:D2}:{total % 60:D2}";
        }

        void DrawComicOverlay()
        {
            if (_comicTex != null)
            {
                float w = _comicTex.width, h = _comicTex.height;
                float scale = Mathf.Min((Screen.width - 48f) / w, (Screen.height - 110f) / h);
                var rect = new Rect((Screen.width - w * scale) * 0.5f,
                                    64f + (Screen.height - 100f - h * scale) * 0.5f,
                                    w * scale, h * scale);
                GUI.DrawTexture(rect, _comicTex, ScaleMode.ScaleToFit, true);
            }

            if (GUI.Button(new Rect(Screen.width - 116f, 66f, 104f, 26f), "← Back (Esc)", UiTheme.Button))
                ExitComic();

            DrawFooterText("← / → Next / Prev Comic  ·  Esc / M: Return to 3D Viewer");
        }

        void DrawStoryOverlay()
        {
            EnsureStoryCatalog();

            const float headerH = 58f;
            float panelW = _storyBrowserOpen ? Mathf.Clamp(Screen.width * 0.25f, 280f, 340f) : 0f;
            var stageRect = new Rect(panelW, headerH, Screen.width - panelW, Screen.height - headerH);

            if (_storyBrowserOpen)
                DrawStoryBrowserPanel(new Rect(0f, headerH, panelW, Screen.height - headerH));

            if (_story == null || _story.Lines.Count == 0)
            {
                GUI.color = new Color(0.06f, 0.08f, 0.12f, 1f);
                GUI.DrawTexture(stageRect, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(new Rect(stageRect.x + 28f, stageRect.y + 32f, stageRect.width - 56f, 32f),
                          "Select a story from the left panel to begin.", UiTheme.Title);
                return;
            }

            StoryScript.Line line = _story.Lines[_storyAt];
            const float boxH = 166f;
            const float boxMarginBottom = 14f;

            // 1. Background + 2D character cast (strictly clipped to stageRect)
            _storyVisuals?.DrawStage(stageRect, line, boxH + boxMarginBottom);

            // 2. Top Stage HUD bar (left: browser toggle + location/title, right: reader tools)
            float hudY = stageRect.y + 8f;
            float leftX = stageRect.x + 12f;
            if (!_storyBrowserOpen)
            {
                var openBtn = new Rect(leftX, hudY, 96f, 26f);
                UiTheme.RegisterRect(openBtn);
                if (GUI.Button(openBtn, "☰ Stories", UiTheme.ButtonActive))
                    _storyBrowserOpen = true;
                leftX += 104f;
            }

            int storyId = StoryId(_storyName);
            var curEntry = _storyCatalog?.FindById(storyId);
            string loc = !string.IsNullOrEmpty(line.Location) ? line.Location : _storyVisuals?.Location;
            string epTitle = curEntry != null
                ? curEntry.DisplayTitle
                : (!string.IsNullOrEmpty(_story.Title) ? _story.Title : $"Story #{storyId}");
            string chipText = !string.IsNullOrEmpty(loc) ? $"[{loc}]  {epTitle}" : epTitle;

            float rightStripW = 368f;
            float chipW = Mathf.Max(140f, stageRect.xMax - 12f - rightStripW - leftX - 8f);
            var chipRect = new Rect(leftX, hudY, chipW, 26f);
            UiTheme.DrawStoryBox(chipRect);
            GUI.Label(new Rect(chipRect.x + 10f, chipRect.y, chipRect.width - 20f, chipRect.height),
                      chipText, UiTheme.StoryMeta);

            float rx = stageRect.xMax - 12f;
            rx -= 76f;
            if (GUI.Button(new Rect(rx, hudY, 76f, 26f), "← Back", UiTheme.Button))
            {
                ExitStory();
                return;
            }
            rx -= 60f;
            if (GUI.Button(new Rect(rx, hudY, 56f, 26f), "BG", UiTheme.Button))
                _storyVisuals?.CycleBackdrop(1);
            rx -= 68f;
            bool muted = _storyAudio != null && _storyAudio.Muted;
            if (GUI.Button(new Rect(rx, hudY, 64f, 26f), muted ? "Muted" : "Audio",
                           muted ? UiTheme.ButtonPink : UiTheme.Button))
            {
                if (_storyAudio != null) _storyAudio.Muted = !muted;
            }
            rx -= 64f;
            if (GUI.Button(new Rect(rx, hudY, 60f, 26f), _storyAuto ? "Auto ●" : "Auto",
                           _storyAuto ? UiTheme.ButtonActive : UiTheme.Button))
            {
                _storyAuto = !_storyAuto;
                _storyAutoWait = 0f;
            }
            rx -= 60f;
            if (GUI.Button(new Rect(rx, hudY, 56f, 26f), "Log",
                           _storyLogOpen ? UiTheme.ButtonActive : UiTheme.Button))
            {
                _storyLogOpen = !_storyLogOpen;
            }

            // Optional Backlog modal overlay
            if (_storyLogOpen)
            {
                DrawStoryBacklog(stageRect);
                return;
            }

            // 3. Dialogue Box anchored at bottom-center of stageRect
            float boxW = Mathf.Min(stageRect.width - 36f, 920f);
            var boxRect = new Rect(stageRect.x + (stageRect.width - boxW) * 0.5f,
                                   stageRect.yMax - boxH - boxMarginBottom,
                                   boxW, boxH);

            // 4. Interactive Choices (when present on this line)
            bool hasChoices = line.Choices != null && line.Choices.Count > 0;
            if (hasChoices)
            {
                float choiceW = Mathf.Min(boxW * 0.72f, 520f);
                const float choiceH = 40f;
                const float choiceGap = 10f;
                float totalH = line.Choices.Count * choiceH + (line.Choices.Count - 1) * choiceGap;
                float cy = boxRect.y - totalH - 42f;
                float cx = stageRect.x + (stageRect.width - choiceW) * 0.5f;

                for (int i = 0; i < line.Choices.Count; i++)
                {
                    var ch = line.Choices[i];
                    var cr = new Rect(cx, cy + i * (choiceH + choiceGap), choiceW, choiceH);
                    UiTheme.RegisterRect(cr);
                    if (GUI.Button(cr, ch.Text, UiTheme.StoryChoice))
                    {
                        SelectStoryChoice(ch);
                        return;
                    }
                }
            }

            // 5. Speaker Nameplate above the dialogue box
            if (!string.IsNullOrEmpty(line.Speaker))
            {
                var content = new GUIContent(line.Speaker);
                Vector2 sz = UiTheme.StorySpeaker.CalcSize(content);
                float nameW = Mathf.Clamp(sz.x + 12f, 110f, boxRect.width * 0.5f);
                var nameRect = new Rect(boxRect.x + 14f, boxRect.y - 31f, nameW, 30f);
                UiTheme.RegisterRect(nameRect);
                GUI.Label(nameRect, content, UiTheme.StorySpeaker);
                UiTheme.DrawBorder(nameRect);
            }

            // 6. Dialogue Box Body + Click-to-advance area
            UiTheme.DrawStoryBox(boxRect);

            var textArea = new Rect(boxRect.x + 20f, boxRect.y + 14f, boxRect.width - 40f, boxRect.height - 56f);
            GUI.Label(textArea, line.Text, UiTheme.StoryBody);
            if (!hasChoices && GUI.Button(textArea, GUIContent.none, GUIStyle.none))
            {
                AdvanceStoryLine();
                return;
            }

            // 7. Bottom Controls Strip inside Dialogue Box
            float ctrlY = boxRect.yMax - 34f;
            bool isLast = _storyAt >= _story.Lines.Count - 1;
            string bgmLabel = _storyAudio != null && !string.IsNullOrEmpty(_storyAudio.CurrentBgmName)
                ? Path.GetFileNameWithoutExtension(_storyAudio.CurrentBgmName)
                : "";
            string cueLabel = line.VoiceCue >= 0 ? $"♪ voice_{line.VoiceCue}" : "no voice";
            string infoLeft = $"[{_storyAt + 1} / {_story.Lines.Count}]   {cueLabel}" +
                              (bgmLabel.Length > 0 ? $"   ·   ♫ {bgmLabel}" : "") +
                              (isLast ? "   ·   End" : "");

            float btnStripW = 292f;
            GUI.Label(new Rect(boxRect.x + 20f, ctrlY + 3f, Mathf.Max(80f, boxRect.width - 40f - btnStripW), 22f),
                      infoLeft, UiTheme.Hint);

            float bx = boxRect.xMax - 16f;
            bx -= 92f;
            if (GUI.Button(new Rect(bx, ctrlY, 92f, 26f),
                           hasChoices ? "Choose ↑" : (isLast ? "Restart" : "Next ▶"),
                           hasChoices ? UiTheme.ButtonPink : UiTheme.ButtonActive))
            {
                if (isLast && !hasChoices) ShowStoryLine(0, pushHistory: true);
                else AdvanceStoryLine();
                return;
            }

            bx -= 104f;
            bool canReplay = _storyAudio != null && _storyAudio.HasCurrentVoice;
            if (GUI.Button(new Rect(bx, ctrlY, 100f, 26f),
                           canReplay ? "♪ Replay (R)" : "♪ No Voice",
                           canReplay ? UiTheme.Button : UiTheme.Tab))
            {
                if (canReplay) _storyAudio.ReplayVoice();
            }

            bx -= 86f;
            if (GUI.Button(new Rect(bx, ctrlY, 82f, 26f), "◀ Prev", UiTheme.Button))
            {
                PreviousStoryLine();
                return;
            }
        }

        void DrawStoryBrowserPanel(Rect panel)
        {
            UiTheme.DrawBox(panel, false);

            float x = panel.x + 8f;
            float w = panel.width - 16f;
            float y = panel.y + 8f;

            // Header row
            string countText = _storyCatalog != null
                ? $"Stories ({_filteredStories.Count} / {_storyCatalog.Entries.Count})"
                : "Stories";
            GUI.Label(new Rect(x, y, w - 58f, 22f), countText, UiTheme.Title);
            if (GUI.Button(new Rect(panel.xMax - 62f, y, 54f, 22f), "◀ Hide", UiTheme.Button))
            {
                _storyBrowserOpen = false;
                return;
            }
            y += 28f;

            // Search + Clear + Voiced-only toggle
            float clearW = string.IsNullOrEmpty(_storySearch) ? 0f : 24f;
            float voiceBtnW = 62f;
            float searchW = w - voiceBtnW - clearW - (clearW > 0f ? 8f : 4f);
            var searchRect = new Rect(x, y, searchW, 24f);
            string nextSearch = GUI.TextField(searchRect, _storySearch, UiTheme.SearchField);
            if (string.IsNullOrEmpty(nextSearch))
            {
                GUI.Label(new Rect(searchRect.x + 8f, searchRect.y + 1f, searchRect.width - 12f, searchRect.height - 2f),
                          "Search title, idol, or ID...", UiTheme.Hint);
            }
            if (nextSearch != _storySearch)
            {
                _storySearch = nextSearch;
                _storyBrowserScroll.y = 0f;
                RebuildStoryFilter();
            }
            float sx = x + searchW + 4f;
            if (clearW > 0f)
            {
                if (GUI.Button(new Rect(sx, y, clearW, 24f), "×", UiTheme.Button))
                {
                    _storySearch = "";
                    _storyBrowserScroll.y = 0f;
                    RebuildStoryFilter();
                }
                sx += clearW + 4f;
            }
            if (GUI.Button(new Rect(sx, y, voiceBtnW, 24f), _storyVoicedOnly ? "♪ Only" : "♪ All",
                           _storyVoicedOnly ? UiTheme.ButtonActive : UiTheme.Button))
            {
                _storyVoicedOnly = !_storyVoicedOnly;
                _storyBrowserScroll.y = 0f;
                RebuildStoryFilter();
            }
            y += 30f;

            // Category filter tabs (All / Main / Event / Idol / Mem / Extra)
            int catCount = StoryCatalog.CategoryLabels.Length;
            float catGap = 3f;
            float catW = (w - catGap * (catCount - 1)) / catCount;
            for (int i = 0; i < catCount; i++)
            {
                var kind = (StoryCatalog.CategoryKind)i;
                bool active = _storyCat == kind;
                if (GUI.Button(new Rect(x + i * (catW + catGap), y, catW, 24f),
                               StoryCatalog.CategoryLabels[i],
                               active ? UiTheme.TabActive : UiTheme.Tab))
                {
                    _storyCat = kind;
                    _storyBrowserScroll.y = 0f;
                    RebuildStoryFilter();
                }
            }
            y += 30f;

            // Virtualized story list
            var listRect = new Rect(x, y, w, panel.yMax - y - 24f);
            const float rowH = 44f;
            float totalH = Mathf.Max(1f, _filteredStories.Count * rowH);
            var contentRect = new Rect(0f, 0f, listRect.width - 16f, totalH);

            _storyBrowserScroll = GUI.BeginScrollView(listRect, _storyBrowserScroll, contentRect);
            int firstIdx = Mathf.Max(0, Mathf.FloorToInt(_storyBrowserScroll.y / rowH) - 1);
            int lastIdx = Mathf.Min(_filteredStories.Count - 1,
                                    Mathf.CeilToInt((_storyBrowserScroll.y + listRect.height) / rowH) + 1);
            int activeStoryId = StoryId(_storyName);

            for (int i = firstIdx; i <= lastIdx; i++)
            {
                StoryCatalog.Entry e = _filteredStories[i];
                var rowRect = new Rect(0f, i * rowH, contentRect.width, rowH - 2f);
                bool selected = e.StoryId == activeStoryId;

                if (!selected && (i & 1) == 1)
                    UiTheme.DrawRowStripe(rowRect);

                if (GUI.Button(rowRect, GUIContent.none, selected ? UiTheme.ListRowSelected : UiTheme.ListRow))
                {
                    GUIUtility.keyboardControl = 0;
                    OpenStoryByBundle(e.BundleName, 0);
                }

                string titleRow = $"[{e.CategoryTag}] {e.DisplayTitle}";
                GUI.Label(new Rect(rowRect.x + 6f, rowRect.y + 3f, rowRect.width - (e.HasVoice ? 26f : 12f), 20f),
                          titleRow, selected ? UiTheme.Title : UiTheme.StoryMeta);

                if (e.HasVoice)
                {
                    GUI.Label(new Rect(rowRect.xMax - 22f, rowRect.y + 4f, 18f, 18f), "♪", UiTheme.Section);
                }

                GUI.Label(new Rect(rowRect.x + 2f, rowRect.y + 22f, rowRect.width - 10f, 18f),
                          e.DisplaySub, UiTheme.StoryListSub);
            }
            GUI.EndScrollView();

            GUI.Label(new Rect(x, panel.yMax - 21f, w, 18f),
                      "Space/Click: Next · R: Replay · L: Log · Tab: Panel", UiTheme.Hint);
        }

        void DrawStoryBacklog(Rect stageRect)
        {
            float pad = 28f;
            var modal = new Rect(stageRect.x + pad, stageRect.y + 44f,
                                 stageRect.width - pad * 2f, stageRect.height - 64f);
            UiTheme.DrawBox(modal, true);

            GUI.Label(new Rect(modal.x + 14f, modal.y + 10f, modal.width - 120f, 24f),
                      $"Dialogue Backlog  ·  {_storyAt + 1} / {_story.Lines.Count}", UiTheme.Title);
            if (GUI.Button(new Rect(modal.xMax - 96f, modal.y + 8f, 84f, 24f), "Close (Esc)", UiTheme.ButtonActive))
            {
                _storyLogOpen = false;
                return;
            }

            var view = new Rect(modal.x + 12f, modal.y + 42f, modal.width - 24f, modal.height - 54f);
            float rowW = view.width - 18f;
            int count = _story.Lines.Count;
            const float entryH = 64f;
            var content = new Rect(0f, 0f, rowW, Mathf.Max(1f, count * entryH));

            _storyLogScroll = GUI.BeginScrollView(view, _storyLogScroll, content);
            int first = Mathf.Max(0, Mathf.FloorToInt(_storyLogScroll.y / entryH) - 1);
            int last = Mathf.Min(count - 1, Mathf.CeilToInt((_storyLogScroll.y + view.height) / entryH) + 1);

            for (int i = first; i <= last; i++)
            {
                var l = _story.Lines[i];
                var r = new Rect(0f, i * entryH, rowW, entryH - 4f);
                if (i == _storyAt)
                    UiTheme.DrawBox(r, false);
                else if ((i & 1) == 1)
                    UiTheme.DrawRowStripe(r);

                string head = $"#{i + 1}  " + (!string.IsNullOrEmpty(l.Speaker) ? l.Speaker : "(Narration)");
                GUI.Label(new Rect(r.x + 8f, r.y + 4f, r.width - 140f, 18f), head, UiTheme.Section);
                GUI.Label(new Rect(r.x + 8f, r.y + 22f, r.width - 140f, 36f), l.Text.Replace("\n", " "), UiTheme.Body);

                if (l.VoiceCue >= 0 && GUI.Button(new Rect(r.xMax - 128f, r.y + 16f, 58f, 24f), "♪ Play", UiTheme.Button))
                    _storyAudio?.PlayVoice(l.VoiceCue);

                if (GUI.Button(new Rect(r.xMax - 64f, r.y + 16f, 56f, 24f), "Go", UiTheme.ButtonActive))
                {
                    _storyLogOpen = false;
                    ShowStoryLine(i, pushHistory: true);
                }
            }
            GUI.EndScrollView();
        }

        void DrawFooterBar()
        {
            DrawFooterText("Right-drag: Orbit  ·  Shift/Mid-drag: Pan  ·  Wheel: Zoom  ·  Space: Play/Pause  ·  C: Cam  ·  H / Tab: Hide UI  ·  F9: Record  ·  F11: Fullscreen");
        }

        static void DrawFooterText(string text)
        {
            var bar = new Rect(0, Screen.height - 24f, Screen.width, 24f);
            UiTheme.DrawBox(bar, true);
            GUI.Label(new Rect(12f, Screen.height - 22f, Screen.width - 24f, 20f), text, UiTheme.Hint);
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
                    new Color(0.07f, 0.08f, 0.11f),
                    new Color(0.20f, 0.22f, 0.26f),
                    new Color(0.92f, 0.93f, 0.95f),
                    new Color(0.05f, 0.55f, 0.15f),
                    Color.black,
                };
                _cam.backgroundColor = bgs[_bgPreset % bgs.Length];
            }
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
                "| Metric | Measured |\n|---|---|\n" +
                $"| Warm model load | {swWarm.ElapsedMilliseconds} ms |\n" +
                $"| Interactive FPS (60 frames) | {fps:F1} |\n" +
                $"| Total allocated memory | {memMb} MB |\n");
            Application.Quit();
        }

        void SetHideUi(bool hide)
        {
            _hideUi = hide;
            if (hide) _hideUiHintUntil = Time.unscaledTime + 2.5f;
        }

        void ToggleRecording()
        {
            if (_recorder != null && _recorder.IsRecording)
                StopRecording();
            else
                StartRecording();
        }

        void StartFullMvRecording()
        {
            if (_cam == null) { _status = "record: no camera"; return; }
            if (_live == null || _live.Songs.Count == 0) { _status = "record: no Live MV songs available"; return; }
            _recorder ??= new VideoRecorder();
            if (_recorder.IsRecording) return;

            // Ensure we are in Live MV mode with a loaded song.
            if (_live.Current == null)
            {
                _leftTab = 1;
                var pick = _filteredSongs.Count > 0 ? _live.Songs[_filteredSongs[0]]
                    : (_live.Songs.FirstOrDefault(s => HasSongAudio(s.MusicId)) ?? _live.Songs[0]);
                if (pick != null) StartSong(pick.Id);
            }
            if (_live.Current == null) { _status = "record: could not start Live MV"; return; }

            _recSavedLoop = _live.Loop;
            _live.Loop = false;
            _live.Speed = 1f;
            _live.Seek(0f);
            _live.Resume();
            _liveEffects?.Tick(0f, true);
            TickLiveFaces(0f);
            SyncLiveFrameVisuals(0f);
            _audio?.Sync(true, 0f, 1f);

            string recDir = Path.Combine(ViewerPaths.Root, "work", "recordings");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string outPath = Path.Combine(recDir, $"live_{_live.Current.Id:D4}_full_{stamp}.mp4");
            StartRecording(outPath, fullMv: true);
            if (_recorder == null || !_recorder.IsRecording)
                _live.Loop = _recSavedLoop;
        }

        void StartRecording(string customPath = null, int? fpsOverride = null, int? widthOverride = null, int? heightOverride = null, bool fullMv = false)
        {
            if (_cam == null) { _status = "record: no camera"; return; }
            _recorder ??= new VideoRecorder();
            if (_recorder.IsRecording) return;

            int fps = fpsOverride ?? _recordFps;
            int w = widthOverride ?? (_record1080p ? 1920 : 1280);
            int h = heightOverride ?? (_record1080p ? 1080 : 720);

            string outPath = customPath;
            if (string.IsNullOrEmpty(outPath))
            {
                string recDir = Path.Combine(ViewerPaths.Root, "work", "recordings");
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string stem = _live?.Current != null
                    ? $"live_{_live.Current.Id:D4}_clip_{stamp}"
                    : $"idol_{_builder?.CharaId ?? "scene"}_{_builder?.DressId ?? "0001"}_{stamp}";
                outPath = Path.Combine(recDir, stem + ".mp4");
            }

            string audioPath = null;
            float audioOffset = 0f;
            if (_live?.Current != null && (_live.Playing || fullMv || !string.IsNullOrEmpty(customPath)) &&
                Mathf.Abs(_live.Speed - 1f) < 0.05f)
            {
                string cand = AudioPlayer.PathFor(_live.Current.MusicId);
                if (File.Exists(cand))
                {
                    audioPath = cand;
                    audioOffset = fullMv ? 0f : Mathf.Max(0f, _live.Time);
                }
            }

            if (_recorder.Start(_cam, outPath, w, h, fps, audioPath, audioOffset, useFixedTimestep: false))
            {
                _recordingFullMv = fullMv;
                _status = fullMv
                    ? $"Recording Full MV {w}x{h} @{fps}fps -> {Path.GetFileName(_recorder.OutputPath)} (auto-stops at {FormatClock(_live.Length)})"
                    : $"Recording Clip {w}x{h} @{fps}fps -> {Path.GetFileName(_recorder.OutputPath)} (F9 to stop)";
            }
            else
            {
                _recordingFullMv = false;
                _status = $"Record failed: {_recorder.LastError}";
            }
        }

        void StopRecording()
        {
            if (_recorder == null || !_recorder.IsRecording) return;
            bool wasFull = _recordingFullMv;
            _recordingFullMv = false;
            if (wasFull && _live != null) _live.Loop = _recSavedLoop;
            bool ok = _recorder.Stop(out string path, out string err);
            _status = ok
                ? $"Recorded {(wasFull ? "Full MV" : "Clip")} {_recorder.FrameCount}f ({_recorder.ElapsedSeconds:F1}s{(_recorder.HasMuxedAudio ? " +audio" : "")}) -> {path}"
                : $"Recording failed: {err}";
            if (ok && !_cliRecordingActive && !string.IsNullOrEmpty(path))
                RevealInExplorer(path);
        }

        IEnumerator CaptureRecording()
        {
            _cliRecordingActive = true;
            yield return null;
            yield return null;

            int fps = Mathf.Clamp(_recordCliFps, 10, 120);
            int totalFrames = Mathf.Max(1, Mathf.RoundToInt(_recordSecs * fps));
            bool isLive = _live?.Current != null;
            float startTime = isLive ? Mathf.Max(0f, _wantSeek >= 0f ? _wantSeek : 0f) : 0f;

            if (isLive)
            {
                _audio?.Stop();
                if (_recordCliRealtime)
                {
                    _live.Speed = 1f;
                    _live.Seek(startTime);
                    _live.Resume();
                }
                else
                {
                    _live.Pause();
                    _live.Seek(startTime);
                }
                _liveEffects?.Tick(startTime, true);
                TickLiveFaces(startTime);
                yield return null;
                SyncLiveFrameVisuals(startTime);
            }

            _recorder ??= new VideoRecorder();
            string audioPath = null;
            if (isLive)
            {
                string cand = AudioPlayer.PathFor(_live.Current.MusicId);
                if (File.Exists(cand)) audioPath = cand;
            }

            bool fixedStep = !_recordCliRealtime;
            if (!_recorder.Start(_cam, _recordPath, _recordCliW, _recordCliH, fps, audioPath, startTime, useFixedTimestep: fixedStep))
            {
                Debug.LogError($"[record-cli] start failed: {_recorder.LastError}");
                _cliRecordingActive = false;
                Application.Quit();
                yield break;
            }

            if (_recordCliRealtime)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int renderFrames = 0;
                while (sw.Elapsed.TotalSeconds < _recordSecs)
                {
                    yield return new WaitForEndOfFrame();
                    renderFrames++;
                    if (!_recorder.CaptureFrame())
                        break;
                }
                sw.Stop();
                double measuredFps = renderFrames / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                Debug.Log($"[record-cli] realtime renderFrames={renderFrames} wall={sw.Elapsed.TotalSeconds:F2}s fps={measuredFps:F1}");
            }
            else
            {
                float baseYaw = _yaw;
                for (int f = 0; f < totalFrames; f++)
                {
                    if (isLive)
                    {
                        float t = startTime + (float)f / fps;
                        _live.Seek(t);
                        _liveEffects?.Tick(t, true);
                        TickLiveFaces(t);
                        yield return null;
                        SyncLiveFrameVisuals(t);
                    }
                    else
                    {
                        _yaw = baseYaw + (360f * f / Mathf.Max(1, totalFrames));
                        PlaceCamera();
                        yield return null;
                    }

                    if (!_recorder.CaptureFrame())
                        break;
                }
            }

            bool ok = _recorder.Stop(out string finalPath, out string err);
            Debug.Log($"[record-cli] {(ok ? "wrote" : "FAILED")} {finalPath ?? _recordPath} frames={_recorder.FrameCount} audio={_recorder.HasMuxedAudio} err={err ?? ""}");
            _cliRecordingActive = false;
            yield return null;
            Application.Quit();
        }

        static void OpenFolder(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                Directory.CreateDirectory(dir);
                string full = Path.GetFullPath(dir);
                if (Path.DirectorySeparatorChar == '\\')
                {
                    string winDir = full.Replace('/', '\\');
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{winDir}\"",
                        UseShellExecute = false,
                    });
                }
                else
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = full,
                        UseShellExecute = true,
                    });
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[viewer] open folder {dir}: {e.Message}");
            }
        }

        static void RevealInExplorer(string fileOrDir)
        {
            try
            {
                if (string.IsNullOrEmpty(fileOrDir)) return;
                string full = Path.GetFullPath(fileOrDir);
                if (File.Exists(full))
                {
                    if (Path.DirectorySeparatorChar == '\\')
                    {
                        string winPath = full.Replace('/', '\\');
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"/select,\"{winPath}\"",
                            UseShellExecute = false,
                        });
                    }
                    else
                    {
                        OpenFolder(Path.GetDirectoryName(full));
                    }
                }
                else
                {
                    OpenFolder(Directory.Exists(full) ? full : Path.GetDirectoryName(full));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[viewer] reveal in explorer {fileOrDir}: {e.Message}");
            }
        }

        void ExportCurrentModel(string format)
        {
            if (!ResolveExportTarget(out var exportRoot, out var stem, out var exportFace))
            { _status = "export: no model loaded"; return; }
            string dir = Path.Combine(ViewerPaths.Root, "work", "export_viewer", stem);
            string path, err;
            bool ok;
            switch ((format ?? "glb").ToLowerInvariant())
            {
                case "glb":
                    ok = ModelExporter.ExportGlb(exportRoot, dir, stem, out path, out err, exportFace);
                    break;
                case "gltf":
                    ok = ModelExporter.ExportGltf(exportRoot, dir, stem, out path, out err, exportFace);
                    break;
                case "fbx":
                    ok = ModelExporter.ExportFbxAscii(exportRoot, dir, stem, out path, out err, exportFace);
                    break;
                case "obj":
                    ok = ModelExporter.ExportObj(exportRoot, dir, stem, out path, out err);
                    break;
                default:
                    ok = false; path = null; err = "unknown format: " + format;
                    break;
            }
            _status = ok ? $"Exported {format.ToUpperInvariant()} -> {path}" : $"Export failed: {err}";
        }

        IEnumerator CaptureWithGui()
        {
            if (!string.IsNullOrEmpty(_switchSong) && int.TryParse(_switchSong, out int nextSongId))
            {
                yield return new WaitForSeconds(0.5f);
                StartSong(nextSongId);
            }
            yield return new WaitForSeconds(_captureWait);
            if (_leftTab == 2 || _gameDataModalOpen)
            {
                EnsureModelsBootstrapped();
                float deadline = Time.realtimeSinceStartup + 25f;
                while (AreModelScansBusy() && Time.realtimeSinceStartup < deadline)
                {
                    PollModelTasks();
                    yield return null;
                }
                for (int f = 0; f < 16; f++) yield return null; // allow portraits to finish progressive load
            }
            yield return new WaitForEndOfFrame();
            string clocks = $"liveTime={_live?.Time:F3}s playing={_live?.Playing} audio={_audio?.Status}";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_shotGui)));
            bool ok = true;
            if (_hideUi && _live?.Current != null)
                ok = SavePng(_shotGui, Screen.width, Screen.height);
            else
            {
                var active = RenderTexture.active;
                var tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
                try
                {
                    RenderTexture.active = null;
                    tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
                    File.WriteAllBytes(_shotGui, tex.EncodeToPNG());
                }
                finally
                {
                    RenderTexture.active = active;
                    Destroy(tex);
                }
            }
            Debug.Log($"[shot-gui] {(ok ? "wrote" : "FAILED")} {_shotGui} ({clocks})");
            yield return new WaitForSeconds(0.15f);
            Application.Quit();
        }

        IEnumerator Capture()
        {
            yield return new WaitForSeconds(0.4f);

            if (_live?.Current != null)
                SyncLiveFrameVisuals(_live.Time);

            bool ok = SavePng(_shot);
            Debug.Log($"[shot] {(ok ? "wrote" : "FAILED")} {_shot}");

            yield return new WaitForSeconds(0.2f);
            Application.Quit();
        }
    }
}
