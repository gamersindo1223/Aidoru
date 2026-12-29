using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace CGSSViewer.App
{
    public sealed partial class ViewerApp
    {
        enum GuestKind { None, Uma, GmdlPackage, GmdlCustom, Sekai }

        struct GuestChoice
        {
            public GuestKind Kind;
            public string GameKey;
            public string GameTag;
            public string Root;
            public string AuxRoot;
            public string Id;
            public string DisplayName;
            public string ColorSetId;
        }

        sealed class UmaCharaGroup
        {
            public string CharacterId;
            public string CharacterName;
            public bool HasPortrait;
            public UmaModels.Entry[] Outfits;
            public int PersonalCount;
        }

        sealed class PendingScan
        {
            public string Key;
            public int Generation;
            public Task Task;
            public Action Apply;
        }

        static readonly string[] ExternalGmdlGameKeys = { "genshin", "honkai", "wuwa", "silver-palace", "zzz" };

        static readonly (string key, string shortLabel, string title)[] ModelGameTabs =
        {
            ("uma", "Uma", "Uma Musume"),
            ("genshin", "GI", "Genshin Impact"),
            ("honkai", "HSR", "Honkai: Star Rail"),
            ("wuwa", "WuWa", "Wuthering Waves"),
            ("silver-palace", "SP", "Silver Palace"),
            ("zzz", "ZZZ", "Zenless Zone Zero"),
            ("pjsk", "SEKAI", "Project SEKAI"),
            ("custom", "Custom", "Custom / Loose GMDL"),
        };

        readonly GuestRig[] _guests = new GuestRig[5];
        readonly GuestChoice[] _models = new GuestChoice[5];
        string _activeGameKey = "uma";
        string _gameDataSelectedKey = "uma";
        bool _gameDataModalOpen;
        bool _showHexKeys;
        bool _springs = true, _lips = true, _guestShadows = true;
        bool _modelsBootstrapped;
        int _modelSlot;
        bool _umaPersonalOnly;
        float _guestStageTint = 1.0f;

        // Per-game dedicated location fields (UmaViewer CustomGameData style)
        string _umaConfigField = "";
        string _umaFolder = "";
        string _umaCatalogRoot = "";
        string _hexDbBase = "", _hexDbKey = "", _hexGlobalDbKey = "", _hexAbKey = "";
        string _customGmdlFolder = "";
        string _customGmdlRoot = "";
        string _sekaiDataFolder = "";
        string _sekaiAssetsFolder = "";
        readonly Dictionary<string, string> _gameDataField = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _gameAssetsField = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _gameStatusText = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> _scanGen = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, PendingScan> _activeScans = new(StringComparer.OrdinalIgnoreCase);

        string _filter = "", _outfitFilter = "", _modelMessage = "";
        string _selectedUmaChara;
        string _gmdlTagFilter = "ALL";
        string[] _customCatalog = Array.Empty<string>();
        UmaModels.Entry[] _umaEntries = Array.Empty<UmaModels.Entry>();
        UmaCharaGroup[] _umaGroups = Array.Empty<UmaCharaGroup>();
        readonly Dictionary<string, UmaCharaGroup> _umaGroupById = new(StringComparer.Ordinal);
        readonly Dictionary<string, Texture2D> _umaPortraits = new(StringComparer.Ordinal);
        readonly Dictionary<string, Texture2D> _gmdlPortraits = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, ExternalModelCatalog.GmdlScanResult> _gmdlScans = new(StringComparer.OrdinalIgnoreCase);
        SekaiModels.Entry[] _sekaiEntries = Array.Empty<SekaiModels.Entry>();

        CancellationTokenSource _importCts;
        Task<string> _importTask;
        string _importGameKey, _importDisplayName;
        int _importSlot;
        int _importSlotGen;
        readonly int[] _slotSelectionGen = new int[5];
        bool _importCancelling;

        CancellationTokenSource _iconExtractCts;
        readonly HashSet<string> _nativeIconExtractStarted = new(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentQueue<string> _nativeIconExtractDone = new();

        int _portraitFrame = -1;
        int _portraitLoadsThisFrame;
        Vector2 _modelScroll, _outfitScroll, _colorSetScroll;

        const string PrefUmaConfig = "UmaConfigPath";
        const string PrefUmaData = "UmaData";
        const string PrefCustomGmdl = "GmdlData";
        const string PrefSekaiData = "SekaiData";
        const string PrefSekaiAssets = "SekaiAssets";
        const string PrefSavedFormation = "AidoruSavedFormation_v1";

        [Serializable]
        sealed class SavedGuestSlot
        {
            public int Kind;
            public string GameKey, GameTag, Root, AuxRoot, Id, DisplayName, ColorSetId;
        }

        [Serializable]
        sealed class SavedFormation
        {
            public bool UnitMode = true;
            public bool AutoCast = true;
            public string[] UnitHeads = new string[5];
            public SavedGuestSlot[] Slots = new SavedGuestSlot[5];
        }

        SavedFormation _restoredFormation;

        void SaveStageFormation()
        {
            try
            {
                var data = new SavedFormation
                {
                    UnitMode = _unitMode,
                    AutoCast = _autoCast,
                    UnitHeads = new string[5],
                    Slots = new SavedGuestSlot[5],
                };
                for (int i = 0; i < 5; i++)
                {
                    data.UnitHeads[i] = _unitHeads[i] ?? "";
                    var m = _models[i];
                    data.Slots[i] = new SavedGuestSlot
                    {
                        Kind = (int)m.Kind,
                        GameKey = m.GameKey ?? "",
                        GameTag = m.GameTag ?? "",
                        Root = m.Root ?? "",
                        AuxRoot = m.AuxRoot ?? "",
                        Id = m.Id ?? "",
                        DisplayName = m.DisplayName ?? "",
                        ColorSetId = m.ColorSetId ?? "",
                    };
                }
                PlayerPrefs.SetString(PrefSavedFormation, JsonUtility.ToJson(data));
                PlayerPrefs.Save();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[formation] save skipped: " + e.Message);
            }
        }

        void PrepareRestoredStageFormation()
        {
            _restoredFormation = null;
            if (HasCommandModelArgs()) return;
            if (!string.IsNullOrEmpty(_wantChara) || !string.IsNullOrEmpty(_wantCostume) ||
                !string.IsNullOrEmpty(_shot) || !string.IsNullOrEmpty(_shotGui) ||
                !string.IsNullOrEmpty(_recordPath) || !string.IsNullOrEmpty(_facesDir) ||
                !string.IsNullOrEmpty(_accsDir) || !string.IsNullOrEmpty(_multiSeekSpec) ||
                !string.IsNullOrEmpty(_livesDir) || !string.IsNullOrEmpty(_benchOut))
                return;

            string json = PlayerPrefs.GetString(PrefSavedFormation, "");
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                var saved = JsonUtility.FromJson<SavedFormation>(json);
                if (saved == null) return;

                // Ensure Uma runtime config is initialized before attaching any saved Uma slot.
                string savedUmaCfg = PlayerPrefs.GetString(PrefUmaConfig, "");
                if (string.IsNullOrWhiteSpace(savedUmaCfg) || !File.Exists(savedUmaCfg))
                    savedUmaCfg = UmaModels.DetectDefaultConfigPath() ?? "";
                if (!string.IsNullOrWhiteSpace(savedUmaCfg))
                    UmaModels.SetRuntimeConfigPath(savedUmaCfg);

                bool anySlot = false;
                if (saved.Slots != null)
                {
                    for (int i = 0; i < Mathf.Min(5, saved.Slots.Length); i++)
                    {
                        var s = saved.Slots[i];
                        if (s == null || s.Kind <= 0 || string.IsNullOrEmpty(s.Id)) continue;
                        var kind = (GuestKind)s.Kind;
                        bool valid = kind switch
                        {
                            GuestKind.GmdlPackage => !string.IsNullOrEmpty(s.Root) && Directory.Exists(s.Root) && GmdlModels.IsPackageDirectory(s.Root),
                            GuestKind.GmdlCustom => !string.IsNullOrEmpty(s.Root) && Directory.Exists(s.Root),
                            GuestKind.Sekai => !string.IsNullOrEmpty(s.Root) && Directory.Exists(s.Root) && !string.IsNullOrEmpty(s.AuxRoot) && Directory.Exists(s.AuxRoot),
                            GuestKind.Uma => !string.IsNullOrEmpty(s.Root) && Directory.Exists(s.Root),
                            _ => false,
                        };
                        if (!valid) continue;
                        _models[i] = new GuestChoice
                        {
                            Kind = kind,
                            GameKey = s.GameKey,
                            GameTag = s.GameTag,
                            Root = s.Root,
                            AuxRoot = s.AuxRoot,
                            Id = s.Id,
                            DisplayName = s.DisplayName,
                            ColorSetId = s.ColorSetId,
                        };
                        anySlot = true;
                    }
                }
                _restoredFormation = saved;
                if (anySlot)
                    Debug.Log("[formation] Restored saved Stage Formation cast.");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[formation] restore skipped: " + e.Message);
            }
        }

        void ApplyRestoredUnitHeads()
        {
            var saved = _restoredFormation;
            _restoredFormation = null;
            if (saved == null) return;
            _unitMode = saved.UnitMode;
            _autoCast = saved.AutoCast;
            if (saved.UnitHeads != null)
            {
                for (int i = 0; i < Mathf.Min(5, saved.UnitHeads.Length); i++)
                {
                    if (!string.IsNullOrEmpty(saved.UnitHeads[i]))
                        _unitHeads[i] = saved.UnitHeads[i];
                }
            }
        }

        void ReleaseModelPortraits()
        {
            CancelModelImport();
            try { _iconExtractCts?.Cancel(); } catch { }
            _iconExtractCts?.Dispose();
            _iconExtractCts = null;
            SekaiModels.UnloadPortraits();
            foreach (var tex in _umaPortraits.Values) if (tex) Destroy(tex);
            _umaPortraits.Clear();
            foreach (var tex in _gmdlPortraits.Values) if (tex) Destroy(tex);
            _gmdlPortraits.Clear();
        }

        void CancelModelImport()
        {
            if (_importTask == null) return;
            _importCancelling = true;
            try { _importCts?.Cancel(); } catch { }
            _modelMessage = "Cancelling import...";
        }

        void RemoveGuest(int slot)
        {
            _guests[slot]?.Dispose();
            _guests[slot] = null;
        }

        bool AreModelScansBusy() => _activeScans.Count > 0;

        bool IsGameScanning(string gameKey) => _activeScans.ContainsKey(gameKey);

        void AttachGuest(int slot, CharacterBuilder builder)
        {
            var choice = _models[slot];
            if (choice.Kind == GuestKind.None || choice.Id == null || builder?.Body == null) return;
            try
            {
                GameObject go = choice.Kind switch
                {
                    GuestKind.Uma => UmaModels.Load(choice.Root, choice.Id, choice.ColorSetId),
                    GuestKind.GmdlPackage => GmdlModels.LoadPackage(choice.Root),
                    GuestKind.GmdlCustom => GmdlModels.Load(choice.Root, choice.Id),
                    GuestKind.Sekai => SekaiModels.Load(choice.Root, choice.AuxRoot, choice.Id),
                    _ => null,
                };
                if (!go) return;
                bool isUma = choice.Kind == GuestKind.Uma;
                try { _guests[slot] = new GuestRig(builder, go, isUma); }
                catch { Destroy(go); throw; }
                if (isUma && string.IsNullOrEmpty(_models[slot].ColorSetId))
                    _models[slot].ColorSetId = _guests[slot].CurrentColorSetId;
                Debug.Log($"[models] slot {slot + 1}: [{choice.GameTag}] {choice.DisplayName ?? choice.Id} {_guests[slot].Summary}");
            }
            catch (Exception e)
            {
                _models[slot] = default;
                _modelMessage = $"Slot {slot + 1}: {e.Message}";
                Debug.LogWarning("[models] " + _modelMessage);
            }
        }

        void ChooseGuest(int slot, GuestChoice choice)
        {
            if (slot >= 0 && slot < _slotSelectionGen.Length) _slotSelectionGen[slot]++;
            _models[slot] = choice;
            _autoCast = false;
            _unitMode |= slot > 0;
            _modelMessage = choice.Kind == GuestKind.None
                ? $"Slot {slot + 1}: CGSS (native)"
                : $"Slot {slot + 1}: [{choice.GameTag}] {choice.DisplayName ?? choice.Id}";
            if (slot == 0 && _idolAt >= 0)
            {
                var song = _live?.Current;
                float at = _live?.Time ?? 0;
                bool playing = _live != null && _live.Playing;
                LoadIdol(_idolAt, _costumeAt);
                if (song != null && _live.Current != null)
                {
                    _live.Seek(at);
                    if (!playing) _live.Pause();
                    _liveEffects?.Tick(at, playing);
                    TickLiveFaces(at);
                    SyncLiveFrameVisuals(at);
                }
            }
            else if (_live?.Current != null) StartSong(_live.Current.Id, keepPlayback: true);
            SaveStageFormation();
        }

        void ClearAllGuests()
        {
            bool any = false;
            for (int i = 0; i < _models.Length; i++)
            {
                if (_models[i].Kind != GuestKind.None) any = true;
                _models[i] = default;
                RemoveGuest(i);
            }
            _modelMessage = "Restored all slots to CGSS";
            SaveStageFormation();
            if (!any) return;
            if (_live?.Current != null) StartSong(_live.Current.Id, keepPlayback: true);
            else if (_idolAt >= 0) LoadIdol(_idolAt, _costumeAt);
        }

        void EnsureModelsBootstrapped()
        {
            if (_modelsBootstrapped) return;
            _modelsBootstrapped = true;

            _umaConfigField = PlayerPrefs.GetString(PrefUmaConfig, "");
            if (string.IsNullOrWhiteSpace(_umaConfigField) || !File.Exists(_umaConfigField))
                _umaConfigField = UmaModels.DetectDefaultConfigPath() ?? "";
            if (!string.IsNullOrWhiteSpace(_umaConfigField))
                UmaModels.SetRuntimeConfigPath(_umaConfigField);

            // 1. Uma Musume
            _umaFolder = PlayerPrefs.GetString(PrefUmaData, "");
            if (string.IsNullOrWhiteSpace(_umaFolder) || !Directory.Exists(_umaFolder))
                _umaFolder = UmaModels.DetectDefaultDataFolder() ?? "";
            if (!string.IsNullOrWhiteSpace(_umaFolder) && Directory.Exists(_umaFolder))
                StartUmaScanAsync(refresh: false, savePrefs: false);
            else
                _gameStatusText["uma"] = GameHint("uma");

            // 2. Multi-game direct-import GMDL sources (Genshin, HSR, WuWa, Silver Palace, ZZZ)
            foreach (string gk in ExternalGmdlGameKeys)
            {
                string savedData = PlayerPrefs.GetString("ModelData_" + gk, "");
                string savedAssets = PlayerPrefs.GetString("ModelAssets_" + gk, "");
                var resolved = ExternalModelCatalog.ResolvePaths(gk, _umaConfigField, savedData, savedAssets);
                _gameDataField[gk] = !string.IsNullOrWhiteSpace(savedData) ? savedData : resolved.DataDir;
                _gameAssetsField[gk] = !string.IsNullOrWhiteSpace(savedAssets) ? savedAssets : resolved.AssetsDir;
                StartGmdlScanAsync(gk, savePrefs: false);
            }

            // 3. Project SEKAI
            _sekaiDataFolder = PlayerPrefs.GetString(PrefSekaiData, "");
            _sekaiAssetsFolder = PlayerPrefs.GetString(PrefSekaiAssets, "");
            var pjskPaths = ExternalModelCatalog.ResolvePaths("pjsk", _umaConfigField, _sekaiDataFolder, _sekaiAssetsFolder);
            if (string.IsNullOrWhiteSpace(_sekaiDataFolder)) _sekaiDataFolder = pjskPaths.DataDir;
            if (string.IsNullOrWhiteSpace(_sekaiAssetsFolder)) _sekaiAssetsFolder = pjskPaths.AssetsDir;
            StartSekaiScanAsync(savePrefs: false);

            // 4. Custom GMDL folder
            _customGmdlFolder = PlayerPrefs.GetString(PrefCustomGmdl, "");
            if (!string.IsNullOrWhiteSpace(_customGmdlFolder) && Directory.Exists(_customGmdlFolder))
                StartCustomGmdlScanAsync(savePrefs: false);
            else
                _gameStatusText["custom"] = GameHint("custom");
        }

        int ReadyCountFor(string gameKey) => gameKey switch
        {
            "uma" => _umaGroups.Length,
            "pjsk" => _sekaiEntries.Length,
            "custom" => _customCatalog.Length,
            _ => _gmdlScans.TryGetValue(gameKey, out var s)
                ? (s.CanImport ? s.Ready.Length + s.Uncached.Length : s.Ready.Length)
                : 0,
        };

        int NextGen(string key)
        {
            int g = (_scanGen.TryGetValue(key, out int cur) ? cur : 0) + 1;
            _scanGen[key] = g;
            return g;
        }

        void StartUmaScanAsync(bool refresh, bool savePrefs)
        {
            string folder = (_umaFolder ?? "").Trim().Trim('"');
            string config = (_umaConfigField ?? "").Trim().Trim('"');
            string dbBase = _hexDbBase, dbKey = _hexDbKey, gDbKey = _hexGlobalDbKey, abKey = _hexAbKey;

            if (savePrefs)
            {
                PlayerPrefs.SetString(PrefUmaConfig, config);
                PlayerPrefs.SetString(PrefUmaData, folder);
                PlayerPrefs.Save();
            }

            if (string.IsNullOrWhiteSpace(folder))
            {
                _umaEntries = Array.Empty<UmaModels.Entry>();
                _umaGroups = Array.Empty<UmaCharaGroup>();
                _umaGroupById.Clear();
                _gameStatusText["uma"] = GameHint("uma");
                return;
            }

            int gen = NextGen("uma");
            _gameStatusText["uma"] = "Scanning umamusume db...";
            if (_activeGameKey == "uma") _modelMessage = _gameStatusText["uma"];

            UmaModels.Entry[] entries = null;
            string resolvedRoot = null;
            Exception error = null;

            var task = Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(folder))
                        throw new DirectoryNotFoundException("Folder not found: " + folder);
                    if (config.Length > 0 && (!config.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !File.Exists(config)))
                        throw new FileNotFoundException("Config.json not found: " + config);
                    UmaModels.SetRuntimeConfigPath(config);
                    UmaModels.SetRuntimeHexKeys(dbBase, dbKey, gDbKey, abKey);
                    resolvedRoot = Path.GetFullPath(folder);
                    entries = UmaModels.Catalog(resolvedRoot, refresh);
                }
                catch (Exception e) { error = e; }
            });

            _activeScans["uma"] = new PendingScan
            {
                Key = "uma",
                Generation = gen,
                Task = task,
                Apply = () =>
                {
                    if (error != null)
                    {
                        _umaEntries = Array.Empty<UmaModels.Entry>();
                        _umaGroups = Array.Empty<UmaCharaGroup>();
                        _umaGroupById.Clear();
                        _gameStatusText["uma"] = error.Message;
                        if (_activeGameKey == "uma") _modelMessage = error.Message;
                        return;
                    }
                    _umaCatalogRoot = resolvedRoot;
                    _umaEntries = entries ?? Array.Empty<UmaModels.Entry>();
                    BuildUmaGroups();
                    _gameStatusText["uma"] = $"{_umaGroups.Length} characters · {_umaEntries.Length} outfits ready.";
                    if (_activeGameKey == "uma") _modelMessage = $"Uma: {_umaGroups.Length} chars · {_umaEntries.Length} outfits";
                },
            };
        }

        void StartGmdlScanAsync(string gameKey, bool savePrefs)
        {
            string dataOv = _gameDataField.TryGetValue(gameKey, out var d) ? (d ?? "").Trim().Trim('"') : "";
            string assetsOv = _gameAssetsField.TryGetValue(gameKey, out var a) ? (a ?? "").Trim().Trim('"') : "";
            string cfg = (_umaConfigField ?? "").Trim().Trim('"');

            if (savePrefs)
            {
                PlayerPrefs.SetString("ModelData_" + gameKey, dataOv);
                PlayerPrefs.SetString("ModelAssets_" + gameKey, assetsOv);
                PlayerPrefs.Save();
            }

            int gen = NextGen(gameKey);
            _gameStatusText[gameKey] = "Scanning " + GameTitle(gameKey) + "...";

            ExternalModelCatalog.GmdlScanResult scan = null;
            Exception error = null;

            var task = Task.Run(() =>
            {
                try { scan = ExternalModelCatalog.ScanGmdlGame(gameKey, cfg, dataOv, assetsOv); }
                catch (Exception e) { error = e; }
            });

            _activeScans[gameKey] = new PendingScan
            {
                Key = gameKey,
                Generation = gen,
                Task = task,
                Apply = () =>
                {
                    if (error != null)
                    {
                        _gameStatusText[gameKey] = error.Message;
                        if (_activeGameKey == gameKey) _modelMessage = error.Message;
                        return;
                    }
                    _gmdlScans[gameKey] = scan;
                    if (string.IsNullOrWhiteSpace(dataOv) && !string.IsNullOrWhiteSpace(scan.Paths?.DataDir))
                        _gameDataField[gameKey] = scan.Paths.DataDir;
                    if (string.IsNullOrWhiteSpace(assetsOv) && !string.IsNullOrWhiteSpace(scan.Paths?.AssetsDir))
                        _gameAssetsField[gameKey] = scan.Paths.AssetsDir;

                    if (scan.Ready.Length == 0 && scan.Uncached.Length == 0)
                        _gameStatusText[gameKey] = scan.CanBuildCatalog
                            ? "Game folder detected — click Index Game Package to list all characters."
                            : "No packages found. " + GameHint(gameKey);
                    else if (scan.CanImport && scan.Uncached.Length > 0)
                        _gameStatusText[gameKey] = $"{scan.Ready.Length + scan.Uncached.Length} characters ready ({scan.Ready.Length} cached, {scan.Uncached.Length} direct from package).";
                    else if (scan.Uncached.Length > 0)
                        _gameStatusText[gameKey] = $"{scan.Ready.Length} cached, {scan.Uncached.Length} in catalog (set Game Data folder for direct import).";
                    else
                        _gameStatusText[gameKey] = $"{scan.Ready.Length} cached models ready.";

                    if (_activeGameKey == gameKey)
                    {
                        int total = scan.CanImport ? scan.Ready.Length + scan.Uncached.Length : scan.Ready.Length;
                        _modelMessage = $"{ExternalModelCatalog.ShortTag(gameKey)}: {total} characters ({scan.Ready.Length} cached)";
                    }

                    // Auto-extract native character icons in the background when missing.
                    MaybeStartNativeIconExtract(gameKey, scan);
                },
            };
        }

        void MaybeStartNativeIconExtract(string gameKey, ExternalModelCatalog.GmdlScanResult scan)
        {
            if (scan == null || !scan.CanImport || !ExternalModelCatalog.SupportsNativeIcons(gameKey)) return;
            if (string.IsNullOrEmpty(scan.CatalogPath)) return;
            int totalChars = scan.Ready.Length + scan.Uncached.Length;
            if (totalChars <= 0) return;

            string portraitsDir = ExternalModelCatalog.PortraitsCacheDir(gameKey);
            if (string.IsNullOrEmpty(portraitsDir) && !string.IsNullOrEmpty(scan.ImportCacheDir))
                portraitsDir = Path.Combine(scan.ImportCacheDir, "portraits");
            if (string.IsNullOrEmpty(portraitsDir)) return;

            int existingPngs = 0;
            try
            {
                if (Directory.Exists(portraitsDir))
                    existingPngs = Directory.EnumerateFiles(portraitsDir, "*.png").Count();
            }
            catch { }
            if (existingPngs >= Math.Max(10, totalChars / 3)) return;
            if (!_nativeIconExtractStarted.Add(gameKey)) return;

            _iconExtractCts ??= new CancellationTokenSource();
            var token = _iconExtractCts.Token;
            var paths = scan.Paths;
            var cacheDir = scan.ImportCacheDir;
            var catalogPath = scan.CatalogPath;
            Task.Run(() =>
            {
                try
                {
                    ExternalModelCatalog.ExtractNativeIconsSync(gameKey, paths, cacheDir, catalogPath, token);
                    if (!token.IsCancellationRequested) _nativeIconExtractDone.Enqueue(gameKey);
                }
                catch { }
            }, token);
        }

        void StartSekaiScanAsync(bool savePrefs)
        {
            string data = (_sekaiDataFolder ?? "").Trim().Trim('"');
            string assets = (_sekaiAssetsFolder ?? "").Trim().Trim('"');
            if (savePrefs)
            {
                PlayerPrefs.SetString(PrefSekaiData, data);
                PlayerPrefs.SetString(PrefSekaiAssets, assets);
                PlayerPrefs.Save();
            }

            if (string.IsNullOrWhiteSpace(data) || string.IsNullOrWhiteSpace(assets))
            {
                _sekaiEntries = Array.Empty<SekaiModels.Entry>();
                _gameStatusText["pjsk"] = GameHint("pjsk");
                return;
            }

            int gen = NextGen("pjsk");
            _gameStatusText["pjsk"] = "Scanning Project SEKAI cache...";

            SekaiModels.Entry[] entries = null;
            Exception error = null;

            var task = Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(data) || !Directory.Exists(assets))
                        throw new DirectoryNotFoundException("Choose both ProSek data and unityfs folders.");
                    entries = SekaiModels.List(data, assets);
                }
                catch (Exception e) { error = e; }
            });

            _activeScans["pjsk"] = new PendingScan
            {
                Key = "pjsk",
                Generation = gen,
                Task = task,
                Apply = () =>
                {
                    if (error != null)
                    {
                        _sekaiEntries = Array.Empty<SekaiModels.Entry>();
                        _gameStatusText["pjsk"] = error.Message;
                        if (_activeGameKey == "pjsk") _modelMessage = error.Message;
                        return;
                    }
                    _sekaiEntries = entries ?? Array.Empty<SekaiModels.Entry>();
                    _gameStatusText["pjsk"] = _sekaiEntries.Length > 0
                        ? $"{_sekaiEntries.Length} cached characters ready."
                        : "No cached characters found. " + GameHint("pjsk");
                    if (_activeGameKey == "pjsk")
                        _modelMessage = $"SEKAI: {_sekaiEntries.Length} characters";
                    MaybeStartPjskIconExtract(data);
                },
            };
        }

        void MaybeStartPjskIconExtract(string dataDir)
        {
            if (string.IsNullOrWhiteSpace(dataDir) || _sekaiEntries.Length == 0) return;
            string pdir = ExternalModelCatalog.SekaiPortraitsDir();
            if (string.IsNullOrEmpty(pdir)) return;
            int existing = 0;
            try { if (Directory.Exists(pdir)) existing = Directory.EnumerateFiles(pdir, "*.png").Count(); } catch { }
            if (existing >= 20) return;
            if (!_nativeIconExtractStarted.Add("pjsk")) return;

            var paths = ExternalModelCatalog.ResolvePaths("pjsk", _umaConfigField, dataDir, _sekaiAssetsFolder);
            _iconExtractCts ??= new CancellationTokenSource();
            var token = _iconExtractCts.Token;
            Task.Run(() =>
            {
                try
                {
                    ExternalModelCatalog.ExtractNativeIconsSync("pjsk", paths, null, null, token);
                    if (!token.IsCancellationRequested) _nativeIconExtractDone.Enqueue("pjsk");
                }
                catch { }
            }, token);
        }

        void StartCustomGmdlScanAsync(bool savePrefs)
        {
            string folder = (_customGmdlFolder ?? "").Trim().Trim('"');
            if (savePrefs)
            {
                PlayerPrefs.SetString(PrefCustomGmdl, folder);
                PlayerPrefs.Save();
            }
            if (string.IsNullOrWhiteSpace(folder))
            {
                _customCatalog = Array.Empty<string>();
                _gameStatusText["custom"] = GameHint("custom");
                return;
            }

            int gen = NextGen("custom");
            _gameStatusText["custom"] = "Scanning custom GMDL folder...";

            string[] found = null;
            string rootPath = null;
            Exception error = null;

            var task = Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(folder))
                        throw new DirectoryNotFoundException("Folder not found: " + folder);
                    rootPath = Path.GetFullPath(folder);
                    found = GmdlModels.List(rootPath).ToArray();
                }
                catch (Exception e) { error = e; }
            });

            _activeScans["custom"] = new PendingScan
            {
                Key = "custom",
                Generation = gen,
                Task = task,
                Apply = () =>
                {
                    if (error != null)
                    {
                        _customCatalog = Array.Empty<string>();
                        _gameStatusText["custom"] = error.Message;
                        if (_activeGameKey == "custom") _modelMessage = error.Message;
                        return;
                    }
                    _customGmdlRoot = rootPath;
                    _customCatalog = found ?? Array.Empty<string>();
                    _gmdlTagFilter = "ALL";
                    _gameStatusText["custom"] = _customCatalog.Length > 0
                        ? $"{_customCatalog.Length} local GMDL packages found."
                        : "No GMDL packages found in this folder.";
                    if (_activeGameKey == "custom")
                        _modelMessage = $"Custom: {_customCatalog.Length} packages";
                },
            };
        }

        void SyncAllFromConfigJson()
        {
            string cfg = (_umaConfigField ?? "").Trim().Trim('"');
            if (string.IsNullOrEmpty(cfg) || !File.Exists(cfg))
                cfg = UmaModels.DetectDefaultConfigPath() ?? "";
            if (string.IsNullOrEmpty(cfg) || !File.Exists(cfg))
            {
                _gameStatusText[_gameDataSelectedKey] = "UmaViewer Config.json not found. Use Browse to pick one.";
                return;
            }
            _umaConfigField = Path.GetFullPath(cfg);
            UmaModels.SetRuntimeConfigPath(_umaConfigField);
            PlayerPrefs.SetString(PrefUmaConfig, _umaConfigField);

            string umaAuto = UmaModels.DetectDefaultDataFolder();
            if (!string.IsNullOrEmpty(umaAuto))
            {
                _umaFolder = umaAuto;
                PlayerPrefs.SetString(PrefUmaData, _umaFolder);
                StartUmaScanAsync(refresh: true, savePrefs: false);
            }

            foreach (string gk in ExternalGmdlGameKeys)
            {
                var p = ExternalModelCatalog.ResolvePaths(gk, _umaConfigField);
                _gameDataField[gk] = p.DataDir;
                _gameAssetsField[gk] = p.AssetsDir;
                PlayerPrefs.SetString("ModelData_" + gk, p.DataDir);
                PlayerPrefs.SetString("ModelAssets_" + gk, p.AssetsDir);
                StartGmdlScanAsync(gk, savePrefs: false);
            }

            var pjsk = ExternalModelCatalog.ResolvePaths("pjsk", _umaConfigField);
            _sekaiDataFolder = pjsk.DataDir;
            _sekaiAssetsFolder = pjsk.AssetsDir;
            PlayerPrefs.SetString(PrefSekaiData, _sekaiDataFolder);
            PlayerPrefs.SetString(PrefSekaiAssets, _sekaiAssetsFolder);
            StartSekaiScanAsync(savePrefs: false);

            PlayerPrefs.Save();
            _modelMessage = "Synced all game locations from Config.json";
        }

        void RescanAllAsync()
        {
            if (!string.IsNullOrWhiteSpace(_umaFolder)) StartUmaScanAsync(refresh: true, savePrefs: false);
            foreach (string gk in ExternalGmdlGameKeys)
                StartGmdlScanAsync(gk, savePrefs: false);
            StartSekaiScanAsync(savePrefs: false);
            if (!string.IsNullOrWhiteSpace(_customGmdlFolder)) StartCustomGmdlScanAsync(savePrefs: false);
        }

        void StartCatalogBuildAsync(string gameKey)
        {
            string dataOv = _gameDataField.TryGetValue(gameKey, out var d) ? (d ?? "").Trim().Trim('"') : "";
            string assetsOv = _gameAssetsField.TryGetValue(gameKey, out var a) ? (a ?? "").Trim().Trim('"') : "";
            string cfg = (_umaConfigField ?? "").Trim().Trim('"');
            PlayerPrefs.SetString("ModelData_" + gameKey, dataOv);
            PlayerPrefs.SetString("ModelAssets_" + gameKey, assetsOv);
            PlayerPrefs.Save();

            int gen = NextGen(gameKey);
            _gameStatusText[gameKey] = $"Indexing {GameTitle(gameKey)} package (this may take 1-2 min for large games)...";
            if (_activeGameKey == gameKey) _modelMessage = _gameStatusText[gameKey];

            ExternalModelCatalog.GmdlScanResult scan = null;
            Exception error = null;

            var task = Task.Run(() =>
            {
                try
                {
                    var pre = ExternalModelCatalog.ScanGmdlGame(gameKey, cfg, dataOv, assetsOv);
                    ExternalModelCatalog.BuildCatalogSync(gameKey, pre.Paths, pre.ImportCacheDir, CancellationToken.None);
                    scan = ExternalModelCatalog.ScanGmdlGame(gameKey, cfg, dataOv, assetsOv);
                }
                catch (Exception e) { error = e; }
            });

            _activeScans[gameKey] = new PendingScan
            {
                Key = gameKey,
                Generation = gen,
                Task = task,
                Apply = () =>
                {
                    if (error != null)
                    {
                        _gameStatusText[gameKey] = "Index failed: " + error.Message;
                        if (_activeGameKey == gameKey) _modelMessage = _gameStatusText[gameKey];
                        return;
                    }
                    _gmdlScans[gameKey] = scan;
                    int total = scan.Ready.Length + scan.Uncached.Length;
                    _gameStatusText[gameKey] = $"Indexed {total} {GameTitle(gameKey)} characters directly from package.";
                    if (_activeGameKey == gameKey)
                        _modelMessage = $"{ExternalModelCatalog.ShortTag(gameKey)}: {total} characters ready";
                },
            };
        }

        void PollModelTasks()
        {
            if (_activeScans.Count > 0)
            {
                List<PendingScan> done = null;
                foreach (var kv in _activeScans)
                {
                    if (kv.Value.Task.IsCompleted)
                    {
                        done ??= new List<PendingScan>();
                        done.Add(kv.Value);
                    }
                }
                if (done != null)
                {
                    foreach (var s in done)
                    {
                        _activeScans.Remove(s.Key);
                        if (_scanGen.TryGetValue(s.Key, out int curGen) && curGen == s.Generation)
                            s.Apply?.Invoke();
                    }
                }
            }
            PollModelImport();
            while (_nativeIconExtractDone.TryDequeue(out string doneGame))
            {
                if (doneGame == "pjsk")
                    SekaiModels.ClearPortraitMisses();
                else if (!IsGameScanning(doneGame))
                    StartGmdlScanAsync(doneGame, savePrefs: false);
            }
        }

        void BuildUmaGroups()
        {
            _umaGroupById.Clear();
            var list = new List<UmaCharaGroup>();
            foreach (var g in _umaEntries.GroupBy(e => e.CharacterId, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var outfits = g.OrderBy(e => e.IsGeneric ? 1 : 0).ThenBy(e => e.CostumeId, StringComparer.Ordinal).ToArray();
                var first = outfits[0];
                var grp = new UmaCharaGroup
                {
                    CharacterId = g.Key,
                    CharacterName = first.CharacterName,
                    HasPortrait = outfits.Any(o => o.HasPortrait),
                    Outfits = outfits,
                    PersonalCount = outfits.Count(o => !o.IsGeneric),
                };
                list.Add(grp);
                _umaGroupById[grp.CharacterId] = grp;
            }
            _umaGroups = list.ToArray();
        }

        void PollModelImport()
        {
            if (_importTask == null || !_importTask.IsCompleted) return;
            var task = _importTask;
            string gk = _importGameKey;
            string name = _importDisplayName;
            int slot = _importSlot;
            int expectedGen = _importSlotGen;
            bool wasCancelling = _importCancelling;
            _importTask = null;
            _importGameKey = _importDisplayName = null;
            _importCancelling = false;
            _importCts?.Dispose();
            _importCts = null;

            if (task.IsCanceled || wasCancelling)
            {
                _modelMessage = "Import cancelled.";
                return;
            }
            if (task.IsFaulted)
            {
                var err = task.Exception?.InnerException ?? task.Exception;
                _modelMessage = $"Import failed ({name}): {err?.Message}";
                Debug.LogWarning("[models] " + _modelMessage);
                return;
            }
            string pkgDir = task.Result;
            StartGmdlScanAsync(gk, savePrefs: false);
            if (!string.IsNullOrEmpty(pkgDir) && Directory.Exists(pkgDir))
            {
                if (slot >= 0 && slot < _slotSelectionGen.Length && _slotSelectionGen[slot] != expectedGen)
                {
                    _modelMessage = $"Imported {name} (cached; slot {slot + 1} changed).";
                    return;
                }
                ChooseGuest(slot, new GuestChoice
                {
                    Kind = GuestKind.GmdlPackage,
                    GameKey = gk,
                    GameTag = ExternalModelCatalog.ShortTag(gk),
                    Root = pkgDir,
                    Id = Path.GetFileName(pkgDir),
                    DisplayName = name,
                });
            }
        }

        static bool HasCommandModelArgs()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
                if (args[i] == "--uma-model" || args[i] == "--gmdl-model" || args[i] == "--sekai-model")
                    return true;
            return false;
        }

        void CommandModels()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--tab" && i + 1 < args.Length)
                {
                    string tab = args[++i];
                    if (string.Equals(tab, "models", StringComparison.OrdinalIgnoreCase)) _leftTab = 2;
                    else if (string.Equals(tab, "live", StringComparison.OrdinalIgnoreCase)) _leftTab = 1;
                    else if (string.Equals(tab, "idols", StringComparison.OrdinalIgnoreCase)) _leftTab = 0;
                    continue;
                }
                if (args[i] == "--game-data")
                {
                    _leftTab = 2;
                    _gameDataModalOpen = true;
                    continue;
                }
                if (args[i] == "--model-game" && i + 1 < args.Length)
                {
                    string g = args[++i].Trim().ToLowerInvariant();
                    if (g == "silver" || g == "silverpalace" || g == "sp") g = "silver-palace";
                    else if (g == "hsr" || g == "starrail") g = "honkai";
                    else if (g == "gi" || g == "genshinimpact" || g == "genshin-impact") g = "genshin";
                    else if (g == "sekai" || g == "prosek") g = "pjsk";
                    if (ModelGameTabs.Any(t => t.key == g)) { _activeGameKey = g; _gameDataSelectedKey = g; }
                    continue;
                }
                if (args[i] == "--guest-tint" && i + 1 < args.Length)
                {
                    if (float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float tv))
                        _guestStageTint = Mathf.Clamp01(tv);
                    continue;
                }
                if (args[i] == "--guest-shadows" && i + 1 < args.Length)
                {
                    string sv = args[++i];
                    _guestShadows = sv != "0" && !string.Equals(sv, "false", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (args[i] == "--uma-colorset" && i + 2 < args.Length)
                {
                    if (int.TryParse(args[i + 1], out int cslot) && cslot >= 1 && cslot <= 5)
                        _models[cslot - 1].ColorSetId = args[i + 2];
                    i += 2;
                    continue;
                }
                if (args[i] == "--sekai-model")
                {
                    try
                    {
                        if (i + 4 >= args.Length || !int.TryParse(args[i + 1], out int slot) || slot < 1 || slot > 5)
                            throw new ArgumentException("Expected --sekai-model <slot 1-5> <data|auto> <assets|auto> <query>");
                        string data = args[i + 2], assets = args[i + 3], query = args[i + 4];
                        i += 4;
                        if (string.Equals(data, "auto", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(assets, "auto", StringComparison.OrdinalIgnoreCase))
                        {
                            var p = ExternalModelCatalog.ResolvePaths("pjsk", null);
                            if (string.Equals(data, "auto", StringComparison.OrdinalIgnoreCase)) data = p.DataDir;
                            if (string.Equals(assets, "auto", StringComparison.OrdinalIgnoreCase)) assets = p.AssetsDir;
                        }
                        var list = SekaiModels.List(data, assets);
                        var match = list.FirstOrDefault(e => string.Equals(e.Id, query, StringComparison.OrdinalIgnoreCase))
                            ?? list.FirstOrDefault(e => e.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                            ?? list.FirstOrDefault(e => e.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                        Debug.Log($"[models] SEKAI {list.Length} choices, first: {list.FirstOrDefault()?.Name}");
                        if (match == null) throw new InvalidDataException("No matching Sekai character: " + query);
                        _models[slot - 1] = new GuestChoice
                        {
                            Kind = GuestKind.Sekai,
                            GameKey = "pjsk",
                            GameTag = "SEKAI",
                            Root = data,
                            AuxRoot = assets,
                            Id = match.Id,
                            DisplayName = match.Name,
                        };
                        _autoCast = false;
                        _unitMode |= slot > 1;
                    }
                    catch (Exception e) { Debug.LogWarning("[models] " + e.Message); }
                    continue;
                }
                if (args[i] != "--uma-model" && args[i] != "--gmdl-model") continue;
                try
                {
                    bool uma = args[i] == "--uma-model";
                    if (i + 3 >= args.Length || !int.TryParse(args[i + 1], out int slot) || slot < 1 || slot > 5)
                        throw new ArgumentException("Expected slot 1-5, data folder, search text");
                    string root = args[i + 2], query = args[i + 3];
                    i += 3;
                    string colorOverride = _models[slot - 1].ColorSetId;
                    if (uma)
                    {
                        if (string.Equals(root, "auto", StringComparison.OrdinalIgnoreCase))
                            root = UmaModels.DetectDefaultDataFolder() ?? "";
                        var entries = UmaModels.Catalog(root);
                        var match = entries.FirstOrDefault(e => e.Id == query)
                            ?? entries.FirstOrDefault(e => e.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                            ?? entries.FirstOrDefault(e => e.DressName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                        Debug.Log($"[models] Uma {entries.Length} choices, first: {entries.FirstOrDefault()?.Id}");
                        if (match == null) throw new InvalidDataException("No matching model: " + query);
                        _models[slot - 1] = new GuestChoice
                        {
                            Kind = GuestKind.Uma,
                            GameKey = "uma",
                            GameTag = "UMA",
                            Root = root,
                            Id = match.Id,
                            DisplayName = $"{match.CharacterName} · {match.DressName}",
                            ColorSetId = !string.IsNullOrEmpty(colorOverride) ? colorOverride : match.DefaultColorSetId,
                        };
                    }
                    else
                    {
                        string normKey = NormalizeGmdlGameKey(root);
                        if (normKey != null)
                        {
                            var scan = ExternalModelCatalog.ScanGmdlGame(normKey, null);
                            if (scan.Ready.Length == 0 && scan.Uncached.Length == 0 && scan.CanBuildCatalog)
                            {
                                Debug.Log($"[models] Building {ExternalModelCatalog.ShortTag(normKey)} catalog directly from game package...");
                                ExternalModelCatalog.BuildCatalogSync(normKey, scan.Paths, scan.ImportCacheDir, CancellationToken.None);
                                scan = ExternalModelCatalog.ScanGmdlGame(normKey, null);
                            }
                            var match = scan.Ready.FirstOrDefault(e => string.Equals(e.Id, query, StringComparison.OrdinalIgnoreCase))
                                ?? scan.Ready.FirstOrDefault(e => string.Equals(e.Identity, query, StringComparison.OrdinalIgnoreCase))
                                ?? scan.Ready.FirstOrDefault(e => string.Equals(e.DisplayName, query, StringComparison.OrdinalIgnoreCase))
                                ?? scan.Ready.FirstOrDefault(e => e.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                                ?? scan.Ready.FirstOrDefault(e => e.Identity.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

                            if (match != null)
                            {
                                Debug.Log($"[models] {ExternalModelCatalog.ShortTag(normKey)} cached match: {match.DisplayName} ({scan.Ready.Length} ready, {scan.Uncached.Length} package)");
                                _models[slot - 1] = new GuestChoice
                                {
                                    Kind = GuestKind.GmdlPackage,
                                    GameKey = normKey,
                                    GameTag = match.GameTag,
                                    Root = match.PackageDir,
                                    Id = match.Id,
                                    DisplayName = match.DisplayName,
                                };
                            }
                            else if (scan.CanImport)
                            {
                                var umatch = scan.Uncached.FirstOrDefault(u => string.Equals(u.CatalogId, query, StringComparison.OrdinalIgnoreCase))
                                    ?? scan.Uncached.FirstOrDefault(u => string.Equals(u.DisplayName, query, StringComparison.OrdinalIgnoreCase))
                                    ?? scan.Uncached.FirstOrDefault(u => u.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                                    ?? scan.Uncached.FirstOrDefault(u => u.CatalogId.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                                if (umatch == null)
                                    throw new InvalidDataException($"No matching {ExternalModelCatalog.ShortTag(normKey)} model: {query} (ready={scan.Ready.Length}, catalog={scan.Uncached.Length})");
                                Debug.Log($"[models] {ExternalModelCatalog.ShortTag(normKey)} direct package import: {umatch.DisplayName} ({umatch.CatalogId})");
                                string pkgDir = ExternalModelCatalog.ImportCharacterSync(normKey, scan.Paths, scan.ImportCacheDir, umatch.CatalogPath, umatch.CatalogId, CancellationToken.None);
                                _models[slot - 1] = new GuestChoice
                                {
                                    Kind = GuestKind.GmdlPackage,
                                    GameKey = normKey,
                                    GameTag = ExternalModelCatalog.ShortTag(normKey),
                                    Root = pkgDir,
                                    Id = Path.GetFileName(pkgDir),
                                    DisplayName = umatch.DisplayName,
                                };
                            }
                            else
                            {
                                throw new InvalidDataException("No matching model: " + query);
                            }
                        }
                        else
                        {
                            var ids = GmdlModels.List(root).ToArray();
                            var match = ids.FirstOrDefault(s => s == query)
                                ?? ids.FirstOrDefault(s => s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                            Debug.Log($"[models] GMDL {ids.Length} choices, first: {ids.FirstOrDefault()}");
                            if (match == null) throw new InvalidDataException("No matching model: " + query);
                            _models[slot - 1] = new GuestChoice
                            {
                                Kind = GuestKind.GmdlCustom,
                                GameKey = "custom",
                                GameTag = GmdlGameTag(match),
                                Root = root,
                                Id = match,
                                DisplayName = GmdlShortLabel(match),
                            };
                        }
                    }
                    _autoCast = false;
                    _unitMode |= slot > 1;
                }
                catch (Exception e) { Debug.LogWarning("[models] " + e.Message); }
            }
        }

        static string NormalizeGmdlGameKey(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            return token.Trim().ToLowerInvariant() switch
            {
                "genshin" or "gi" or "genshinimpact" or "genshin-impact" => "genshin",
                "honkai" or "hsr" or "starrail" => "honkai",
                "wuwa" or "wutheringwaves" => "wuwa",
                "silver" or "silver-palace" or "silverpalace" or "sp" => "silver-palace",
                "zzz" or "zenless" => "zzz",
                _ => null,
            };
        }

        static string GameTitle(string key) =>
            ModelGameTabs.FirstOrDefault(t => t.key == key).title ?? key;

        static string GameHint(string key) => key switch
        {
            "uma" => "Data: Uma Persistent folder (contains meta, dat/, master/). Keys: load Config.json or enter Hex keys.",
            "genshin" => "Data: Genshin Impact game folder (GenshinImpact_Data/StreamingAssets/AssetBundles/blocks). Direct package import.",
            "pjsk" => "Data: ProSek cache/desktop/data (prosek/songs.json). Assets: cache/decoded_cache/unityfs. No FBX required.",
            "zzz" => "Data: ZenlessZoneZero game installation folder. Direct package import into local cache.",
            "honkai" or "wuwa" or "silver-palace" => "Data: game installation folder (direct package import). Assets: optional cache/catalog folder.",
            _ => "Any local folder containing GMDL model packages (model.json, skeleton.json, materials.json, meshes/).",
        };

        Vector3 ComputeGuestKeyLightDir(bool live)
        {
            if (!live)
            {
                float el = _lightElevation * Mathf.Deg2Rad;
                float az = _lightAzimuth * Mathf.Deg2Rad;
                float cosEl = Mathf.Cos(el);
                return new Vector3(Mathf.Sin(az) * cosEl, Mathf.Sin(el), Mathf.Cos(az) * cosEl).normalized;
            }

            Vector3 toCam = _cam ? -_cam.transform.forward : Vector3.forward;
            toCam.y = 0f;
            toCam = toCam.sqrMagnitude > 1e-6f ? toCam.normalized : Vector3.forward;
            Vector3 right = _cam ? _cam.transform.right : Vector3.right;
            right.y = 0f;
            right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;

            Vector3 frontKey = (toCam * 0.80f + right * 0.26f + Vector3.up * 0.54f).normalized;
            Vector4 cgssLight = Shader.GetGlobalVector("_CGSSGlobalLightDir");
            Vector4 cgssRates = Shader.GetGlobalVector("_CGSSGlobalLightRates");
            if (cgssRates.w > 0.5f)
            {
                Vector3 stageHoriz = new Vector3(cgssLight.x, 0f, cgssLight.z);
                if (stageHoriz.sqrMagnitude > 0.04f)
                {
                    Vector3 stageKey = (stageHoriz.normalized * 0.84f + Vector3.up * 0.54f).normalized;
                    if (Vector3.Dot(stageKey, toCam) > -0.2f)
                        frontKey = Vector3.Slerp(frontKey, stageKey, 0.25f).normalized;
                }
            }
            return frontKey;
        }

        void PoseGuests(float time)
        {
            bool live = _live?.Current != null;
            Vector3 keyLight = ComputeGuestKeyLightDir(live);
            for (int i = 0; i < _guests.Length; i++)
            {
                var guest = _guests[i];
                if (guest == null) continue;
                guest.Pose(time, _springs, live ? _live.EvaluateDancerTint(i) : Color.white,
                    keyLight, _guestStageTint, _lips, _guestShadows,
                    live ? _liveFaces[i] : default, !live || _live.IsSlotVisible(i));
            }
        }

        internal bool ResolveExportTarget(out GameObject root, out string stem, out FaceSet face)
        {
            if (_guests[0]?.ModelRoot != null)
            {
                root = _guests[0].ModelRoot;
                string prefix = (_models[0].GameTag ?? "guest").ToLowerInvariant() + "_";
                string raw = (_models[0].DisplayName ?? _models[0].Id ?? "guest").Split(new[] { "  " }, StringSplitOptions.None)[0];
                stem = SanitizeExportStem(prefix + raw);
                face = null;
                return true;
            }
            if (_builder?.Root != null)
            {
                root = _builder.Root;
                stem = $"{_builder.CharaId ?? "model"}_{_builder.DressId ?? "0001"}";
                face = _builder.Face;
                return true;
            }
            root = null;
            stem = null;
            face = null;
            return false;
        }

        static string SanitizeExportStem(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "guest_model";
            var chars = raw.Select(c => (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_' || c == '-') ? c : '_').ToArray();
            string s = new string(chars).Trim('_');
            return s.Length > 0 ? s : "guest_model";
        }

        static string GmdlGameTag(string id)
        {
            string low = (id ?? "").ToLowerInvariant();
            if (low.Contains("genshin") || low.StartsWith("avatar_girl_", StringComparison.Ordinal) ||
                low.StartsWith("avatar_lady_", StringComparison.Ordinal) || low.StartsWith("avatar_boy_", StringComparison.Ordinal) ||
                low.StartsWith("avatar_male_", StringComparison.Ordinal) || low.StartsWith("avatar_loli_", StringComparison.Ordinal)) return "GI";
            if (low.Contains("honkai") || low.Contains("starrail") || low.Contains("hsr")) return "HSR";
            if (low.Contains("wuwa") || low.Contains("wuthering")) return "WUWA";
            if (low.Contains("silver") || low.Contains("palace")) return "SILVER";
            if (low.Contains("zzz") || low.Contains("zenless")) return "ZZZ";
            int slash = (id ?? "").IndexOf('/');
            return slash > 0 ? id.Substring(0, slash).ToUpperInvariant() : "GMDL";
        }

        static string GmdlShortLabel(string id)
        {
            if (string.IsNullOrEmpty(id)) return "GMDL";
            int slash = id.LastIndexOf('/');
            return slash >= 0 && slash + 1 < id.Length ? id.Substring(slash + 1) : id;
        }

        string SlotSummaryLabel(int slot)
        {
            var m = _models[slot];
            if (m.Kind == GuestKind.None || m.Id == null) return "CGSS (native)";
            string tag = !string.IsNullOrEmpty(m.GameTag) ? m.GameTag : ExternalModelCatalog.ShortTag(m.GameKey);
            return $"[{tag}] {m.DisplayName ?? m.Id}";
        }

        // ====================================================================
        // Left Sidebar: Models Browser (instant, non-blocking, with portraits)
        // ====================================================================
        void DrawModels(Rect r)
        {
            EnsureModelsBootstrapped();

            if (_editingUnitSlot >= 0) { _modelSlot = _editingUnitSlot; _editingUnitSlot = -1; }
            int slot = _modelSlot;
            float y = r.y;
            Rect Row(float h = 22) { var rect = new Rect(r.x, y, r.width, h); y += h + 3; return rect; }

            // 1. Top Actions: Dedicated UmaViewer-style Game Data modal + Rescan
            var topBar = Row(23);
            float rescanW = 68f;
            if (GUI.Button(new Rect(topBar.x, topBar.y, topBar.width - rescanW - 3f, 23),
                    "⚙ Game Data Locations...",
                    _gameDataModalOpen ? UiTheme.ButtonActive : UiTheme.ButtonPink))
            {
                _gameDataSelectedKey = _activeGameKey;
                _gameDataModalOpen = !_gameDataModalOpen;
            }
            GUI.enabled = !AreModelScansBusy();
            if (GUI.Button(new Rect(topBar.xMax - rescanW, topBar.y, rescanW, 23),
                    AreModelScansBusy() ? "Scan..." : "↻ Scan", UiTheme.Button))
                RescanAllAsync();
            GUI.enabled = true;

            // 2. Multi-game selector tabs (2 clean rows of 4, live counts)
            var row1 = Row(22);
            float w1 = (row1.width - 6f) / 4f;
            for (int i = 0; i < 4; i++)
            {
                var tab = ModelGameTabs[i];
                bool busy = IsGameScanning(tab.key);
                int cnt = ReadyCountFor(tab.key);
                string txt = busy ? tab.shortLabel + "…" : (cnt > 0 ? $"{tab.shortLabel} {cnt}" : tab.shortLabel);
                if (GUI.Button(new Rect(row1.x + i * (w1 + 2f), row1.y, w1, 22),
                        new GUIContent(txt, cnt > 0 ? $"{tab.title} ({cnt})" : tab.title),
                        _activeGameKey == tab.key ? UiTheme.TabActive : UiTheme.Tab) && _activeGameKey != tab.key)
                    SelectModelGame(tab.key);
            }
            var row2 = Row(22);
            float w2 = (row2.width - 6f) / 4f;
            for (int i = 0; i < 4 && 4 + i < ModelGameTabs.Length; i++)
            {
                var tab = ModelGameTabs[4 + i];
                bool busy = IsGameScanning(tab.key);
                int cnt = ReadyCountFor(tab.key);
                string txt = busy ? tab.shortLabel + "…" : (cnt > 0 ? $"{tab.shortLabel} {cnt}" : tab.shortLabel);
                if (GUI.Button(new Rect(row2.x + i * (w2 + 2f), row2.y, w2, 22),
                        new GUIContent(txt, cnt > 0 ? $"{tab.title} ({cnt})" : tab.title),
                        _activeGameKey == tab.key ? UiTheme.TabActive : UiTheme.Tab) && _activeGameKey != tab.key)
                    SelectModelGame(tab.key);
            }

            // 3. 5-Slot Custom Cast Strip (C / L1 / R1 / L2 / R2)
            var slots = Row(22);
            for (int i = 0; i < 5; i++)
            {
                bool hasGuest = _models[i].Kind != GuestKind.None;
                string sLabel = SlotShortLabels[i] + (hasGuest ? "•" : "");
                if (GUI.Button(new Rect(r.x + i * r.width / 5, slots.y, r.width / 5 - 2, 22),
                        sLabel, i == slot ? UiTheme.ButtonActive : (hasGuest ? UiTheme.ButtonPink : UiTheme.Button)))
                    _modelSlot = slot = i;
            }

            var currentRow = Row(22);
            string slotText = SlotSummaryLabel(slot);
            bool hasCurrent = _models[slot].Kind != GuestKind.None;
            float clearAllW = 42f;
            float clearOneW = hasCurrent ? 24f : 0f;
            float labelW = currentRow.width - clearAllW - (hasCurrent ? clearOneW + 6f : 3f);
            GUI.Label(new Rect(currentRow.x, currentRow.y + 1f, labelW, 20), new GUIContent(slotText, slotText), UiTheme.Subtitle);
            if (hasCurrent && GUI.Button(new Rect(currentRow.xMax - clearAllW - clearOneW - 3f, currentRow.y, clearOneW, 21), "×", UiTheme.Button))
                ChooseGuest(slot, default);
            if (GUI.Button(new Rect(currentRow.xMax - clearAllW, currentRow.y, clearAllW, 21), "Clear", UiTheme.Button))
                ClearAllGuests();

            // 4. Visual options: Face/Lip | Physics | Shadows | Stage Tint
            var settings = Row(21);
            _lips = GUI.Toggle(new Rect(r.x, settings.y, 68, 20), _lips, "Face/Lip");
            _springs = GUI.Toggle(new Rect(r.x + 68, settings.y, 64, 20), _springs, "Physics");
            _guestShadows = GUI.Toggle(new Rect(r.x + 132, settings.y, 68, 20), _guestShadows, "Shadows");
            int tintPct = Mathf.RoundToInt(_guestStageTint * 100f);
            if (GUI.Button(new Rect(r.xMax - 74, settings.y, 74, 20), $"Tint {tintPct}%", UiTheme.Button))
            {
                int step = (Mathf.RoundToInt(_guestStageTint * 4f) + 3) % 5;
                _guestStageTint = step * 0.25f;
            }

            if (_importTask != null)
            {
                var impRow = Row(20);
                GUI.Label(new Rect(impRow.x, impRow.y, impRow.width - 54f, 19), $"Importing {_importDisplayName}...", UiTheme.Subtitle);
                if (GUI.Button(new Rect(impRow.xMax - 52f, impRow.y, 52f, 19), "Cancel", UiTheme.Button))
                    CancelModelImport();
            }
            else if (!string.IsNullOrEmpty(_modelMessage) && !IsGameScanning(_activeGameKey))
            {
                GUI.Label(Row(17), new GUIContent(_modelMessage, _modelMessage), UiTheme.Hint);
            }

            // 5. Active game model browser
            switch (_activeGameKey)
            {
                case "uma": DrawUmaBrowser(r, y, slot); break;
                case "pjsk": DrawSekaiBrowser(r, y, slot); break;
                case "custom": DrawCustomGmdlBrowser(r, y, slot); break;
                default: DrawExternalGmdlBrowser(r, y, slot, _activeGameKey); break;
            }
        }

        void SelectModelGame(string key)
        {
            _activeGameKey = key;
            _filter = _outfitFilter = "";
            _selectedUmaChara = null;
            _modelScroll = _outfitScroll = Vector2.zero;
            if (IsGameScanning(key)) _modelMessage = key == "uma" ? "Scanning umamusume db..." : $"Scanning {GameTitle(key)}...";
            else if (key == "uma" && _umaGroups.Length > 0)
                _modelMessage = $"Uma: {_umaGroups.Length} chars · {_umaEntries.Length} outfits";
            else if (key == "pjsk" && _sekaiEntries.Length > 0)
                _modelMessage = $"SEKAI: {_sekaiEntries.Length} characters";
            else if (key == "custom" && _customCatalog.Length > 0)
                _modelMessage = $"Custom: {_customCatalog.Length} GMDL packages";
            else if (_gmdlScans.TryGetValue(key, out var s))
            {
                int total = s.CanImport ? s.Ready.Length + s.Uncached.Length : s.Ready.Length;
                _modelMessage = $"{ExternalModelCatalog.ShortTag(key)}: {total} characters ({s.Ready.Length} cached)";
            }
            else
                _modelMessage = "";
        }

        // ====================================================================
        // Dedicated UmaViewer-Style Per-Game "Game Data" Modal Overlay
        // ====================================================================
        void DrawGameDataModal()
        {
            EnsureModelsBootstrapped();

            var full = new Rect(0, 0, Screen.width, Screen.height);
            UiTheme.RegisterRect(full);
            GUI.DrawTexture(full, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.02f, 0.03f, 0.05f, 0.70f), 0f, 0f);

            float mw = Mathf.Min(720f, Screen.width - 40f);
            float mh = Mathf.Min(510f, Screen.height - 60f);
            var modal = new Rect((Screen.width - mw) * 0.5f, (Screen.height - mh) * 0.5f, mw, mh);
            UiTheme.DrawBox(modal, true);

            // Header
            GUI.Label(new Rect(modal.x + 16f, modal.y + 12f, 340f, 24f), "Custom Game Data — Per-Game Locations", UiTheme.Title);
            if (GUI.Button(new Rect(modal.xMax - 270f, modal.y + 11f, 180f, 24f), "Sync All from Config.json", UiTheme.Button))
                SyncAllFromConfigJson();
            if (GUI.Button(new Rect(modal.xMax - 84f, modal.y + 11f, 70f, 24f), "✕ Close", UiTheme.ButtonActive))
            {
                _gameDataModalOpen = false;
                return;
            }

            float bodyY = modal.y + 46f;
            float bodyH = modal.height - 58f;

            // Left column: All Games list (UmaViewer CustomGameData style)
            float leftW = 205f;
            var leftPane = new Rect(modal.x + 12f, bodyY, leftW, bodyH);
            UiTheme.DrawBox(leftPane);

            float ly = leftPane.y + 8f;
            GUI.Label(new Rect(leftPane.x + 10f, ly, leftW - 20f, 18f), "Select Game", UiTheme.Section);
            ly += 22f;

            for (int i = 0; i < ModelGameTabs.Length; i++)
            {
                var tab = ModelGameTabs[i];
                bool sel = _gameDataSelectedKey == tab.key;
                bool busy = IsGameScanning(tab.key);
                int cnt = ReadyCountFor(tab.key);
                string badge = busy ? "Scanning…" : (cnt > 0 ? $"{cnt} ready" : "Setup");
                if (tab.key == "uma" && cnt > 0 && !busy) badge = $"{cnt} chars";
                else if (tab.key == "pjsk" && cnt > 0 && !busy) badge = $"{cnt} chars";
                else if (_gmdlScans.TryGetValue(tab.key, out var sc) && sc.CanImport && sc.Uncached.Length > 0 && !busy)
                    badge = $"{sc.Ready.Length + sc.Uncached.Length} ({sc.Ready.Length} cached)";

                var btnRect = new Rect(leftPane.x + 8f, ly, leftW - 16f, 40f);
                if (GUI.Button(btnRect, "", sel ? UiTheme.ButtonActive : UiTheme.Button))
                    _gameDataSelectedKey = tab.key;
                GUI.Label(new Rect(btnRect.x + 10f, btnRect.y + 3f, btnRect.width - 20f, 19f), tab.title, UiTheme.Subtitle);
                GUI.Label(new Rect(btnRect.x + 10f, btnRect.y + 21f, btnRect.width - 20f, 15f), badge, UiTheme.Hint);
                ly += 44f;
            }

            // Right column: Selected game's own dedicated location fields
            var rightPane = new Rect(leftPane.xMax + 10f, bodyY, modal.xMax - leftPane.xMax - 22f, bodyH);
            UiTheme.DrawBox(rightPane);

            float rx = rightPane.x + 14f;
            float rw = rightPane.width - 28f;
            float ry = rightPane.y + 12f;
            Rect RRow(float h = 24f) { var rc = new Rect(rx, ry, rw, h); ry += h + 5f; return rc; }

            string gk = _gameDataSelectedKey;
            GUI.Label(RRow(22f), GameTitle(gk), UiTheme.Title);
            GUI.Label(RRow(32f), GameHint(gk), UiTheme.Hint);

            string DrawFolderField(string caption, string current, string dialogTitle, bool pickFile = false, string defaultFile = null)
            {
                GUI.Label(RRow(16f), caption, UiTheme.Section);
                var row = RRow(26f);
                const float clearW = 26f, browseW = 68f;
                float fieldW = row.width - browseW - clearW - 8f;
                string next = GUI.TextField(new Rect(row.x, row.y, fieldW, 25f), current ?? "", UiTheme.SearchField);
                if (GUI.Button(new Rect(row.x + fieldW + 4f, row.y, browseW, 25f), "Browse…", UiTheme.Button))
                {
                    string picked = pickFile
                        ? NativeFileDialog.PickFile(dialogTitle, current, defaultFile)
                        : NativeFileDialog.PickFolder(dialogTitle, current);
                    if (!string.IsNullOrEmpty(picked)) next = picked;
                }
                if (GUI.Button(new Rect(row.xMax - clearW, row.y, clearW, 25f), "×", UiTheme.Button))
                    next = "";
                return next;
            }

            if (gk == "uma")
            {
                _umaFolder = DrawFolderField("Game Data Folder (Persistent: meta, dat/, master/)", _umaFolder,
                    "Select Uma Musume Persistent Data Folder");
                _umaConfigField = DrawFolderField("UmaViewer Config.json (optional — Steam encryption keys)", _umaConfigField,
                    "Select UmaViewer Config.json", pickFile: true, defaultFile: "Config.json");

                var keyBar = RRow(24f);
                GUI.Label(new Rect(keyBar.x, keyBar.y + 3f, keyBar.width - 196f, 18f), UmaModels.DescribeKeySource(), UiTheme.Hint);
                if (GUI.Button(new Rect(keyBar.xMax - 192f, keyBar.y, 114f, 23f), "Auto-Detect Steam", UiTheme.Button))
                {
                    string cfg = UmaModels.DetectDefaultConfigPath();
                    if (!string.IsNullOrEmpty(cfg)) _umaConfigField = cfg;
                    string auto = UmaModels.DetectDefaultDataFolder();
                    if (!string.IsNullOrEmpty(auto)) _umaFolder = auto;
                    else _gameStatusText["uma"] = "Steam Uma folder not found. Click Browse to choose it.";
                }
                if (GUI.Button(new Rect(keyBar.xMax - 74f, keyBar.y, 74f, 23f), _showHexKeys ? "Hide Hex" : "Hex Keys",
                        _showHexKeys ? UiTheme.TabActive : UiTheme.Button))
                    _showHexKeys = !_showHexKeys;

                if (_showHexKeys)
                {
                    GUI.Label(RRow(15f), "In-memory hex keys (optional, never saved to disk):", UiTheme.Hint);
                    var k1 = RRow(22f);
                    float hw = (k1.width - 8f) * 0.5f;
                    GUI.Label(new Rect(k1.x, k1.y + 2f, 52f, 18f), "DBBase", UiTheme.Hint);
                    _hexDbBase = GUI.TextField(new Rect(k1.x + 54f, k1.y, hw - 54f, 21f), _hexDbBase, UiTheme.SearchField);
                    GUI.Label(new Rect(k1.x + hw + 8f, k1.y + 2f, 44f, 18f), "DBKey", UiTheme.Hint);
                    _hexDbKey = GUI.TextField(new Rect(k1.x + hw + 54f, k1.y, hw - 54f, 21f), _hexDbKey, UiTheme.SearchField);

                    var k2 = RRow(22f);
                    GUI.Label(new Rect(k2.x, k2.y + 2f, 52f, 18f), "Global", UiTheme.Hint);
                    _hexGlobalDbKey = GUI.TextField(new Rect(k2.x + 54f, k2.y, hw - 54f, 21f), _hexGlobalDbKey, UiTheme.SearchField);
                    GUI.Label(new Rect(k2.x + hw + 8f, k2.y + 2f, 44f, 18f), "ABKey", UiTheme.Hint);
                    _hexAbKey = GUI.TextField(new Rect(k2.x + hw + 54f, k2.y, hw - 54f, 21f), _hexAbKey, UiTheme.SearchField);
                }

                ry += 6f;
                if (GUI.Button(RRow(30f), IsGameScanning("uma") ? "Scanning umamusume db..." : "Save & Load Uma Musume Models", UiTheme.ButtonActive))
                {
                    _activeGameKey = "uma";
                    StartUmaScanAsync(refresh: true, savePrefs: true);
                }
            }
            else if (gk == "pjsk")
            {
                _sekaiDataFolder = DrawFolderField("Game Data Folder (cache/desktop/data — prosek/songs.json)", _sekaiDataFolder,
                    "Select ProSek cache/desktop/data Folder");
                _sekaiAssetsFolder = DrawFolderField("Assets Folder (cache/decoded_cache/unityfs)", _sekaiAssetsFolder,
                    "Select ProSek decoded_cache/unityfs Folder");
                ry += 10f;
                if (GUI.Button(RRow(30f), IsGameScanning("pjsk") ? "Scanning Project SEKAI…" : "Save & Load Project SEKAI Models", UiTheme.ButtonActive))
                {
                    _activeGameKey = "pjsk";
                    StartSekaiScanAsync(savePrefs: true);
                }
            }
            else if (gk == "custom")
            {
                _customGmdlFolder = DrawFolderField("Custom GMDL Models Folder", _customGmdlFolder,
                    "Select Custom GMDL Folder");
                ry += 10f;
                if (GUI.Button(RRow(30f), IsGameScanning("custom") ? "Scanning…" : "Save & Load Custom Models", UiTheme.ButtonActive))
                {
                    _activeGameKey = "custom";
                    StartCustomGmdlScanAsync(savePrefs: true);
                }
            }
            else
            {
                string curData = _gameDataField.TryGetValue(gk, out var dv) ? dv : "";
                string curAssets = _gameAssetsField.TryGetValue(gk, out var av) ? av : "";
                _gameDataField[gk] = DrawFolderField("Game Data Folder (game installation — enables catalog import)", curData,
                    $"Select {GameTitle(gk)} Game Installation Folder");
                _gameAssetsField[gk] = DrawFolderField("Assets / Cache Folder (local GMDL packages & catalog.json)", curAssets,
                    $"Select {GameTitle(gk)} Assets / Cache Folder");

                if (_gmdlScans.TryGetValue(gk, out var scanInfo))
                {
                    string extra = scanInfo.CanImport
                        ? "Direct package import ready: click any character to extract straight from the game package."
                        : "Set the Game Data installation folder to enable direct on-demand package import.";
                    GUI.Label(RRow(30f), extra, UiTheme.Hint);
                }
                ry += 6f;
                var actRow = RRow(30f);
                bool canIndex = ExternalModelCatalog.SupportsCatalogBuild(gk) && !IsGameScanning(gk);
                if (canIndex)
                {
                    float splitW = (actRow.width - 6f) * 0.5f;
                    if (GUI.Button(new Rect(actRow.x, actRow.y, splitW, 30f), $"Save & Load {GameTitle(gk)}", UiTheme.ButtonActive))
                    {
                        _activeGameKey = gk;
                        StartGmdlScanAsync(gk, savePrefs: true);
                    }
                    if (GUI.Button(new Rect(actRow.x + splitW + 6f, actRow.y, splitW, 30f), "↻ Index Game Package", UiTheme.Button))
                    {
                        _activeGameKey = gk;
                        StartCatalogBuildAsync(gk);
                    }
                }
                else if (GUI.Button(actRow, IsGameScanning(gk) ? $"Scanning {GameTitle(gk)}…" : $"Save & Load {GameTitle(gk)} Models", UiTheme.ButtonActive))
                {
                    _activeGameKey = gk;
                    StartGmdlScanAsync(gk, savePrefs: true);
                }
            }

            // Live status card at bottom of right pane
            var statusBox = new Rect(rx, rightPane.yMax - 68f, rw, 56f);
            UiTheme.DrawBox(statusBox);
            string st = _gameStatusText.TryGetValue(gk, out var msg) ? msg : GameHint(gk);
            GUI.Label(new Rect(statusBox.x + 10f, statusBox.y + 8f, statusBox.width - 20f, 40f), st, UiTheme.Body);
        }

        // ====================================================================
        // Per-Game Browsers (with cached portraits!)
        // ====================================================================
        void DrawUmaBrowser(Rect r, float y, int slot)
        {
            Rect Row(float h = 23) { var rect = new Rect(r.x, y, r.width, h); y += h + 3; return rect; }
            string currentId = _models[slot].Kind == GuestKind.Uma ? _models[slot].Id : null;

            if (IsGameScanning("uma"))
            {
                GUI.Label(Row(36), "Scanning umamusume db...", UiTheme.Subtitle);
                return;
            }
            if (_umaGroups.Length == 0)
            {
                GUI.Label(Row(36), "No Uma Musume data configured yet.", UiTheme.Hint);
                if (GUI.Button(Row(26), "⚙ Configure Uma Musume Folders…", UiTheme.ButtonActive))
                { _gameDataSelectedKey = "uma"; _gameDataModalOpen = true; }
                return;
            }

            if (_selectedUmaChara != null && _umaGroupById.TryGetValue(_selectedUmaChara, out var grp))
            {
                var hdr = Row(28);
                if (GUI.Button(new Rect(hdr.x, hdr.y + 2f, 52f, 24f), "◀ Back", UiTheme.Button))
                {
                    _selectedUmaChara = null;
                    _outfitFilter = "";
                    return;
                }
                float hx = hdr.x + 56f;
                var portrait = GetOrLoadUmaPortrait(grp);
                if (portrait)
                {
                    GUI.DrawTexture(new Rect(hx, hdr.y + 1f, 26f, 26f), portrait, ScaleMode.ScaleToFit);
                    hx += 30f;
                }
                GUI.Label(new Rect(hx, hdr.y + 4f, hdr.xMax - hx, 20f),
                    new GUIContent($"[{grp.CharacterId}] {grp.CharacterName}", grp.CharacterName), UiTheme.Section);

                var filtRow = Row(22);
                float pW = 86f, aW = 68f;
                if (GUI.Button(new Rect(filtRow.x, filtRow.y, pW, 22), $"Unique ({grp.PersonalCount})", _umaPersonalOnly ? UiTheme.TabActive : UiTheme.Tab))
                { _umaPersonalOnly = true; _outfitScroll = Vector2.zero; }
                if (GUI.Button(new Rect(filtRow.x + pW + 2f, filtRow.y, aW, 22), $"All ({grp.Outfits.Length})", !_umaPersonalOnly ? UiTheme.TabActive : UiTheme.Tab))
                { _umaPersonalOnly = false; _outfitScroll = Vector2.zero; }
                string nextOf = GUI.TextField(new Rect(filtRow.x + pW + aW + 6f, filtRow.y, filtRow.width - pW - aW - 6f, 22), _outfitFilter, UiTheme.SearchField);
                if (nextOf != _outfitFilter) { _outfitFilter = nextOf; _outfitScroll = Vector2.zero; }

                var activeGuest = _guests[slot];
                var colorSets = _models[slot].Kind == GuestKind.Uma ? grp.Outfits.FirstOrDefault(o => o.Id == currentId)?.ColorSetIds : null;
                if (colorSets != null && colorSets.Length > 0)
                {
                    GUI.Label(Row(16), $"Dress Color Set ({colorSets.Length}):", UiTheme.Section);
                    var csBox = Row(colorSets.Length > 4 ? 41 : 23);
                    float csItemW = 60f;
                    _colorSetScroll = GUI.BeginScrollView(csBox, _colorSetScroll, new Rect(0, 0, colorSets.Length * (csItemW + 3f), 22f));
                    string curCs = activeGuest?.CurrentColorSetId ?? _models[slot].ColorSetId;
                    for (int c = 0; c < colorSets.Length; c++)
                    {
                        string csId = colorSets[c];
                        if (GUI.Button(new Rect(c * (csItemW + 3f), 0, csItemW, 21f), csId, csId == curCs ? UiTheme.ButtonActive : UiTheme.Button))
                        {
                            if (activeGuest == null || activeGuest.ApplyColorSet(csId))
                            {
                                _models[slot].ColorSetId = csId;
                                SaveStageFormation();
                                _modelMessage = $"Color set {csId}";
                            }
                        }
                    }
                    GUI.EndScrollView();
                }

                var outfits = grp.Outfits.Where(o =>
                    (!_umaPersonalOnly || !o.IsGeneric) &&
                    (_outfitFilter.Length == 0 ||
                     o.DressName.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     o.CostumeId.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     o.DressId.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();

                var area = new Rect(r.x, y, r.width, Mathf.Max(40f, r.yMax - y));
                const float rowH = 25f;
                float w = r.width - 18f;
                _outfitScroll = GUI.BeginScrollView(area, _outfitScroll, new Rect(0, 0, w, outfits.Length * rowH));
                int first = Mathf.Max(0, (int)(_outfitScroll.y / rowH) - 1);
                for (int i = first; i < outfits.Length && i * rowH < _outfitScroll.y + area.height + rowH; i++)
                {
                    var o = outfits[i];
                    var rowRect = new Rect(0, i * rowH, w, rowH - 1f);
                    if (i % 2 == 1 && o.Id != currentId) UiTheme.DrawRowStripe(rowRect);
                    string badge = o.IsGeneric ? "GEN" : "UNQ";
                    string paletteTag = o.ColorSetIds.Length > 0 ? $" ({o.ColorSetIds.Length} colors)" : "";
                    string text = $"[{badge} {o.CostumeId}] {o.DressName}{paletteTag}";
                    if (GUI.Button(rowRect, new GUIContent(text, o.Id + " — " + o.DressName), o.Id == currentId ? UiTheme.ListRowSelected : UiTheme.ListRow))
                    {
                        ChooseGuest(slot, new GuestChoice
                        {
                            Kind = GuestKind.Uma,
                            GameKey = "uma",
                            GameTag = "UMA",
                            Root = _umaCatalogRoot,
                            Id = o.Id,
                            DisplayName = $"{o.CharacterName} · {o.DressName}",
                            ColorSetId = o.DefaultColorSetId,
                        });
                    }
                }
                GUI.EndScrollView();
                return;
            }

            var searchRow = Row(22);
            float clrW = _filter.Length > 0 ? 24f : 0f;
            string nextFilter = GUI.TextField(new Rect(searchRow.x, searchRow.y, searchRow.width - clrW - (clrW > 0 ? 3f : 0f), 22), _filter, UiTheme.SearchField);
            if (clrW > 0 && GUI.Button(new Rect(searchRow.xMax - clrW, searchRow.y, clrW, 22), "✕", UiTheme.Button)) nextFilter = "";
            if (nextFilter != _filter) { _filter = nextFilter; _modelScroll = Vector2.zero; }

            var groups = _filter.Length == 0
                ? _umaGroups
                : _umaGroups.Where(g =>
                    g.CharacterName.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    g.CharacterId.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();

            var listArea = new Rect(r.x, y, r.width, Mathf.Max(40f, r.yMax - y));
            const float charaRowH = 36f;
            float cw = r.width - 18f;
            _modelScroll = GUI.BeginScrollView(listArea, _modelScroll, new Rect(0, 0, cw, groups.Length * charaRowH));
            int start = Mathf.Max(0, (int)(_modelScroll.y / charaRowH) - 1);
            for (int i = start; i < groups.Length && i * charaRowH < _modelScroll.y + listArea.height + charaRowH; i++)
            {
                var g = groups[i];
                var rowRect = new Rect(0, i * charaRowH, cw, charaRowH - 2f);
                bool activeChara = currentId != null && currentId.StartsWith(g.CharacterId + "_", StringComparison.Ordinal);
                if (i % 2 == 1 && !activeChara) UiTheme.DrawRowStripe(rowRect);

                var tex = GetOrLoadUmaPortrait(g);
                float btnX = g.HasPortrait ? 36f : 0f;
                if (tex) GUI.DrawTexture(new Rect(2f, rowRect.y + 1f, 32f, 32f), tex, ScaleMode.ScaleToFit);

                string label = $"[{g.CharacterId}] {g.CharacterName}  ({g.Outfits.Length})";
                if (GUI.Button(new Rect(btnX, rowRect.y, cw - btnX, rowRect.height),
                        new GUIContent(label, label), activeChara ? UiTheme.ListRowSelected : UiTheme.ListRow))
                {
                    _selectedUmaChara = g.CharacterId;
                    _umaPersonalOnly = false;
                    _outfitFilter = "";
                    _outfitScroll = _colorSetScroll = Vector2.zero;
                }
            }
            GUI.EndScrollView();
        }

        void DrawExternalGmdlBrowser(Rect r, float y, int slot, string gameKey)
        {
            Rect Row(float h = 22) { var rect = new Rect(r.x, y, r.width, h); y += h + 3; return rect; }
            if (IsGameScanning(gameKey))
            {
                GUI.Label(Row(36), $"Scanning {GameTitle(gameKey)} in background…", UiTheme.Subtitle);
                return;
            }
            if (!_gmdlScans.TryGetValue(gameKey, out var scan) || (scan.Ready.Length == 0 && (!scan.CanImport || scan.Uncached.Length == 0)))
            {
                GUI.Label(Row(36), $"No {GameTitle(gameKey)} characters found yet.", UiTheme.Hint);
                if (scan != null && scan.CanBuildCatalog && GUI.Button(Row(26), $"↻ Index {GameTitle(gameKey)} Game Package", UiTheme.ButtonActive))
                {
                    StartCatalogBuildAsync(gameKey);
                    return;
                }
                if (GUI.Button(Row(26), $"⚙ Configure {GameTitle(gameKey)} Folders…", UiTheme.ButtonActive))
                { _gameDataSelectedKey = gameKey; _gameDataModalOpen = true; }
                return;
            }

            var searchRow = Row(22);
            float clrW = _filter.Length > 0 ? 24f : 0f;
            string nextFilter = GUI.TextField(new Rect(searchRow.x, searchRow.y, searchRow.width - clrW - (clrW > 0 ? 3f : 0f), 22), _filter, UiTheme.SearchField);
            if (clrW > 0 && GUI.Button(new Rect(searchRow.xMax - clrW, searchRow.y, clrW, 22), "✕", UiTheme.Button)) nextFilter = "";
            if (nextFilter != _filter) { _filter = nextFilter; _modelScroll = Vector2.zero; }

            var readyMatches = scan.Ready.Where(e =>
                _filter.Length == 0 ||
                e.DisplayName.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.Id.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                e.Identity.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();

            var uncachedMatches = scan.CanImport
                ? scan.Uncached.Where(u =>
                    _filter.Length == 0 ||
                    u.DisplayName.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    u.CatalogId.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToArray()
                : Array.Empty<ExternalModelCatalog.UncachedEntry>();

            // Unified direct list (UmaViewer style): cached and direct-from-package characters together in alphabetical order.
            var items = new List<(string name, ExternalModelCatalog.GmdlEntry ready, ExternalModelCatalog.UncachedEntry uncached)>(readyMatches.Length + uncachedMatches.Length);
            foreach (var e in readyMatches) items.Add((e.DisplayName, e, null));
            foreach (var u in uncachedMatches) items.Add((u.DisplayName, null, u));
            items.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));

            bool anyPortrait = readyMatches.Any(e => !string.IsNullOrEmpty(e.PortraitPath)) ||
                               uncachedMatches.Any(u => !string.IsNullOrEmpty(u.PortraitPath));
            float rowH = anyPortrait ? 38f : 26f;

            string currentPkg = _models[slot].Kind == GuestKind.GmdlPackage ? _models[slot].Root : null;
            int totalRows = items.Count;
            var area = new Rect(r.x, y, r.width, Mathf.Max(40f, r.yMax - y));
            float w = r.width - 18f;
            _modelScroll = GUI.BeginScrollView(area, _modelScroll, new Rect(0, 0, w, totalRows * rowH));
            int first = Mathf.Max(0, (int)(_modelScroll.y / rowH) - 1);
            for (int i = first; i < totalRows && i * rowH < _modelScroll.y + area.height + rowH; i++)
            {
                var rowRect = new Rect(0, i * rowH, w, rowH - 2f);
                var item = items[i];
                if (item.ready != null)
                {
                    var e = item.ready;
                    bool selected = string.Equals(e.PackageDir, currentPkg, StringComparison.OrdinalIgnoreCase);
                    if (i % 2 == 1 && !selected) UiTheme.DrawRowStripe(rowRect);

                    float btnX = 0f;
                    if (anyPortrait)
                    {
                        btnX = 38f;
                        var ptex = GetOrLoadGmdlPortrait(e.PortraitPath);
                        if (ptex) GUI.DrawTexture(new Rect(2f, rowRect.y + 1f, 34f, 34f), ptex, ScaleMode.ScaleToFit);
                    }
                    string txt = $"● {e.DisplayName}";
                    if (GUI.Button(new Rect(btnX, rowRect.y, w - btnX, rowRect.height),
                            new GUIContent(txt, $"[{e.GameTag}] {e.Identity} (cached)\n{e.PackageDir}"),
                            selected ? UiTheme.ListRowSelected : UiTheme.ListRow))
                    {
                        ChooseGuest(slot, new GuestChoice
                        {
                            Kind = GuestKind.GmdlPackage,
                            GameKey = gameKey,
                            GameTag = e.GameTag,
                            Root = e.PackageDir,
                            Id = e.Id,
                            DisplayName = e.DisplayName,
                        });
                    }
                }
                else
                {
                    var u = item.uncached;
                    if (i % 2 == 1) UiTheme.DrawRowStripe(rowRect);
                    float btnX = 0f;
                    if (anyPortrait)
                    {
                        btnX = 38f;
                        var ptex = GetOrLoadGmdlPortrait(u.PortraitPath);
                        if (ptex) GUI.DrawTexture(new Rect(2f, rowRect.y + 1f, 34f, 34f), ptex, ScaleMode.ScaleToFit);
                    }
                    string txt = u.DisplayName;
                    GUI.enabled = _importTask == null;
                    if (GUI.Button(new Rect(btnX, rowRect.y, w - btnX, rowRect.height),
                            new GUIContent(txt, $"Direct import from {GameTitle(gameKey)} package: {u.CatalogId}"), UiTheme.ListRow))
                    {
                        StartCatalogImport(gameKey, scan, u, slot);
                    }
                    GUI.enabled = true;
                }
            }
            GUI.EndScrollView();
        }

        void StartCatalogImport(string gameKey, ExternalModelCatalog.GmdlScanResult scan, ExternalModelCatalog.UncachedEntry entry, int slot)
        {
            if (_importTask != null) return;
            _importCts = new CancellationTokenSource();
            var token = _importCts.Token;
            _importGameKey = gameKey;
            _importDisplayName = entry.DisplayName;
            _importSlot = slot;
            _importSlotGen = (slot >= 0 && slot < _slotSelectionGen.Length) ? _slotSelectionGen[slot] : 0;
            _importCancelling = false;
            _modelMessage = $"Importing {entry.DisplayName}...";
            _importTask = Task.Run(() =>
                ExternalModelCatalog.ImportCharacterSync(gameKey, scan.Paths, scan.ImportCacheDir, entry.CatalogPath, entry.CatalogId, token),
                token);
        }

        void DrawSekaiBrowser(Rect r, float y, int slot)
        {
            Rect Row(float h = 22) { var rect = new Rect(r.x, y, r.width, h); y += h + 3; return rect; }
            if (IsGameScanning("pjsk"))
            {
                GUI.Label(Row(36), "Scanning Project SEKAI cache in background…", UiTheme.Subtitle);
                return;
            }
            if (_sekaiEntries.Length == 0)
            {
                GUI.Label(Row(36), "No cached Project SEKAI characters found.", UiTheme.Hint);
                if (GUI.Button(Row(26), "⚙ Configure Project SEKAI Folders…", UiTheme.ButtonActive))
                { _gameDataSelectedKey = "pjsk"; _gameDataModalOpen = true; }
                return;
            }

            var searchRow = Row(22);
            float clrW = _filter.Length > 0 ? 24f : 0f;
            string nextFilter = GUI.TextField(new Rect(searchRow.x, searchRow.y, searchRow.width - clrW - (clrW > 0 ? 3f : 0f), 22), _filter, UiTheme.SearchField);
            if (clrW > 0 && GUI.Button(new Rect(searchRow.xMax - clrW, searchRow.y, clrW, 22), "✕", UiTheme.Button)) nextFilter = "";
            if (nextFilter != _filter) { _filter = nextFilter; _modelScroll = Vector2.zero; }

            var matches = _filter.Length == 0
                ? _sekaiEntries
                : _sekaiEntries.Where(e =>
                    e.Name.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    e.Id.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();

            string currentId = _models[slot].Kind == GuestKind.Sekai ? _models[slot].Id : null;
            string pdir = ExternalModelCatalog.SekaiPortraitsDir();
            bool anyPortrait = matches.Length > 0 && !string.IsNullOrEmpty(pdir) && SekaiModels.GetPortrait(pdir, matches[0].CharacterId) != null;
            float rowH = anyPortrait ? 38f : 26f;
            var area = new Rect(r.x, y, r.width, Mathf.Max(40f, r.yMax - y));
            float w = r.width - 18f;
            _modelScroll = GUI.BeginScrollView(area, _modelScroll, new Rect(0, 0, w, matches.Length * rowH));
            int first = Mathf.Max(0, (int)(_modelScroll.y / rowH) - 1);
            for (int i = first; i < matches.Length && i * rowH < _modelScroll.y + area.height + rowH; i++)
            {
                var e = matches[i];
                var rowRect = new Rect(0, i * rowH, w, rowH - 1f);
                bool selected = e.Id == currentId;
                if (i % 2 == 1 && !selected) UiTheme.DrawRowStripe(rowRect);
                float btnX = 0f;
                if (anyPortrait)
                {
                    btnX = 38f;
                    var ptex = SekaiModels.GetPortrait(pdir, e.CharacterId);
                    if (ptex) GUI.DrawTexture(new Rect(2f, rowRect.y + 1f, 34f, 34f), ptex, ScaleMode.ScaleToFit);
                }
                string txt = anyPortrait ? e.Name : $"[SEKAI] {e.Name}";
                if (GUI.Button(new Rect(btnX, rowRect.y, w - btnX, rowRect.height),
                        new GUIContent(txt, $"{e.Id} · {e.Height:F2}m"), selected ? UiTheme.ListRowSelected : UiTheme.ListRow))
                {
                    ChooseGuest(slot, new GuestChoice
                    {
                        Kind = GuestKind.Sekai,
                        GameKey = "pjsk",
                        GameTag = "SEKAI",
                        Root = _sekaiDataFolder,
                        AuxRoot = _sekaiAssetsFolder,
                        Id = e.Id,
                        DisplayName = e.Name,
                    });
                }
            }
            GUI.EndScrollView();
        }

        void DrawCustomGmdlBrowser(Rect r, float y, int slot)
        {
            Rect Row(float h = 22) { var rect = new Rect(r.x, y, r.width, h); y += h + 3; return rect; }
            string current = _models[slot].Kind == GuestKind.GmdlCustom ? _models[slot].Id : null;

            if (IsGameScanning("custom"))
            {
                GUI.Label(Row(36), "Scanning custom GMDL folder…", UiTheme.Subtitle);
                return;
            }
            if (_customCatalog.Length == 0)
            {
                GUI.Label(Row(36), "No custom GMDL folder selected.", UiTheme.Hint);
                if (GUI.Button(Row(26), "⚙ Choose Custom GMDL Folder…", UiTheme.ButtonActive))
                { _gameDataSelectedKey = "custom"; _gameDataModalOpen = true; }
                return;
            }

            var tags = new[] { "ALL" }.Concat(_customCatalog.Select(GmdlGameTag).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t)).ToArray();
            if (tags.Length > 2)
            {
                var tagRow = Row(21);
                float tw = tagRow.width / tags.Length;
                for (int i = 0; i < tags.Length; i++)
                {
                    if (GUI.Button(new Rect(tagRow.x + i * tw, tagRow.y, tw - 2f, 21), tags[i],
                            _gmdlTagFilter == tags[i] ? UiTheme.TabActive : UiTheme.Tab))
                    { _gmdlTagFilter = tags[i]; _modelScroll = Vector2.zero; }
                }
            }

            string filter = GUI.TextField(Row(22), _filter, UiTheme.SearchField);
            if (_filter != filter) { _filter = filter; _modelScroll = Vector2.zero; }

            var matches = _customCatalog.Where(s =>
                (_gmdlTagFilter == "ALL" || string.Equals(GmdlGameTag(s), _gmdlTagFilter, StringComparison.OrdinalIgnoreCase)) &&
                (_filter.Length == 0 || s.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();

            var area = new Rect(r.x, y, r.width, Mathf.Max(40f, r.yMax - y));
            float w = r.width - 18f;
            _modelScroll = GUI.BeginScrollView(area, _modelScroll, new Rect(0, 0, w, matches.Length * 24f));
            for (int i = Mathf.Max(0, (int)(_modelScroll.y / 24f)); i < matches.Length && i * 24f < _modelScroll.y + area.height; i++)
            {
                string id = matches[i];
                string display = $"[{GmdlGameTag(id)}] {GmdlShortLabel(id)}";
                if (GUI.Button(new Rect(0, i * 24f, w, 23f), new GUIContent(display, id), id == current ? UiTheme.ListRowSelected : UiTheme.ListRow))
                {
                    ChooseGuest(slot, new GuestChoice
                    {
                        Kind = GuestKind.GmdlCustom,
                        GameKey = "custom",
                        GameTag = GmdlGameTag(id),
                        Root = _customGmdlRoot,
                        Id = id,
                        DisplayName = GmdlShortLabel(id),
                    });
                }
            }
            GUI.EndScrollView();
        }

        bool AllowPortraitLoadThisFrame(int maxPerFrame)
        {
            if (Event.current.type != EventType.Repaint) return false;
            if (_portraitFrame != Time.frameCount)
            {
                _portraitFrame = Time.frameCount;
                _portraitLoadsThisFrame = 0;
            }
            if (_portraitLoadsThisFrame >= maxPerFrame) return false;
            _portraitLoadsThisFrame++;
            return true;
        }

        Texture2D GetOrLoadUmaPortrait(UmaCharaGroup group)
        {
            if (!group.HasPortrait) return null;
            if (_umaPortraits.TryGetValue(group.CharacterId, out var existing)) return existing;
            if (!AllowPortraitLoadThisFrame(2)) return null;
            return _umaPortraits[group.CharacterId] = UmaModels.LoadPortrait(_umaCatalogRoot, group.CharacterId);
        }

        Texture2D GetOrLoadGmdlPortrait(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_gmdlPortraits.TryGetValue(path, out var existing)) return existing;
            if (!AllowPortraitLoadThisFrame(4)) return null;
            return _gmdlPortraits[path] = ExternalModelCatalog.LoadPortrait(path);
        }
    }

    // Native Windows Vista+ IFileDialog picker for folders and files (zero external DLLs).
    internal static class NativeFileDialog
    {
        const uint FOS_OVERWRITEPROMPT = 0x00000002;
        const uint FOS_NOCHANGEDIR = 0x00000008;
        const uint FOS_PICKFOLDERS = 0x00000020;
        const uint FOS_FORCEFILESYSTEM = 0x00000040;
        const uint FOS_FILEMUSTEXIST = 0x00001000;
        const uint SIGDN_FILESYSPATH = 0x80058000;

        static readonly Guid CLSID_FileOpenDialog = new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
        static readonly Guid IID_IShellItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

        [DllImport("user32.dll")]
        static extern IntPtr GetActiveWindow();

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            [PreserveSig] int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            [PreserveSig] int SetFileTypeIndex(uint iFileType);
            [PreserveSig] int GetFileTypeIndex(out uint piFileType);
            [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
            [PreserveSig] int Unadvise(uint dwCookie);
            [PreserveSig] int SetOptions(uint fos);
            [PreserveSig] int GetOptions(out uint pfos);
            [PreserveSig] int SetDefaultFolder(IShellItem psi);
            [PreserveSig] int SetFolder(IShellItem psi);
            [PreserveSig] int GetFolder(out IShellItem ppsi);
            [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
            [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            [PreserveSig] int GetResult(out IShellItem ppsi);
            [PreserveSig] int AddPlace(IShellItem psi, int alignment);
            [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            [PreserveSig] int Close(int hr);
            [PreserveSig] int SetClientGuid(ref Guid guid);
            [PreserveSig] int ClearClientData();
            [PreserveSig] int SetFilter(IntPtr pFilter);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        public static string PickFolder(string title, string initialDir) =>
            ShowDialog(title, initialDir, defaultName: null, pickFolders: true);

        public static string PickFile(string title, string initialPath, string defaultName = null)
        {
            string dir = null;
            if (!string.IsNullOrWhiteSpace(initialPath))
            {
                try { dir = File.Exists(initialPath) ? Path.GetDirectoryName(initialPath) : initialPath; } catch { }
            }
            return ShowDialog(title, dir, defaultName, pickFolders: false);
        }

        static string ShowDialog(string title, string initialDir, string defaultName, bool pickFolders)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            IFileDialog dialog = null;
            IShellItem folderItem = null;
            IShellItem resultItem = null;
            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_FileOpenDialog);
                if (type == null) return null;
                dialog = (IFileDialog)Activator.CreateInstance(type);
                dialog.GetOptions(out uint options);
                options |= FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR;
                options |= pickFolders ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST;
                dialog.SetOptions(options);
                if (!string.IsNullOrEmpty(title)) dialog.SetTitle(title);
                if (!string.IsNullOrEmpty(defaultName)) dialog.SetFileName(defaultName);
                if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                {
                    var iid = IID_IShellItem;
                    if (SHCreateItemFromParsingName(Path.GetFullPath(initialDir), IntPtr.Zero, ref iid, out folderItem) == 0 && folderItem != null)
                        dialog.SetFolder(folderItem);
                }
                if (dialog.Show(GetActiveWindow()) == 0 && dialog.GetResult(out resultItem) == 0 && resultItem != null)
                {
                    if (resultItem.GetDisplayName(SIGDN_FILESYSPATH, out string path) == 0 && !string.IsNullOrWhiteSpace(path))
                        return path;
                }
                return null;
            }
            catch { return null; }
            finally
            {
                if (resultItem != null) Marshal.ReleaseComObject(resultItem);
                if (folderItem != null) Marshal.ReleaseComObject(folderItem);
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
