using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace CGSSViewer.App
{
    // Discovers multi-game external models (Genshin Impact, Honkai: Star Rail,
    // Wuthering Waves, Silver Palace, ZZZ, Project SEKAI) and directly imports
    // playable characters on demand from installed game packages using Aidoru's
    // local model readers (with zero hardcoded machine paths).
    public static class ExternalModelCatalog
    {
        static string mainThreadPersistentDataPath;
        static string mainThreadDataPath;
        static readonly ConcurrentDictionary<string, SemaphoreSlim> ImportLocks = new(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim IconExtractGate = new(2, 2);

        static string QuoteArg(string v)
        {
            if (v == null) return "\"\"";
            string s = v.Replace('\\', '/').Replace("\"", "\\\"");
            return "\"" + s + "\"";
        }

        static void SafeKill(Process proc)
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill();
                    proc.WaitForExit(5000);
                }
            }
            catch { }
        }

        // Call once from Unity main thread (Start) so background Task.Run scans never touch Unity APIs.
        public static void CaptureMainThreadPaths()
        {
            try
            {
                if (!string.IsNullOrEmpty(Application.persistentDataPath))
                    mainThreadPersistentDataPath = Application.persistentDataPath;
                if (!string.IsNullOrEmpty(Application.dataPath))
                    mainThreadDataPath = Application.dataPath;
            }
            catch { }
        }

        static string PersistentDataRoot() => mainThreadPersistentDataPath ?? "";

        public static string SharedModelsCacheDir(string project)
        {
            if (string.IsNullOrWhiteSpace(project)) return "";
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                    return Path.Combine(localAppData, "gamersindo1223", "LiveCache", "models", project);
            }
            catch { }
            string pRoot = PersistentDataRoot();
            return string.IsNullOrEmpty(pRoot) ? "" : Path.Combine(pRoot, "models", project);
        }

        public static string PortraitsCacheDir(string gameKey)
        {
            string project = gameKey switch
            {
                "pjsk" => "Sekai",
                "uma" => "Uma",
                _ => ProjectName(gameKey),
            };
            string root = SharedModelsCacheDir(project);
            return string.IsNullOrEmpty(root) ? "" : Path.Combine(root, "portraits");
        }

        public sealed class GmdlEntry
        {
            public string GameKey;
            public string GameTag;
            public string Id;
            public string Identity;
            public string DisplayName;
            public string DisplayNumber;
            public string PackageDir;
            public string PortraitPath;
        }

        public sealed class UncachedEntry
        {
            public string GameKey;
            public string CatalogId;
            public string DisplayName;
            public string DisplayNumber;
            public string CatalogPath;
            public string PortraitPath;
        }

        public sealed class GamePaths
        {
            public string DataDir;
            public string AssetsDir;
            public string LiveCacheDir;
            public string ToolsDir;
        }

        public sealed class GmdlScanResult
        {
            public GamePaths Paths;
            public GmdlEntry[] Ready = Array.Empty<GmdlEntry>();
            public UncachedEntry[] Uncached = Array.Empty<UncachedEntry>();
            public bool CanImport;
            public bool CanBuildCatalog;
            public string ImportCacheDir;
            public string CatalogPath;
        }

        public static string ProjectName(string gameKey) => gameKey switch
        {
            "genshin" => "Genshin",
            "honkai" => "StarRail",
            "wuwa" => "WuWa",
            "silver-palace" => "SilverPalace",
            "zzz" => "ZZZ",
            _ => "",
        };

        public static string ExpectedGmdlGame(string gameKey) => gameKey switch
        {
            "genshin" => "genshin",
            "honkai" => "starrail",
            "wuwa" => "wutheringwaves",
            "silver-palace" => "silverpalace",
            "zzz" => "zzz",
            _ => "",
        };

        public static string ShortTag(string gameKey) => gameKey switch
        {
            "uma" => "UMA",
            "genshin" => "GI",
            "honkai" => "HSR",
            "wuwa" => "WUWA",
            "silver-palace" => "SILVER",
            "zzz" => "ZZZ",
            "pjsk" => "SEKAI",
            _ => "GMDL",
        };

        public static bool SupportsCatalogBuild(string gameKey) =>
            gameKey == "genshin" || gameKey == "wuwa" || gameKey == "silver-palace";

        static string PropKey(XElement e) => (string)e.Attribute("item") ?? e.Name.LocalName;
        static string Kind(XElement e) => (string)e?.Attribute("type");

        static XElement ElemCI(XElement parent, string key)
        {
            if (parent == null) return null;
            var exact = parent.Element(key);
            if (exact != null) return exact;
            foreach (var child in parent.Elements())
                if (string.Equals(PropKey(child), key, StringComparison.OrdinalIgnoreCase))
                    return child;
            return null;
        }

        static string TextCI(XElement parent, string key) => (string)ElemCI(parent, key);

        static string DetectLocalToolsDir(string umaDir)
        {
            var roots = new List<string>();
            if (!string.IsNullOrEmpty(mainThreadDataPath)) roots.Add(mainThreadDataPath);
            try { if (!string.IsNullOrEmpty(AppContext.BaseDirectory)) roots.Add(AppContext.BaseDirectory); } catch { }
            try { roots.Add(Environment.CurrentDirectory); } catch { }

            foreach (string start in roots)
            {
                try
                {
                    var dir = new DirectoryInfo(start);
                    for (int depth = 0; depth < 7 && dir != null; depth++, dir = dir.Parent)
                    {
                        string cand = Path.Combine(dir.FullName, "tools", "model_import", ".local");
                        if (File.Exists(Path.Combine(cand, "dotnet", "dotnet.exe")) &&
                            Directory.Exists(Path.Combine(cand, "readers")))
                            return Path.GetFullPath(cand);
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(umaDir))
            {
                string cand = Path.GetFullPath(Path.Combine(umaDir, "tools", "model_import", ".local"));
                if (Directory.Exists(cand)) return cand;
            }
            return "";
        }

        static string FindReaderDll(string toolsDir, string worker)
        {
            if (string.IsNullOrWhiteSpace(toolsDir) || string.IsNullOrWhiteSpace(worker)) return null;
            string dir = Path.Combine(toolsDir, "readers", worker);
            string aidoru = Path.Combine(dir, "Aidoru.Import." + worker + ".dll");
            if (File.Exists(aidoru)) return aidoru;
            string uma = Path.Combine(dir, "UmaViewer.Import." + worker + ".dll");
            if (File.Exists(uma)) return uma;
            return null;
        }

        static string ReadCabMapRoot(string binPath)
        {
            if (string.IsNullOrEmpty(binPath) || !File.Exists(binPath)) return null;
            try
            {
                using var fs = File.OpenRead(binPath);
                using var br = new BinaryReader(fs, Encoding.UTF8);
                string root = br.ReadString();
                if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root)) return root;
            }
            catch { }
            return null;
        }

        static string DetectGameInstallDir(string gameKey, string toolsDir, Dictionary<string, string> dataMap)
        {
            // 1. Derive from CABMap header if present (exact install path used when indexing).
            if (gameKey == "genshin" && !string.IsNullOrEmpty(toolsDir))
            {
                string blocks = ReadCabMapRoot(Path.Combine(toolsDir, "Genshin", "genshin.bin"));
                if (!string.IsNullOrEmpty(blocks))
                {
                    // <gameDir>/GenshinImpact_Data/StreamingAssets/AssetBundles/blocks -> up 4
                    var d = new DirectoryInfo(blocks).Parent?.Parent?.Parent?.Parent;
                    if (d != null && d.Exists) return d.FullName;
                }
            }
            else if (gameKey == "zzz" && !string.IsNullOrEmpty(toolsDir))
            {
                string blocks = ReadCabMapRoot(Path.Combine(toolsDir, "ZZZ", "zzz.bin"));
                if (!string.IsNullOrEmpty(blocks))
                {
                    // <gameDir>/ZenlessZoneZero_Data/StreamingAssets/Blocks -> up 3
                    var d = new DirectoryInfo(blocks).Parent?.Parent?.Parent;
                    if (d != null && d.Exists) return d.FullName;
                }
            }

            // 2. Check sibling directories next to any other configured game installation.
            string[] names = gameKey switch
            {
                "genshin" => new[] { "Genshin Impact game", Path.Combine("Genshin Impact", "Genshin Impact game") },
                "honkai" => new[] { "Star Rail Games", Path.Combine("Star Rail", "Games") },
                "zzz" => new[] { "ZenlessZoneZero Game" },
                "wuwa" => new[] { "Wuthering Waves Game", Path.Combine("Wuthering Waves", "Wuthering Waves Game") },
                "silver-palace" => new[] { "Silver Palace", Path.Combine("SilverPalaceGamesGlobal", "Silver Palace") },
                _ => Array.Empty<string>(),
            };
            if (names.Length == 0) return "";

            var searchParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in dataMap.Values)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(v) || !Directory.Exists(v)) continue;
                    var p = Directory.GetParent(v.TrimEnd('\\', '/'));
                    if (p != null && p.Exists)
                    {
                        searchParents.Add(p.FullName);
                        if (p.Parent != null && p.Parent.Exists) searchParents.Add(p.Parent.FullName);
                    }
                }
                catch { }
            }
            try
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(pf) && Directory.Exists(pf)) searchParents.Add(pf);
            }
            catch { }

            foreach (string parent in searchParents)
            {
                foreach (string rel in names)
                {
                    string cand = Path.Combine(parent, rel);
                    if (IsValidInstallDir(gameKey, cand)) return Path.GetFullPath(cand);
                }
            }
            return "";
        }

        public static bool IsValidInstallDir(string gameKey, string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            return gameKey switch
            {
                "genshin" => Directory.Exists(Path.Combine(dir, "GenshinImpact_Data", "StreamingAssets", "AssetBundles", "blocks")) ||
                             Directory.Exists(Path.Combine(dir, "YuanShen_Data", "StreamingAssets", "AssetBundles", "blocks")) ||
                             Directory.Exists(Path.Combine(dir, "StreamingAssets", "AssetBundles", "blocks")),
                "honkai" => File.Exists(Path.Combine(dir, "StarRail_Data", "StreamingAssets", "Asb", "Windows", "M_AsbV.bytes")),
                "zzz" => Directory.Exists(Path.Combine(dir, "ZenlessZoneZero_Data", "StreamingAssets", "Blocks")),
                "wuwa" => Directory.Exists(Path.Combine(dir, "Client", "Content", "Paks")) || Directory.EnumerateFiles(dir, "*.pak").Any(),
                "silver-palace" => Directory.Exists(Path.Combine(dir, "SilverPalace", "Content", "Paks")) || Directory.EnumerateFiles(dir, "*.pak").Any(),
                _ => Directory.Exists(dir),
            };
        }

        static void ReadConfigMaps(string configPath, out Dictionary<string, string> dataMap, out Dictionary<string, string> assetMap)
        {
            dataMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            assetMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath)) return;
            try
            {
                byte[] bytes = File.ReadAllBytes(configPath);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas { MaxDepth = 32 });
                var root = XElement.Load(reader);
                void Fill(string section, Dictionary<string, string> dest)
                {
                    var el = root.Element(section);
                    if (el == null || Kind(el) != "object") return;
                    foreach (var item in el.Elements())
                    {
                        string val = (string)item;
                        if (!string.IsNullOrWhiteSpace(val))
                            dest[PropKey(item)] = val.Trim();
                    }
                }
                Fill("external_game_datapath", dataMap);
                Fill("external_game_assetpath", assetMap);
            }
            catch { }
        }

        public static GamePaths ResolvePaths(string gameKey, string configPath, string overrideData = null, string overrideAssets = null)
        {
            string cfg = !string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath)
                ? Path.GetFullPath(configPath)
                : UmaModels.DetectDefaultConfigPath();
            ReadConfigMaps(cfg, out var dataMap, out var assetMap);

            string umaDir = !string.IsNullOrEmpty(cfg) ? Path.GetDirectoryName(cfg) : null;
            string tools = DetectLocalToolsDir(umaDir);
            string project = ProjectName(gameKey);

            string data = !string.IsNullOrWhiteSpace(overrideData) ? overrideData.Trim().Trim('"')
                : (dataMap.TryGetValue(gameKey, out var d) ? d : "");
            if (string.IsNullOrWhiteSpace(data) || !Directory.Exists(data))
            {
                string detected = DetectGameInstallDir(gameKey, tools, dataMap);
                if (!string.IsNullOrEmpty(detected)) data = detected;
            }

            string assets = !string.IsNullOrWhiteSpace(overrideAssets) ? overrideAssets.Trim().Trim('"')
                : (assetMap.TryGetValue(gameKey, out var a) ? a : "");
            string liveCache = "";

            if (!string.IsNullOrEmpty(umaDir))
            {
                if (!string.IsNullOrEmpty(project))
                {
                    string candLive = Path.GetFullPath(Path.Combine(umaDir, "..", "LiveCache", "models", project));
                    if (Directory.Exists(candLive)) liveCache = candLive;

                    if (string.IsNullOrWhiteSpace(assets) || !Directory.Exists(assets))
                    {
                        string candModelData = Path.GetFullPath(Path.Combine(umaDir, "..", "UmaViewerModelData", project, "cache"));
                        if (Directory.Exists(candModelData)) assets = candModelData;
                    }
                }
                else if (string.Equals(gameKey, "pjsk", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(data) || !Directory.Exists(data))
                    {
                        string candData = Path.GetFullPath(Path.Combine(umaDir, "..", "..", "ProSek", "cache", "desktop", "data"));
                        if (Directory.Exists(candData)) data = candData;
                    }
                    if (string.IsNullOrWhiteSpace(assets) || !Directory.Exists(assets))
                    {
                        string candAssets = Path.GetFullPath(Path.Combine(umaDir, "..", "..", "ProSek", "cache", "decoded_cache", "unityfs"));
                        if (Directory.Exists(candAssets)) assets = candAssets;
                    }
                }
            }

            return new GamePaths
            {
                DataDir = data ?? "",
                AssetsDir = assets ?? "",
                LiveCacheDir = liveCache ?? "",
                ToolsDir = tools ?? "",
            };
        }

        public static GmdlScanResult ScanGmdlGame(string gameKey, string configPath, string overrideData = null, string overrideAssets = null)
        {
            var paths = ResolvePaths(gameKey, configPath, overrideData, overrideAssets);
            var expected = ExpectedGmdlGame(gameKey);
            var result = new GmdlScanResult { Paths = paths };
            if (string.IsNullOrEmpty(expected)) return result;

            var folders = new List<string>();
            string catalogPath = null;

            void TryAdoptCatalog(string file)
            {
                if (catalogPath != null || string.IsNullOrWhiteSpace(file)) return;
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 0 && fi.Length <= (32 << 20) &&
                        (fi.Attributes & FileAttributes.ReparsePoint) == 0)
                        catalogPath = fi.FullName;
                }
                catch { }
            }

            void AddSource(string input, bool allowSelf)
            {
                if (string.IsNullOrWhiteSpace(input) || !Directory.Exists(input)) return;
                try
                {
                    var root = new DirectoryInfo(input);
                    if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return;
                    if (root.Parent != null && string.Equals(root.Parent.Name, "cache", StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(root.Name, "re_samples", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(root.Name, "models", StringComparison.OrdinalIgnoreCase)))
                        root = root.Parent;

                    string cache = Path.Combine(root.FullName, "cache");
                    if (!Directory.Exists(cache)) cache = root.FullName;
                    if ((File.GetAttributes(cache) & FileAttributes.ReparsePoint) != 0) return;

                    if (gameKey == "genshin") TryAdoptCatalog(Path.Combine(cache, "genshin.json"));
                    else if (gameKey == "zzz") TryAdoptCatalog(Path.Combine(cache, "zzz.json"));
                    else TryAdoptCatalog(Path.Combine(cache, "catalog.json"));

                    bool addedChild = false;
                    foreach (string sub in new[] { "re_samples", "models" })
                    {
                        string child = Path.Combine(cache, sub);
                        if (Directory.Exists(child))
                        {
                            folders.Add(child);
                            addedChild = true;
                        }
                    }
                    if (!addedChild && allowSelf) folders.Add(root.FullName);
                }
                catch { }
            }

            string project = ProjectName(gameKey);
            string sharedCache = SharedModelsCacheDir(project);
            string pRoot = PersistentDataRoot();
            string persistentCache = !string.IsNullOrEmpty(pRoot) ? Path.Combine(pRoot, "models", project) : "";

            // Prefer newly built catalogs in shared/persistent cache over staged catalogs in tools/model_import/.local
            // so direct package import picks up refreshed indexes without stale shadowing.
            foreach (string cdir in new[] { sharedCache, persistentCache })
            {
                if (string.IsNullOrEmpty(cdir)) continue;
                if (gameKey == "genshin") TryAdoptCatalog(Path.Combine(cdir, "genshin.json"));
                else if (gameKey == "zzz") TryAdoptCatalog(Path.Combine(cdir, "zzz.json"));
                else TryAdoptCatalog(Path.Combine(cdir, "catalog.json"));
            }
            if (!string.IsNullOrWhiteSpace(paths.ToolsDir))
            {
                if (gameKey == "genshin")
                    TryAdoptCatalog(Path.Combine(paths.ToolsDir, "Genshin", "genshin.json"));
                else if (gameKey == "zzz")
                    TryAdoptCatalog(Path.Combine(paths.ToolsDir, "ZZZ", "zzz.json"));
                else if (!string.IsNullOrEmpty(project))
                    TryAdoptCatalog(Path.Combine(paths.ToolsDir, "catalogs", project, "catalog.json"));
            }

            AddSource(paths.AssetsDir, allowSelf: true);
            AddSource(paths.DataDir, allowSelf: string.IsNullOrWhiteSpace(paths.AssetsDir));

            if (!string.IsNullOrEmpty(sharedCache) && Directory.Exists(sharedCache))
                folders.Add(sharedCache);
            if (!string.IsNullOrEmpty(persistentCache) && Directory.Exists(persistentCache))
                folders.Add(persistentCache);
            if (!string.IsNullOrWhiteSpace(paths.LiveCacheDir) && Directory.Exists(paths.LiveCacheDir))
                folders.Add(paths.LiveCacheDir);

            var portraitRoots = new List<string>();
            foreach (string cdir in new[] { sharedCache, paths.LiveCacheDir, persistentCache })
            {
                if (string.IsNullOrWhiteSpace(cdir)) continue;
                string prNative = Path.Combine(cdir, "portraits");
                if (Directory.Exists(prNative) && !portraitRoots.Contains(prNative, StringComparer.OrdinalIgnoreCase))
                    portraitRoots.Add(prNative);
                string prLegacy = Path.Combine(cdir, "portraits-v2");
                if (Directory.Exists(prLegacy) && !portraitRoots.Contains(prLegacy, StringComparer.OrdinalIgnoreCase))
                    portraitRoots.Add(prLegacy);
            }

            string FindPortrait(string folderName, string identity)
            {
                if (portraitRoots.Count == 0) return null;
                var keys = new List<string>(3);
                if (!string.IsNullOrEmpty(folderName) && folderName.Length == 24) keys.Add(folderName.ToUpperInvariant());
                if (!string.IsNullOrEmpty(identity)) keys.Add(HashId(identity));
                if (!string.IsNullOrEmpty(folderName)) keys.Add(HashId("local_" + gameKey + "_" + folderName));
                // Prefer native PNG character icons over legacy software-rendered .rgba portraits.
                foreach (string pr in portraitRoots)
                {
                    foreach (string k in keys)
                    {
                        string png = Path.Combine(pr, k + ".png");
                        if (File.Exists(png)) return png;
                    }
                }
                foreach (string pr in portraitRoots)
                {
                    foreach (string k in keys)
                    {
                        string rgba = Path.Combine(pr, k + ".rgba");
                        if (File.Exists(rgba)) return rgba;
                    }
                }
                return null;
            }

            var labels = new Dictionary<string, (string number, string name)>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(catalogPath))
                ReadCatalogLabels(catalogPath, gameKey, expected, labels);

            var ready = new List<GmdlEntry>();
            var seenIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (string dir in Directory.EnumerateDirectories(folder).Prepend(folder))
                    {
                        if (!GmdlModels.IsPackageDirectory(dir)) continue;
                        var meta = GmdlModels.TryReadMeta(dir);
                        if (meta == null) continue;
                        if (!string.Equals(meta.Game, expected, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.Equals(meta.Category, "character", StringComparison.OrdinalIgnoreCase)) continue;
                        if (meta.MeshNames == null || meta.MeshNames.Length == 0) continue;
                        if (meta.MeshNames.All(m => m.IndexOf("_Face", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                        if (gameKey == "wuwa" && (WuWaPartialMeshRegex.IsMatch(meta.Name ?? "") || WuWaPartialMeshRegex.IsMatch(meta.Id ?? ""))) continue;
                        if (gameKey == "honkai" && HsrSkipMeshRegex.IsMatch(meta.Name ?? "")) continue;

                        string dirName = Path.GetFileName(dir.TrimEnd('\\', '/'));
                        string identity = !string.IsNullOrEmpty(meta.Id) ? meta.Id : dirName;
                        if (!seenIdentities.Add(identity)) continue;

                        string id = dirName;
                        if (string.IsNullOrEmpty(id) || id.Length > 72 || !seenIds.Add(id))
                            id = HashId(identity);

                        string displayName, displayNumber = null;
                        if (labels.TryGetValue(identity, out var label))
                        {
                            displayName = label.name;
                            displayNumber = label.number;
                        }
                        else
                        {
                            displayName = FormatDisplayName(gameKey, identity, !string.IsNullOrEmpty(meta.Name) ? meta.Name : identity);
                        }

                        ready.Add(new GmdlEntry
                        {
                            GameKey = gameKey,
                            GameTag = ShortTag(gameKey),
                            Id = id,
                            Identity = identity,
                            DisplayName = displayName,
                            DisplayNumber = displayNumber,
                            PackageDir = Path.GetFullPath(dir),
                            PortraitPath = FindPortrait(dirName, identity),
                        });
                    }
                }
                catch { }
            }

            var uncached = new List<UncachedEntry>();
            if (!string.IsNullOrEmpty(catalogPath))
            {
                foreach (var kv in labels)
                {
                    if (seenIdentities.Contains(kv.Key)) continue;
                    uncached.Add(new UncachedEntry
                    {
                        GameKey = gameKey,
                        CatalogId = kv.Key,
                        DisplayName = kv.Value.name,
                        DisplayNumber = kv.Value.number,
                        CatalogPath = catalogPath,
                        PortraitPath = FindPortrait(null, kv.Key),
                    });
                }
            }

            result.Ready = ready.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
            result.Uncached = uncached.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
            // Store runtime-imported packages & portraits in the shared LocalAppData LiveCache
            // so UmaViewer and sibling viewers reuse the exact same cache without re-extracting.
            result.ImportCacheDir = !string.IsNullOrEmpty(sharedCache)
                ? sharedCache
                : (!string.IsNullOrEmpty(persistentCache) ? persistentCache : paths.LiveCacheDir);
            result.CatalogPath = catalogPath;
            result.CanImport = CheckImportReady(gameKey, paths);
            result.CanBuildCatalog = result.CanImport && SupportsCatalogBuild(gameKey);
            return result;
        }

        public static string SekaiPortraitsDir() => PortraitsCacheDir("pjsk");

        public static bool SupportsNativeIcons(string gameKey) =>
            gameKey == "genshin" || gameKey == "honkai" || gameKey == "wuwa" ||
            gameKey == "zzz" || gameKey == "silver-palace" || gameKey == "pjsk";

        public static void ExtractNativeIconsSync(string gameKey, GamePaths paths, string cacheDir, string catalogPath, CancellationToken token)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            if (!SupportsNativeIcons(gameKey)) return;
            if (paths == null || string.IsNullOrWhiteSpace(paths.ToolsDir)) return;
            IconExtractGate.Wait(token);
            try
            {
                ExtractNativeIconsUnlocked(gameKey, paths, cacheDir, catalogPath, token);
            }
            finally
            {
                IconExtractGate.Release();
            }
        }

        static void ExtractNativeIconsUnlocked(string gameKey, GamePaths paths, string cacheDir, string catalogPath, CancellationToken token)
        {
            if (gameKey == "pjsk")
            {
                if (string.IsNullOrWhiteSpace(paths.DataDir) || !Directory.Exists(paths.DataDir)) return;
                string pjskOut = SekaiPortraitsDir();
                if (string.IsNullOrWhiteSpace(pjskOut)) return;
                string rt = Path.Combine(paths.ToolsDir, "dotnet", "dotnet.exe");
                string rdr = FindReaderDll(paths.ToolsDir, "StarRail");
                if (!File.Exists(rt) || rdr == null) return;
                Directory.CreateDirectory(pjskOut);
                string pjskArgs = QuoteArg(rdr) + " --extract-icons --game pjsk --game-dir " + QuoteArg(paths.DataDir) + " --out " + QuoteArg(pjskOut);
                var pjskStart = new ProcessStartInfo(rt, pjskArgs) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = pjskOut };
                pjskStart.EnvironmentVariables["DOTNET_ROOT"] = Path.GetDirectoryName(rt);
                pjskStart.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";
                using var pjskProc = Process.Start(pjskStart);
                if (pjskProc == null) return;
                var pjskTimer = Stopwatch.StartNew();
                while (!pjskProc.WaitForExit(200))
                {
                    if (!token.IsCancellationRequested && pjskTimer.Elapsed.TotalMinutes < 1.0) continue;
                    SafeKill(pjskProc);
                    return;
                }
                return;
            }
            if (!IsValidInstallDir(gameKey, paths.DataDir)) return;
            if (string.IsNullOrWhiteSpace(catalogPath) || !File.Exists(catalogPath)) return;

            string project = ProjectName(gameKey);
            string worker = (gameKey == "genshin" || gameKey == "zzz") ? "StarRail" : project;
            string runtime = Path.Combine(paths.ToolsDir, "dotnet", "dotnet.exe");
            string reader = FindReaderDll(paths.ToolsDir, worker);
            if (!File.Exists(runtime) || reader == null) return;

            string outDir = PortraitsCacheDir(gameKey);
            if (string.IsNullOrWhiteSpace(outDir) && !string.IsNullOrWhiteSpace(cacheDir))
                outDir = Path.Combine(cacheDir, "portraits");
            if (string.IsNullOrWhiteSpace(outDir)) return;
            Directory.CreateDirectory(outDir);

            string args = QuoteArg(reader) + " --extract-icons";
            if (worker == "StarRail")
            {
                string gameArg = gameKey == "genshin" ? "genshin" : (gameKey == "zzz" ? "zzz" : "starrail");
                args += " --game " + gameArg;
            }
            args += " --game-dir " + QuoteArg(paths.DataDir) +
                    " --catalog " + QuoteArg(catalogPath) +
                    " --out " + QuoteArg(outDir);
            if (worker != "StarRail")
            {
                string settings = Path.Combine(paths.ToolsDir, "settings", project);
                string keysFile = Path.Combine(settings, "reader.json");
                if (File.Exists(keysFile)) args += " --keys " + QuoteArg(keysFile);
                string oodleFile = Path.Combine(paths.ToolsDir, "readers", project, "oodle-data-shared.dll");
                if (File.Exists(oodleFile)) args += " --oodle " + QuoteArg(oodleFile);
                if (gameKey == "silver-palace")
                {
                    string usmapFile = Path.Combine(settings, "mapping.usmap");
                    if (File.Exists(usmapFile)) args += " --usmap " + QuoteArg(usmapFile);
                    string extra = Path.Combine(settings, "extra.json");
                    if (File.Exists(extra)) args += " --settings-extra " + QuoteArg(extra);
                }
            }

            var start = new ProcessStartInfo(runtime, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = outDir,
            };
            start.EnvironmentVariables["DOTNET_ROOT"] = Path.GetDirectoryName(runtime);
            start.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";

            using var proc = Process.Start(start);
            if (proc == null) return;
            var timer = Stopwatch.StartNew();
            double timeoutMinutes = gameKey == "genshin" ? 5.0 : 2.0;
            while (!proc.WaitForExit(250))
            {
                if (!token.IsCancellationRequested && timer.Elapsed.TotalMinutes < timeoutMinutes) continue;
                SafeKill(proc);
                return;
            }
        }

        static bool CheckImportReady(string gameKey, GamePaths paths)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
            if (string.IsNullOrWhiteSpace(paths.ToolsDir) || !IsValidInstallDir(gameKey, paths.DataDir))
                return false;
            string project = ProjectName(gameKey);
            if (string.IsNullOrEmpty(project)) return false;
            string worker = (gameKey == "zzz" || gameKey == "genshin") ? "StarRail" : project;
            string runtime = Path.Combine(paths.ToolsDir, "dotnet", "dotnet.exe");
            return File.Exists(runtime) && FindReaderDll(paths.ToolsDir, worker) != null;
        }

        public static string BuildCatalogSync(string gameKey, GamePaths paths, string cacheDir, CancellationToken token)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("Model readers require Windows.");
            if (!SupportsCatalogBuild(gameKey))
                throw new NotSupportedException("Catalog indexing is not supported for " + gameKey);
            if (!IsValidInstallDir(gameKey, paths.DataDir))
                throw new DirectoryNotFoundException("Game installation folder not found.");

            string project = ProjectName(gameKey);
            string worker = gameKey == "genshin" ? "StarRail" : project;
            string runtime = Path.Combine(paths.ToolsDir, "dotnet", "dotnet.exe");
            string reader = FindReaderDll(paths.ToolsDir, worker);
            if (!File.Exists(runtime) || reader == null)
                throw new FileNotFoundException("Aidoru local model readers not found.");

            string targetDir = gameKey == "genshin"
                ? (!string.IsNullOrEmpty(cacheDir) ? cacheDir : Path.Combine(paths.ToolsDir, "Genshin"))
                : (!string.IsNullOrEmpty(cacheDir) ? cacheDir : Path.Combine(paths.ToolsDir, "catalogs", project));
            Directory.CreateDirectory(targetDir);
            string outArg = gameKey == "genshin" ? targetDir : Path.Combine(targetDir, "catalog.json");

            string args = QuoteArg(reader) + " --build-catalog";
            if (gameKey == "genshin") args += " --game genshin";
            args += " --game-dir " + QuoteArg(paths.DataDir) + " --out " + QuoteArg(outArg);
            if (worker != "StarRail")
            {
                string settings = Path.Combine(paths.ToolsDir, "settings", project);
                string keysFile = Path.Combine(settings, "reader.json");
                if (File.Exists(keysFile)) args += " --keys " + QuoteArg(keysFile);
                string oodleFile = Path.Combine(paths.ToolsDir, "readers", project, "oodle-data-shared.dll");
                if (File.Exists(oodleFile)) args += " --oodle " + QuoteArg(oodleFile);
                if (gameKey == "silver-palace")
                {
                    string usmapFile = Path.Combine(settings, "mapping.usmap");
                    if (File.Exists(usmapFile)) args += " --usmap " + QuoteArg(usmapFile);
                    string extra = Path.Combine(settings, "extra.json");
                    if (File.Exists(extra)) args += " --settings-extra " + QuoteArg(extra);
                }
            }

            var start = new ProcessStartInfo(runtime, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = targetDir,
            };
            start.EnvironmentVariables["DOTNET_ROOT"] = Path.GetDirectoryName(runtime);
            start.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";

            using var proc = Process.Start(start) ?? throw new IOException("Unable to start local model reader.");
            var timer = Stopwatch.StartNew();
            double timeoutMinutes = gameKey == "genshin" ? 10.0 : 4.0;
            while (!proc.WaitForExit(250))
            {
                if (!token.IsCancellationRequested && timer.Elapsed.TotalMinutes < timeoutMinutes) continue;
                SafeKill(proc);
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("Catalog indexing timed out.");
            }
            if (proc.ExitCode != 0)
                throw new InvalidDataException($"{project} indexer failed (exit {proc.ExitCode}).");

            return gameKey == "genshin" ? Path.Combine(targetDir, "genshin.json") : outArg;
        }

        public static string ImportCharacterSync(string gameKey, GamePaths paths, string cacheDir, string catalogPath, string catalogId, CancellationToken token)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("Model readers require Windows.");
            if (string.IsNullOrWhiteSpace(paths.DataDir) || !Directory.Exists(paths.DataDir))
                throw new DirectoryNotFoundException("Game installation folder not found.");
            if (string.IsNullOrWhiteSpace(cacheDir))
                throw new ArgumentException("Import cache folder is not configured.", nameof(cacheDir));
            if (string.IsNullOrWhiteSpace(catalogPath) || !File.Exists(catalogPath))
                throw new FileNotFoundException("Model catalog file not found.");
            if (string.IsNullOrWhiteSpace(catalogId) || catalogId.Length > 160 ||
                catalogId.Any(c => c > 127 || (!char.IsLetterOrDigit(c) && c != '_' && c != '-')))
                throw new InvalidDataException("Invalid catalog ID.");
            if (ModelVariant.IsChibi(catalogId))
                throw new InvalidDataException("Chibi models are not supported.");

            string project = ProjectName(gameKey);
            string worker = (gameKey == "zzz" || gameKey == "genshin") ? "StarRail" : project;
            string runtime = Path.Combine(paths.ToolsDir, "dotnet", "dotnet.exe");
            string reader = FindReaderDll(paths.ToolsDir, worker);
            if (!File.Exists(runtime) || reader == null)
                throw new FileNotFoundException("Local model readers not found.");

            string dest = Path.Combine(cacheDir, HashId(catalogId));
            var gate = ImportLocks.GetOrAdd(dest, _ => new SemaphoreSlim(1, 1));
            gate.Wait(token);
            try
            {
                if (Directory.Exists(dest) && GmdlModels.IsPackageDirectory(dest)) return dest;

                Directory.CreateDirectory(cacheDir);
                string work = Path.Combine(cacheDir, ".import-" + Guid.NewGuid().ToString("N"));
                string output = Path.Combine(work, "result");

                string args = QuoteArg(reader) + " --game-dir " + QuoteArg(paths.DataDir) +
                              " --catalog " + QuoteArg(catalogPath) +
                              " --extract " + QuoteArg(catalogId) +
                              " --out " + QuoteArg(output);
                if (worker != "StarRail")
                {
                    string settings = Path.Combine(paths.ToolsDir, "settings", project);
                    args += " --keys " + QuoteArg(Path.Combine(settings, "reader.json"));
                    args += " --oodle " + QuoteArg(Path.Combine(paths.ToolsDir, "readers", project, "oodle-data-shared.dll"));
                    if (gameKey == "silver-palace")
                    {
                        args += " --usmap " + QuoteArg(Path.Combine(settings, "mapping.usmap"));
                        string extra = Path.Combine(settings, "extra.json");
                        if (File.Exists(extra)) args += " --settings-extra " + QuoteArg(extra);
                    }
                }

                Directory.CreateDirectory(work);
                try
                {
                    var start = new ProcessStartInfo(runtime, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = work,
                    };
                    start.EnvironmentVariables["TEMP"] = start.EnvironmentVariables["TMP"] = work;
                    start.EnvironmentVariables["DOTNET_ROOT"] = Path.GetDirectoryName(runtime);
                    start.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";

                    using var proc = Process.Start(start) ?? throw new IOException("Unable to start local model reader.");
                    var timer = Stopwatch.StartNew();
                    while (!proc.WaitForExit(200))
                    {
                        if (!token.IsCancellationRequested && timer.Elapsed.TotalMinutes < 4.0) continue;
                        SafeKill(proc);
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("Model import timed out.");
                    }
                    if (proc.ExitCode != 0)
                        throw new InvalidDataException($"{project} reader failed (exit {proc.ExitCode}).");

                    if (!GmdlModels.IsPackageDirectory(output))
                        throw new InvalidDataException("Incomplete imported GMDL package.");

                    if (Directory.Exists(dest))
                    {
                        if (GmdlModels.IsPackageDirectory(dest)) return dest;
                        Directory.Delete(dest, true);
                    }
                    Directory.Move(output, dest);
                    return dest;
                }
                finally
                {
                    try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
                }
            }
            finally
            {
                gate.Release();
            }
        }

        static readonly Regex WuWaPartialMeshRegex = new Regex(
            @"_(?:Up\d*|Hair\d*|Tail\d*|Body|SMM|BKM|\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex HsrSkipMeshRegex = new Regex(
            @"(?:^avatar_(?:empty|activitysummon|avatarchange|gridfight)_|_effect$|effect_\d+$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static void ReadCatalogLabels(string path, string gameKey, string expected,
            Dictionary<string, (string number, string name)> labels)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                // Strip UTF-8 BOM if present before DataContractJsonSerializer XML parsing.
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                    bytes = bytes.Skip(3).ToArray();
                using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas { MaxDepth = 32 });
                var root = XElement.Load(reader);
                if (!string.Equals(TextCI(root, "game"), expected, StringComparison.OrdinalIgnoreCase)) return;
                var modelsEl = ElemCI(root, "models");
                if (modelsEl == null || Kind(modelsEl) != "array") return;

                // For HSR, collect available art_* stems first so duplicate combat avatar_* entries are hidden.
                HashSet<string> hsrArtStems = null;
                if (gameKey == "honkai")
                {
                    hsrArtStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in modelsEl.Elements())
                    {
                        if (!string.Equals(TextCI(item, "category"), "character", StringComparison.OrdinalIgnoreCase)) continue;
                        string n = TextCI(item, "name");
                        if (!string.IsNullOrEmpty(n) && n.StartsWith("art_", StringComparison.OrdinalIgnoreCase))
                            hsrArtStems.Add(n.Substring(4));
                    }
                }

                var pending = new List<(string id, string number, string rawName, string displayName)>();
                int row = 0;
                foreach (var item in modelsEl.Elements())
                {
                    row++;
                    string cat = TextCI(item, "category");
                    if (!string.Equals(cat, "character", StringComparison.OrdinalIgnoreCase)) continue;
                    string id = TextCI(item, "id");
                    string name = TextCI(item, "name");
                    if (string.IsNullOrWhiteSpace(id) || id.Length > 160 || string.IsNullOrWhiteSpace(name) || name.Length > 160) continue;
                    var hasSkinnedEl = ElemCI(item, "hasSkinnedMesh");
                    if ((bool?)hasSkinnedEl == false || GmdlModels.IsChibi(item) ||
                        ModelVariant.IsChibi(id) || ModelVariant.IsChibi(name) || ModelVariant.IsChibi(TextCI(item, "variant"))) continue;
                    string assetClass = TextCI(item, "assetClass");
                    if (!string.IsNullOrEmpty(assetClass) && !string.Equals(assetClass, "SkeletalMesh", StringComparison.OrdinalIgnoreCase)) continue;
                    if (gameKey == "silver-palace" && name.IndexOf("_Body", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (gameKey == "wuwa" && WuWaPartialMeshRegex.IsMatch(name)) continue;
                    if (gameKey == "honkai")
                    {
                        if (HsrSkipMeshRegex.IsMatch(name)) continue;
                        if (name.StartsWith("avatar_", StringComparison.OrdinalIgnoreCase) &&
                            hsrArtStems != null && hsrArtStems.Contains(name.Substring(7)))
                            continue;
                    }
                    if (!labels.ContainsKey(id))
                        pending.Add((id, "#" + row.ToString("D4", CultureInfo.InvariantCulture), name, FormatDisplayName(gameKey, id, name)));
                }

                // Disambiguate any remaining duplicate display names so no two rows look identical.
                var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in pending)
                {
                    nameCounts.TryGetValue(p.displayName, out int c);
                    nameCounts[p.displayName] = c + 1;
                }
                var seenNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in pending)
                {
                    string finalName = p.displayName;
                    if (nameCounts.TryGetValue(p.displayName, out int total) && total > 1)
                    {
                        seenNames.TryGetValue(p.displayName, out int idx);
                        seenNames[p.displayName] = idx + 1;
                        string tag = p.rawName;
                        if (gameKey == "honkai" && tag.StartsWith("avatar_", StringComparison.OrdinalIgnoreCase))
                            tag = "Avatar";
                        else if (gameKey == "honkai" && tag.StartsWith("art_", StringComparison.OrdinalIgnoreCase))
                            tag = "Art";
                        else if (gameKey == "wuwa")
                        {
                            var md = Regex.Match(tag, @"Md(\d+)", RegexOptions.IgnoreCase);
                            tag = md.Success ? "Md" + md.Groups[1].Value : (idx + 1).ToString(CultureInfo.InvariantCulture);
                        }
                        else
                        {
                            tag = (idx + 1).ToString(CultureInfo.InvariantCulture);
                        }
                        finalName = $"{p.displayName} ({tag})";
                    }
                    if (!labels.ContainsKey(p.id))
                        labels.Add(p.id, (p.number, finalName));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[models] Optional catalog skipped (" + Path.GetFileName(path) + "): " + e.Message);
            }
        }

        public static string FormatDisplayName(string gameKey, string id, string name)
        {
            if (gameKey == "zzz") return string.IsNullOrWhiteSpace(name) ? id : name.Trim();
            if (gameKey == "genshin")
            {
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("Avatar_", StringComparison.OrdinalIgnoreCase))
                    return name.Trim();
                var gm = Regex.Match(id ?? "", @"^Avatar_(?:Girl|Lady|Boy|Male|Loli)_[^_]+_([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
                if (gm.Success)
                {
                    string s = Regex.Replace(gm.Groups[1].Value, @"(?<=[a-z])(?=[A-Z])", " ");
                    return s.Trim();
                }
            }
            string variantTag = null;
            if (gameKey == "honkai")
            {
                string stem = Regex.Replace(name ?? "", @"^(art_|avatar_|player_[^_]+_)", "", RegexOptions.IgnoreCase);
                var hm = Regex.Match(stem, @"^(.*?)_([0-9]{2})(?:_(.*))?$");
                if (hm.Success)
                {
                    name = hm.Groups[1].Value;
                    string num = hm.Groups[2].Value;
                    string extra = hm.Groups[3].Value;
                    if (!string.IsNullOrEmpty(extra))
                        variantTag = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(extra.Replace('_', ' ').Trim());
                    else if (num != "00")
                        variantTag = num;
                }
                else
                {
                    name = stem;
                }
            }
            else if (gameKey == "wuwa" || gameKey == "silver-palace")
            {
                string raw = name ?? "";
                var m = Regex.Match(id ?? "",
                    gameKey == "wuwa" ? @"^Aki_Character_Role_[^_]+_([^_]+)_" : @"^artres_charres_hero_([^_]+)_",
                    RegexOptions.IgnoreCase);
                if (m.Success) name = m.Groups[1].Value;
                else if (gameKey == "wuwa") name = Regex.Replace(raw, @"^(Mod_)?R\d+T\d+|Md\d+.*$", "");

                if (gameKey == "wuwa")
                {
                    var md = Regex.Match(raw, @"Md(\d+)", RegexOptions.IgnoreCase);
                    if (md.Success && md.Groups[1].Value != "10011")
                    {
                        string code = md.Groups[1].Value;
                        variantTag = (code.Length >= 5 && code[0] >= '2' && code[0] <= '9')
                            ? "Form " + code[0]
                            : "Md" + code;
                    }
                }
            }
            name = (name ?? "").Replace('_', ' ').Trim();
            string formatted = string.IsNullOrEmpty(name) ? "Model" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
            return string.IsNullOrEmpty(variantTag) ? formatted : $"{formatted} ({variantTag})";
        }

        const int PortraitSize = 128;

        public static Texture2D LoadPortrait(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length < 32 || info.Length > (4 << 20) ||
                        (info.Attributes & FileAttributes.ReparsePoint) != 0)
                        return null;
                    byte[] bytes = File.ReadAllBytes(path);
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (!tex.LoadImage(bytes, true))
                    {
                        UnityEngine.Object.Destroy(tex);
                        return null;
                    }
                    tex.wrapMode = TextureWrapMode.Clamp;
                    return tex;
                }
                catch { return null; }
            }
            return LoadRgbaPortrait(path);
        }

        public static Texture2D LoadRgbaPortrait(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != PortraitSize * PortraitSize * 4 ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    return null;
                byte[] bytes = File.ReadAllBytes(path);
                bool hasAlpha = false;
                for (int i = 3; i < bytes.Length; i += 4)
                    if (bytes[i] != 0) { hasAlpha = true; break; }
                if (!hasAlpha) return null;
                var tex = new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32, false);
                tex.LoadRawTextureData(bytes);
                tex.Apply(false, true);
                return tex;
            }
            catch { return null; }
        }

        static string HashId(string id)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(id)), 0, 12).Replace("-", "");
        }
    }
}
