using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CGSSViewer.App
{
    public static class UmaModels
    {
        const string Body = "3d/chara/body/bdy", Head = "3d/chara/head/chr", Tail = "3d/chara/tail/tail";
        static string Prefab(string folder) => folder + "/pfb_" + Path.GetFileName(folder);

        public sealed class Entry
        {
            public string Id;
            public string CharacterId;
            public string CharacterName;
            public string CostumeId;
            public string DressId;
            public string DressName;
            public bool IsGeneric;
            public int BodyType;
            public int BodyTypeSub;
            public int BodySetting;
            public string[] ColorSetIds = Array.Empty<string>();
            public string DefaultColorSetId;
            public bool HasPortrait;
        }

        internal sealed class ColorSet
        {
            public string Id;
            public string DressId;
            public int AreaMapId;
            public string R1, R2, G1, G2, B1, B2;
            public string TR1, TR2, TG1, TG2, TB1, TB2;
        }

        sealed class Model
        {
            public string Body, Head, Tail;
            public string[] BodyMaps, TailMaps;
            public string BodyFolder, BodyStem, ZekkenNum;
            public int Variant, BodyType, BodyTypeSub, BodySetting;
            public Entry Info;
        }

        readonly struct MetaRow
        {
            public readonly string Hash, Deps;
            public readonly long Key;
            public MetaRow(string hash, string deps, long key) { Hash = hash; Deps = deps; Key = key; }
        }

        static readonly object CatalogLock = new object();
        static string mainThreadDataParent;
        static string listedRoot;
        static string runtimeConfigPath;
        static string manualDbBaseHex, manualDbKeyHex, manualGlobalDbKeyHex, manualAbKeyHex;
        static Dictionary<string, Model> choices;
        static Dictionary<string, MetaRow> cachedMeta;
        static Dictionary<string, ColorSet> cachedColorSets;
        static byte[] cachedAbKey;

        // Call once from Unity main thread (Start) so background Task.Run scans never touch Application.dataPath.
        public static void CaptureMainThreadPaths()
        {
            try
            {
                if (!string.IsNullOrEmpty(Application.dataPath))
                    mainThreadDataParent = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            }
            catch { }
        }

        public static void SetRuntimeHexKeys(string dbBaseHex, string dbKeyHex, string globalDbKeyHex, string abKeyHex)
        {
            lock (CatalogLock)
            {
                manualDbBaseHex = string.IsNullOrWhiteSpace(dbBaseHex) ? null : dbBaseHex.Trim();
                manualDbKeyHex = string.IsNullOrWhiteSpace(dbKeyHex) ? null : dbKeyHex.Trim();
                manualGlobalDbKeyHex = string.IsNullOrWhiteSpace(globalDbKeyHex) ? null : globalDbKeyHex.Trim();
                manualAbKeyHex = string.IsNullOrWhiteSpace(abKeyHex) ? null : abKeyHex.Trim();
                listedRoot = null;
            }
        }

        public static string DescribeKeySource()
        {
            if (!string.IsNullOrEmpty(manualDbBaseHex) || !string.IsNullOrEmpty(manualAbKeyHex))
                return "Memory hex keys active";
            var k = UmaKeys.Resolve(allowAutoDiscover: true);
            bool ok = k.DbBaseKey != null && k.AbKey != null && (k.DbKey != null || k.GlobalDbKey != null);
            if (!ok) return "No keys loaded (set Config.json, .env, or Hex keys)";
            string cfg = DetectDefaultConfigPath();
            return !string.IsNullOrEmpty(cfg) ? "Keys loaded from Config.json" : "Keys loaded from env / .env";
        }

        public static void SetRuntimeConfigPath(string path)
        {
            string normalized = string.IsNullOrWhiteSpace(path) ? null : path.Trim().Trim('"');
            lock (CatalogLock)
            {
                if (!string.Equals(runtimeConfigPath, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    runtimeConfigPath = normalized;
                    listedRoot = null;
                }
            }
        }

        public static string RuntimeConfigPath => runtimeConfigPath;

        public static string DetectDefaultConfigPath() => UmaKeys.ResolveConfigPath(runtimeConfigPath, allowAutoDiscover: true);

        public static string DetectUmaViewerDir()
        {
            string cfg = DetectDefaultConfigPath();
            return !string.IsNullOrEmpty(cfg) ? Path.GetDirectoryName(cfg) : null;
        }

        public static string DetectDefaultDataFolder()
        {
            string cfg = DetectDefaultConfigPath();
            if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg))
            {
                try
                {
                    string json = File.ReadAllText(cfg, Encoding.UTF8);
                    string main = UmaKeys.JsonString(json, "MainPath");
                    if (!string.IsNullOrEmpty(main))
                    {
                        main = UnescapeJsonPath(main);
                        if (IsUmaDataRoot(main)) return Path.GetFullPath(main);
                    }
                }
                catch { }
            }

            var candidates = new List<string>();
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string steamBase in new[] { pf86, pf })
            {
                if (string.IsNullOrWhiteSpace(steamBase)) continue;
                string common = Path.Combine(steamBase, "Steam", "steamapps", "common");
                candidates.Add(Path.Combine(common, "UmamusumePrettyDerby_Jpn", "UmamusumePrettyDerby_Jpn_Data", "Persistent"));
                candidates.Add(Path.Combine(common, "UmamusumePrettyDerby", "UmamusumePrettyDerby_Data", "Persistent"));
            }
            if (!string.IsNullOrWhiteSpace(localApp))
            {
                string localLow = Path.Combine(Path.GetDirectoryName(localApp) ?? localApp, "LocalLow", "Cygames");
                candidates.Add(Path.Combine(localLow, "umamusume"));
                candidates.Add(Path.Combine(localLow, "UmamusumePrettyDerby_Jpn"));
                candidates.Add(Path.Combine(localLow, "UmamusumePrettyDerby"));
            }
            foreach (string path in candidates)
                if (IsUmaDataRoot(path)) return Path.GetFullPath(path);
            return null;
        }

        static bool IsUmaDataRoot(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            Directory.Exists(Path.Combine(path, "dat")) &&
            File.Exists(Path.Combine(path, "meta"));

        internal static string UnescapeJsonPath(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Replace("\\\\", "\\").Replace("\\/", "/");
        }

        static string Root(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Choose the Uma data folder containing meta and dat.");
            root = Path.GetFullPath(root);
            if (!Directory.Exists(Path.Combine(root, "dat")) || !File.Exists(Path.Combine(root, "meta")))
                throw new DirectoryNotFoundException("Expected Uma data folder with meta and dat: " + root);
            return root;
        }

        static string FileName(string root, string hash)
        {
            if (hash.Length < 2 || hash.Length > 128 || hash.Any(c => !(c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '-')))
                throw new InvalidDataException("Invalid Uma bundle hash in meta.");
            return Path.Combine(root, "dat", hash.Substring(0, 2), hash);
        }

        static string[] Dependencies(string text) => text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

        static bool HasUnityFsHeader(string path)
        {
            if (!File.Exists(path)) return false;
            using var file = File.OpenRead(path);
            byte[] header = new byte[8];
            int read = file.Read(header, 0, 8);
            return read == 8 && Encoding.ASCII.GetString(header) == "UnityFS\0";
        }

        static Dictionary<string, MetaRow> LoadMeta(string metaPath, out UmaKeys keys, out bool encryptedMeta)
        {
            using var meta = Db.OpenMeta(metaPath, out keys, out encryptedMeta);
            bool hasE = meta.Rows("PRAGMA table_info(a)", 2).Any(r => r[1] == "e");
            // Use coalesce(d,'') so NULL-dependency rows are never skipped, while filtering
            // encrypted Steam DBs (~370k rows) to character/portrait/shader/resource prefixes (~5x faster).
            string filter = encryptedMeta
                ? "WHERE n LIKE '3d/%' OR n LIKE 'chara/chr%/chr_icon_%' OR n LIKE 'shader%' OR n LIKE 'sourceresources%' OR n LIKE 'mob/%'"
                : "";
            string sql = hasE
                ? "SELECT n,h,coalesce(d,''),coalesce(e,0) FROM a " + filter
                : "SELECT n,h,coalesce(d,''),'0' FROM a " + filter;
            var map = new Dictionary<string, MetaRow>(encryptedMeta ? 65536 : 256, StringComparer.Ordinal);
            foreach (var row in meta.Rows(sql, 4))
            {
                if (string.IsNullOrEmpty(row[0]) || string.IsNullOrEmpty(row[1])) continue;
                long.TryParse(row[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long key);
                if (!map.ContainsKey(row[0]))
                    map.Add(row[0], new MetaRow(row[1], row[2] ?? "", key));
            }
            return map;
        }

        static Color ParseColor(string hex, Color fallback) =>
            !string.IsNullOrWhiteSpace(hex) && ColorUtility.TryParseHtmlString(hex.Trim(), out var c) ? c : fallback;

        public static Entry[] Catalog(string root, bool refresh = false)
        {
            root = Root(root);
            lock (CatalogLock)
            {
                if (refresh || root != listedRoot || choices == null || cachedMeta == null) List(root);
                return choices.Values
                    .Select(m => m.Info)
                    .OrderBy(e => e.CharacterId, StringComparer.Ordinal)
                    .ThenBy(e => e.IsGeneric ? 1 : 0)
                    .ThenBy(e => e.CostumeId, StringComparer.Ordinal)
                    .ToArray();
            }
        }

        public static IEnumerable<string> List(string root)
        {
            root = Root(root);
            var metaMap = LoadMeta(Path.Combine(root, "meta"), out var keys, out bool encryptedMeta);
            byte[] abKey = keys?.AbKey;
            bool allowEncryptedBundles = abKey != null && abKey.Length > 0 && (encryptedMeta || keys.Explicit);

            var verified = new Dictionary<string, bool>(StringComparer.Ordinal);
            var existsByHash = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool verifyHeader = !encryptedMeta;
            bool HashPresent(string hash)
            {
                if (existsByHash.TryGetValue(hash, out bool ok)) return ok;
                string file = FileName(root, hash);
                return existsByHash[hash] = verifyHeader ? HasUnityFsHeader(file) : File.Exists(file);
            }
            bool Ready(string name, int depth = 0)
            {
                if (verified.TryGetValue(name, out bool ok)) return ok;
                if (depth > 128) return false;
                verified[name] = false;
                if (!metaMap.TryGetValue(name, out var entry)) return false;
                if (entry.Key != 0 && !allowEncryptedBundles) return false;
                return verified[name] = HashPresent(entry.Hash) &&
                    Dependencies(entry.Deps).All(dep => Ready(dep, depth + 1));
            }
            bool MapsReady(string[] maps)
            {
                if (maps == null) return true;
                for (int i = 0; i < maps.Length; i += 2)
                    if (!Ready(maps[i] + "_diff") || !Ready(maps[i] + "_shad_c") ||
                        !Ready(maps[i + 1] + "_base") || !Ready(maps[i + 1] + "_ctrl")) return false;
                return true;
            }
            var available = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in metaMap)
            {
                var name = kv.Key;
                var entry = kv.Value;
                if (entry.Key != 0 && !allowEncryptedBundles) continue;
                if (!(name.StartsWith(Body, StringComparison.Ordinal) ||
                      name.StartsWith(Head, StringComparison.Ordinal) ||
                      name.StartsWith(Tail, StringComparison.Ordinal))) continue;
                int slash = name.LastIndexOf('/');
                if (slash <= 0) continue;
                var folder = name.Substring(0, slash);
                if (name.StartsWith(Prefab(folder), StringComparison.Ordinal) && HashPresent(entry.Hash))
                    available.Add(name);
            }

            var result = new Dictionary<string, Model>();
            var masterPath = Path.Combine(root, "master", "master.mdb");
            var actors = new Dictionary<string, string[]>();
            var dresses = new List<string[]>();
            var dressNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var colorSets = new Dictionary<string, ColorSet>(StringComparer.Ordinal);
            var colorSetsByDress = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var allColorSetIds = new List<string>();
            var defaultColorByChara = new Dictionary<string, string>(StringComparer.Ordinal);

            if (File.Exists(masterPath))
            {
                using var master = Db.OpenPlain(masterPath);
                var tables = new HashSet<string>(
                    master.Rows("SELECT name FROM sqlite_master WHERE type='table'", 1).Select(r => r[0]),
                    StringComparer.OrdinalIgnoreCase);
                string category = master.Rows("PRAGMA table_info(text_data)", 2).Any(r => r[1] == "category") ? "category" : "id";
                foreach (var row in master.Rows("SELECT c.id,t.text,c.tail_model_id,c.height,c.shape,c.bust,c.skin,c.sex,c.socks " +
                    "FROM chara_data c LEFT JOIN text_data t ON t.[index]=c.id AND t." + category + "=6", 9))
                    actors[row[0]] = row;
                if (tables.Contains("text_data"))
                {
                    foreach (var row in master.Rows("SELECT [index],text FROM text_data WHERE " + category + "=14", 2))
                        if (!string.IsNullOrEmpty(row[0]) && !string.IsNullOrWhiteSpace(row[1]))
                            dressNames[row[0]] = row[1].Trim();
                }
                if (tables.Contains("dress_data"))
                {
                    dresses.AddRange(master.Rows("SELECT chara_id,body_type,body_type_sub,head_sub_id,tail_model_id,tail_model_sub_id," +
                        "body_setting,body_shape,use_gender,id FROM dress_data WHERE body_type>0 AND body_type_sub>=0 ORDER BY id", 10));
                }
                if (tables.Contains("chara_dress_color_set"))
                {
                    bool hasArea = master.Rows("PRAGMA table_info(chara_dress_color_set)", 2).Any(r => r[1] == "area_map_id");
                    string areaExpr = hasArea ? "coalesce(area_map_id,0)" : "'0'";
                    foreach (var row in master.Rows(
                        "SELECT id,dress_id," + areaExpr +
                        ",color_r1,color_r2,color_g1,color_g2,color_b1,color_b2," +
                        "toon_color_r1,toon_color_r2,toon_color_g1,toon_color_g2,toon_color_b1,toon_color_b2 " +
                        "FROM chara_dress_color_set ORDER BY id", 15))
                    {
                        if (string.IsNullOrEmpty(row[0])) continue;
                        int.TryParse(row[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int areaId);
                        var cs = new ColorSet
                        {
                            Id = row[0],
                            DressId = row[1] ?? "",
                            AreaMapId = areaId,
                            R1 = row[3],
                            R2 = row[4],
                            G1 = row[5],
                            G2 = row[6],
                            B1 = row[7],
                            B2 = row[8],
                            TR1 = row[9],
                            TR2 = row[10],
                            TG1 = row[11],
                            TG2 = row[12],
                            TB1 = row[13],
                            TB2 = row[14],
                        };
                        colorSets[cs.Id] = cs;
                        allColorSetIds.Add(cs.Id);
                        if (!colorSetsByDress.TryGetValue(cs.DressId, out var list))
                            colorSetsByDress[cs.DressId] = list = new List<string>();
                        list.Add(cs.Id);
                    }
                }
                if (tables.Contains("chara_dress_color_set_default"))
                {
                    foreach (var row in master.Rows("SELECT chara_id,color_set_id FROM chara_dress_color_set_default", 2))
                        if (!string.IsNullOrEmpty(row[0]) && !string.IsNullOrEmpty(row[1]) && row[1] != "0")
                            defaultColorByChara[row[0]] = row[1];
                }
            }

            static int ParseInt(string s, int fallback = 0) =>
                int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

            void Add(string actor, string costume, string body, string[] dress, string[] maps,
                string bodyFolder = null, string bodyStem = null, int variant = 0, string zekkenNum = null)
            {
                if (!available.Contains(body)) return;
                actors.TryGetValue(actor, out var c);
                var headId = dress == null ? costume : ParseInt(dress[3]).ToString("D2");
                var head = Prefab(Head + actor + "_" + headId);
                if (!available.Contains(head)) head = Prefab(Head + actor + "_00");
                if (!available.Contains(head)) return;
                int bType = dress == null ? 100 : ParseInt(dress[1], 100);
                int bSub = dress == null ? 0 : ParseInt(dress[2]);
                int bSetting = dress == null ? 0 : ParseInt(dress[6]);
                string dressId = dress != null && dress.Length > 9 ? dress[9] : "";

                var model = new Model
                {
                    Body = body,
                    Head = head,
                    BodyMaps = maps,
                    BodyFolder = bodyFolder,
                    BodyStem = bodyStem,
                    Variant = variant,
                    BodyType = bType,
                    BodyTypeSub = bSub,
                    BodySetting = bSetting,
                    ZekkenNum = zekkenNum,
                };
                var exclusive = Prefab(Tail + actor + "_" + costume);
                int sub = dress == null ? 0 : ParseInt(dress[5]);
                int tail = dress == null ? -1 : ParseInt(dress[4], -1);
                if (dress == null && available.Contains(exclusive)) model.Tail = exclusive;
                else if (sub >= 0 && (tail >= 0 || c != null))
                {
                    int number = tail < 0 ? ParseInt(c[2]) : tail;
                    if (number > 0)
                    {
                        string stem = $"tail{number:D4}_{sub:D2}";
                        string folder = "3d/chara/tail/" + stem;
                        model.Tail = Prefab(folder);
                        if (!available.Contains(model.Tail)) return;
                        if (tail < 0)
                        {
                            var prefix = folder + "/textures/tex_" + stem + "_";
                            model.TailMaps = new[] { prefix + actor, prefix + "0000" };
                        }
                    }
                }
                string charaName = string.IsNullOrWhiteSpace(c?[1]) ? "" : c[1].Trim();
                if (ModelVariant.IsChibi(charaName)) return;
                var label = actor + "_" + costume + (charaName.Length == 0 ? "" : "  " + charaName);
                if (Ready(body) && Ready(head) && (model.Tail == null || Ready(model.Tail)) && MapsReady(maps) && MapsReady(model.TailMaps))
                {
                    dressNames.TryGetValue(dressId, out string dName);
                    string portraitKey = $"chara/chr{actor}/chr_icon_{actor}";
                    var palettes = bType == 7 || bType == 8 ? allColorSetIds :
                        bSetting == 4 && colorSetsByDress.TryGetValue(dressId, out var sets) ? sets : null;
                    var csIds = palettes?.Where(id => Ready(AreaTexture(model, colorSets[id]))).ToArray() ?? Array.Empty<string>();
                    defaultColorByChara.TryGetValue(actor, out var preferred);
                    string defCs = csIds.Contains(preferred) ? preferred : csIds.FirstOrDefault();
                    model.Info = new Entry
                    {
                        Id = label,
                        CharacterId = actor,
                        CharacterName = charaName.Length > 0 ? charaName : "Chara " + actor,
                        CostumeId = costume,
                        DressId = dressId,
                        DressName = !string.IsNullOrWhiteSpace(dName) ? dName : (bType >= 100 ? "Costume " + costume : "Outfit " + costume),
                        IsGeneric = bType < 100,
                        BodyType = bType,
                        BodyTypeSub = bSub,
                        BodySetting = bSetting,
                        ColorSetIds = csIds,
                        DefaultColorSetId = defCs,
                        HasPortrait = Ready(portraitKey),
                    };
                    result[label] = model;
                }
            }

            var personal = dresses.Where(d => ParseInt(d[1]) >= 100)
                .ToLookup(d => (d[0], ParseInt(d[2])));
            foreach (var name in available.Where(n => n.StartsWith(Body, StringComparison.Ordinal)))
            {
                var parts = Path.GetFileName(name).Substring(7).Split('_');
                if (parts.Length == 2 && parts[0].Length == 4 && int.TryParse(parts[0], out _) && int.TryParse(parts[1], out int sub))
                    Add(parts[0], parts[1], name, personal[(parts[0], sub)].FirstOrDefault(), null);
            }
            foreach (var d in dresses.Where(row => ParseInt(row[1]) < 100))
            {
                int bType = ParseInt(d[1]);
                int bSub = ParseInt(d[2]);
                var stem = $"bdy{bType:D4}_{bSub:D2}";
                var folder = "3d/chara/body/" + stem;
                foreach (var c in actors.Values)
                {
                    if (d[0] != "0" && d[0] != c[0]) continue;
                    int gender = c[7] == "1" || c[7] == "2" ? ParseInt(c[7]) : 0;
                    int shape = d[7] == "1" ? 3 : 0;
                    int geometry = shape + (d[8] == "0" ? 0 : gender);
                    string body = Prefab(folder) + $"_{geometry:D2}_{c[3]}_{c[4]}_{c[5]}";
                    if (!available.Contains(body)) continue;
                    int variant = shape + (d[8] == "2" ? gender : 0);
                    string tex = folder + "/textures/tex_" + stem;
                    string[] maps;
                    string zekkenNum = null;
                    if (d[6] == "1")
                    {
                        string off = folder + "/textures/offline/tex_" + stem + "_00_";
                        string bib = folder + "/textures/zekken/tex_" + stem + "_zekken0_" + c[5];
                        maps = new[] { off + "waku0", off + "waku0", off + $"{c[6]}_{c[5]}_{ParseInt(c[8]):D2}", off + $"0_{c[5]}_00", bib, bib };
                        int charaNum = int.TryParse(c[0], out int cn) ? (Math.Abs(cn) % 17) + 1 : 1;
                        string numKey = folder + $"/textures/num/tex_{stem}_num{charaNum:D2}";
                        if (Ready(numKey)) zekkenNum = numKey;
                    }
                    else if (d[6] == "2") maps = new[] { tex + $"_00_{c[6]}_{c[5]}_00", tex + $"_00_0_{c[5]}_00" };
                    else maps = new[] { tex + $"_{variant:D2}_{c[6]}_{c[5]}", tex + $"_{variant:D2}_0_{c[5]}" };
                    Add(c[0], stem.Substring(3) + $"_{geometry:D2}", body, d, maps, folder, stem, variant, zekkenNum);
                }
            }
            if (result.Count == 0) throw new InvalidDataException("No complete local Uma prefab sets found. Verify dat/ bundles, master/master.mdb, and UmaViewer Config.json or UMA_* keys for encrypted data.");
            choices = result;
            cachedMeta = metaMap;
            cachedColorSets = colorSets;
            cachedAbKey = allowEncryptedBundles ? abKey : null;
            listedRoot = root;
            return result.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        static string AreaTexture(Model model, ColorSet palette)
        {
            // NPC bodies share a mask; formal outfits have a numbered mask per design.
            string suffix = model.BodyType == 7 || model.BodyType == 8 ? "" : $"_{palette.AreaMapId:D2}";
            return $"{model.BodyFolder}/textures/tex_{model.BodyStem}_{model.Variant:D2}_0_0{suffix}_area";
        }

        public static GameObject Load(string root, string id) => Load(root, id, null);

        public static GameObject Load(string root, string id, string colorSetId)
        {
            root = Root(root);
            Model model;
            Dictionary<string, MetaRow> metaMap;
            Dictionary<string, ColorSet> colorSetMap;
            byte[] abKey;
            lock (CatalogLock)
            {
                if (root != listedRoot || choices == null || cachedMeta == null) List(root);
                if (id == null || !choices.TryGetValue(id, out model))
                    throw new ArgumentException("Unknown Uma selection. Pass an exact label from UmaModels.List: " + id);
                metaMap = cachedMeta;
                colorSetMap = cachedColorSets;
                abKey = cachedAbKey;
            }
            var loaded = new Dictionary<string, AssetBundle>(StringComparer.Ordinal);
            var rootObject = new GameObject("Uma " + id);
            var owner = rootObject.AddComponent<UmaModelResources>();
            rootObject.SetActive(false);

            AssetBundle Bundle(string name, int depth = 0)
            {
                if (loaded.TryGetValue(name, out var found))
                    return found ? found : throw new InvalidDataException("Circular Uma dependency: " + name);
                if (depth > 128) throw new InvalidDataException("Too many nested Uma dependencies: " + name);
                loaded.Add(name, null);
                if (!metaMap.TryGetValue(name, out var row)) throw new InvalidDataException("Missing Uma bundle entry: " + name);
                if (row.Key != 0 && (abKey == null || abKey.Length == 0))
                    throw new InvalidDataException("Encrypted Uma bundle requires UMA_AB_KEY or UmaViewer Config.json: " + name);
                foreach (string dep in Dependencies(row.Deps)) Bundle(dep, depth + 1);
                string path = FileName(root, row.Hash);
                if (!HasUnityFsHeader(path)) throw new InvalidDataException("Missing or non-UnityFS Uma bundle: " + name);
                return loaded[name] = owner.Acquire(path, name, row.Key, abKey);
            }

            Texture2D Map(string name)
            {
                var bundle = Bundle(name);
                var tex = bundle.LoadAsset<Texture2D>(Path.GetFileName(name)) ?? bundle.LoadAllAssets<Texture2D>().FirstOrDefault();
                return tex ? tex : throw new InvalidDataException("Missing Uma texture: " + name);
            }

            ColorSet activeColorSet = null;
            Texture2D activeAreaTex = null, zekkenTex = null;

            GameObject Part(string name, string[] maps = null, bool isBody = false)
            {
                var bundle = Bundle(name);
                var prefab = bundle.LoadAsset<GameObject>(Path.GetFileName(name)) ?? bundle.LoadAllAssets<GameObject>().FirstOrDefault();
                if (!prefab) throw new InvalidDataException("Missing Uma prefab: " + name);
                var part = Object.Instantiate(prefab, rootObject.transform, false);
                foreach (var animator in part.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
                var renderers = part.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0) throw new InvalidDataException("Uma part has no renderers: " + name);
                foreach (var renderer in renderers)
                {
                    bool isCheekRenderer = renderer.name.IndexOf("Cheek", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isCheekRenderer) renderer.enabled = false;
                    var slots = renderer.sharedMaterials;
                    for (int i = 0; i < slots.Length; i++)
                    {
                        if (!slots[i]) continue;
                        var mat = slots[i] = new Material(slots[i]) { name = slots[i].name };
                        owner.Materials.Add(mat);
                        string origShaderLow = (mat.shader ? mat.shader.name : "").ToLowerInvariant();
                        var ov = new UmaMaterialOverride
                        {
                            MainTex = ReadTex(mat, "_MainTex"),
                            ToonMap = ReadTex(mat, "_ToonMap"),
                            TripleMaskMap = ReadTex(mat, "_TripleMaskMap"),
                            OptionMaskMap = ReadTex(mat, "_OptionMaskMap"),
                            EnvMap = ReadTex(mat, "_EnvMap"),
                            EmissiveTex = ReadTex(mat, "_EmissiveTex"),
                            High0Tex = ReadTex(mat, "_High0Tex"),
                            MaskColorTex = ReadTex(mat, "_MaskColorTex"),
                            UseOptionMaskMap = ReadFloat(mat, "_UseOptionMaskMap", -1f),
                            EnvRate = ReadFloat(mat, "_EnvRate", 0.5f),
                            EnvBias = ReadFloat(mat, "_EnvBias", 1.0f),
                            EmissiveIntensity = ReadFloat(mat, "_EmissiveIntensity", 1.0f),
                            SpecularPower = ReadFloat(mat, "_SpecularPower", 0.2f),
                            RimStep = ReadFloat(mat, "_RimStep", 0.5f),
                            RimFeather = ReadFloat(mat, "_RimFeather", 0.3f),
                            OutlineWidth = ReadFloat(mat, "_OutlineWidth", 1.0f),
                            Cutoff = ReadFloat(mat, "_Cutoff", 0.0f),
                            SpecularColor = ReadColor(mat, "_SpecularColor", Color.white),
                            RimColor = ReadColor(mat, "_RimColor", new Color(1f, 1f, 1f, 0.392f)),
                            EmissiveColor = ReadColor(mat, "_EmissiveColor", Color.white),
                            OutlineColor = ReadColor(mat, "_OutlineColor", new Color(0.125f, 0.047f, 0f, 0.196f)),
                            IsNoLine = origShaderLow.Contains("noline"),
                            IsCheek = isCheekRenderer || mat.name.IndexOf("cheek", StringComparison.OrdinalIgnoreCase) >= 0,
                            IsBodyPrimary = isBody && !mat.name.Contains("Alpha"),
                        };
                        if (ov.IsCheek && !ov.MainTex)
                        {
                            string cheekKey = $"3d/chara/head/chr{model.Info.CharacterId}_00/textures/tex_chr{model.Info.CharacterId}_00_0_cheek0";
                            if (metaMap.ContainsKey(cheekKey))
                            {
                                try { ov.MainTex = Map(cheekKey); } catch { }
                            }
                        }
                        if (maps != null)
                        {
                            int index = maps.Length == 2 ? 0 : 2 * i;
                            if (index < maps.Length)
                            {
                                ov.MainTex = Map(maps[index] + "_diff");
                                ov.ToonMap = Map(maps[index] + "_shad_c");
                                ov.TripleMaskMap = Map(maps[index + 1] + "_base");
                                ov.OptionMaskMap = Map(maps[index + 1] + "_ctrl");
                                mat.SetTexture("_MainTex", ov.MainTex);
                                mat.SetTexture("_ToonMap", ov.ToonMap);
                                mat.SetTexture("_TripleMaskMap", ov.TripleMaskMap);
                                mat.SetTexture("_OptionMaskMap", ov.OptionMaskMap);
                            }
                        }
                        if (isBody && zekkenTex && i == 2)
                        {
                            ov.ZekkenNumberTex = zekkenTex;
                        }
                        if (ov.IsBodyPrimary && activeColorSet != null && activeAreaTex)
                        {
                            ov.MaskColorTex = activeAreaTex;
                            ov.ColorSet = activeColorSet;
                        }
                        owner.Overrides[mat] = ov;
                    }
                    renderer.sharedMaterials = slots;
                }
                return part;
            }

            try
            {
                // Retain each distinct mask once per actor, not once per palette click.
                foreach (var group in model.Info.ColorSetIds.Select(key => colorSetMap[key]).GroupBy(cs => AreaTexture(model, cs)))
                {
                    var mask = Map(group.Key);
                    foreach (var cs in group) owner.Palettes.Add(cs.Id, (cs, mask));
                }
                string selected = colorSetId ?? model.Info.DefaultColorSetId;
                if (selected != null)
                {
                    if (!owner.Palettes.TryGetValue(selected, out var palette))
                        throw new InvalidDataException("Color set unavailable for this outfit: " + selected);
                    (activeColorSet, activeAreaTex) = palette;
                    owner.CurrentColorSetId = selected;
                }
                if (model.ZekkenNum != null) zekkenTex = Map(model.ZekkenNum);
                var body = Part(model.Body, model.BodyMaps, isBody: true);
                var head = Part(model.Head);
                var tail = model.Tail == null ? null : Part(model.Tail, model.TailMaps);
                Merge(rootObject.transform, body, head, tail);
                rootObject.SetActive(true);
                return rootObject;
            }
            catch
            {
                owner.Release();
                Object.Destroy(rootObject);
                throw;
            }
        }

        static Texture ReadTex(Material mat, string prop) =>
            mat && mat.HasProperty(prop) ? mat.GetTexture(prop) : null;

        static float ReadFloat(Material mat, string prop, float fallback) =>
            mat && mat.HasProperty(prop) ? mat.GetFloat(prop) : fallback;

        static Color ReadColor(Material mat, string prop, Color fallback) =>
            mat && mat.HasProperty(prop) ? mat.GetColor(prop) : fallback;

        public static bool ApplyColorSet(GameObject rootObject, string colorSetId)
        {
            if (!rootObject || string.IsNullOrEmpty(colorSetId)) return false;
            var owner = rootObject.GetComponent<UmaModelResources>();
            if (!owner || !owner.Palettes.TryGetValue(colorSetId, out var palette)) return false;
            var (cs, areaTex) = palette;

            bool updated = false;
            foreach (var kv in owner.Overrides)
            {
                var mat = kv.Key;
                var ov = kv.Value;
                if (!mat || !ov.IsBodyPrimary) continue;
                ov.MaskColorTex = areaTex;
                ov.ColorSet = cs;
                ApplyColorSetToMaterial(mat, areaTex, cs);
                updated = true;
            }
            if (updated) owner.CurrentColorSetId = cs.Id;
            return updated;
        }

        internal static void ApplyColorSetToMaterial(Material mat, Texture areaTex, ColorSet cs)
        {
            if (!mat || !areaTex || cs == null) return;
            mat.SetTexture("_MaskColorTex", areaTex);
            mat.SetFloat("_UseMaskColor", 1f);
            mat.SetColor("_MaskColorR1", ParseColor(cs.R1, Color.white));
            mat.SetColor("_MaskColorR2", ParseColor(cs.R2, Color.white));
            mat.SetColor("_MaskColorG1", ParseColor(cs.G1, Color.white));
            mat.SetColor("_MaskColorG2", ParseColor(cs.G2, Color.white));
            mat.SetColor("_MaskColorB1", ParseColor(cs.B1, Color.white));
            mat.SetColor("_MaskColorB2", ParseColor(cs.B2, Color.white));
            mat.SetColor("_MaskToonColorR1", ParseColor(cs.TR1, Color.white));
            mat.SetColor("_MaskToonColorR2", ParseColor(cs.TR2, Color.white));
            mat.SetColor("_MaskToonColorG1", ParseColor(cs.TG1, Color.white));
            mat.SetColor("_MaskToonColorG2", ParseColor(cs.TG2, Color.white));
            mat.SetColor("_MaskToonColorB1", ParseColor(cs.TB1, Color.white));
            mat.SetColor("_MaskToonColorB2", ParseColor(cs.TB2, Color.white));
        }

        public static Texture2D LoadPortrait(string root, string charaId)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(charaId)) return null;
            try
            {
                string cacheDir = ExternalModelCatalog.PortraitsCacheDir("uma");
                string cacheFile = !string.IsNullOrEmpty(cacheDir) ? Path.Combine(cacheDir, charaId + ".png") : null;
                if (!string.IsNullOrEmpty(cacheFile) && File.Exists(cacheFile))
                {
                    var cached = ExternalModelCatalog.LoadPortrait(cacheFile);
                    if (cached) return cached;
                }

                root = Root(root);
                if (root != listedRoot || cachedMeta == null) List(root);
                string key = $"chara/chr{charaId}/chr_icon_{charaId}";
                if (!cachedMeta.TryGetValue(key, out var row)) return null;
                if (row.Key != 0 && (cachedAbKey == null || cachedAbKey.Length == 0)) return null;
                string path = FileName(root, row.Hash);
                if (!HasUnityFsHeader(path)) return null;
                AssetBundle bundle = null;
                Stream stream = null;
                try
                {
                    if (row.Key == 0) bundle = AssetBundle.LoadFromFile(path);
                    else
                    {
                        stream = new UmaAssetBundleStream(path, UmaAssetBundleStream.DeriveFKey(cachedAbKey, row.Key));
                        bundle = AssetBundle.LoadFromStream(stream);
                    }
                    if (!bundle) return null;
                    var src = bundle.LoadAsset<Texture2D>($"chr_icon_{charaId}") ?? bundle.LoadAllAssets<Texture2D>().FirstOrDefault();
                    if (!src) return null;
                    return CopyPortraitTexture(src, cacheFile);
                }
                finally
                {
                    if (bundle) bundle.Unload(true);
                    stream?.Dispose();
                }
            }
            catch { return null; }
        }

        static Texture2D CopyPortraitTexture(Texture2D src, string cacheFile)
        {
            int w = Mathf.Clamp(src.width, 16, 128);
            int h = Mathf.Clamp(src.height, 16, 128);
            var prev = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                if (!string.IsNullOrEmpty(cacheFile))
                {
                    try
                    {
                        string dir = Path.GetDirectoryName(cacheFile);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        byte[] png = ImageConversion.EncodeToPNG(copy);
                        if (png != null && png.Length > 32)
                        {
                            string tmp = cacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
                            File.WriteAllBytes(tmp, png);
                            if (File.Exists(cacheFile)) File.Delete(cacheFile);
                            File.Move(tmp, cacheFile);
                        }
                    }
                    catch { }
                }
                copy.Apply(false, true);
                return copy;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        static void Merge(Transform root, GameObject body, GameObject head, GameObject tail)
        {
            var position = body.transform.Find("Position");
            if (!position || !position.Find("Hip")) throw new InvalidDataException("Missing Uma body skeleton Position/Hip.");
            var bones = new Dictionary<string, Transform>();
            foreach (var t in position.GetComponentsInChildren<Transform>(true)) bones[t.name] = t;
            var replacements = new Dictionary<Transform, Transform>();
            Transform Keep(Transform t) => t && replacements.TryGetValue(t, out var kept) ? kept : t;
            void Join(Transform node, Transform parent)
            {
                if (bones.TryGetValue(node.name, out var target))
                {
                    replacements.Add(node, target);
                    node.position = target.position;
                    foreach (var child in node.Cast<Transform>().ToArray()) Join(child, target);
                }
                else
                {
                    if (node.parent != parent) node.SetParent(parent, true);
                    bones.Add(node.name, node);
                    foreach (var child in node.Cast<Transform>().ToArray()) Join(child, node);
                }
            }
            foreach (var part in new[] { head, tail })
            {
                if (!part) continue;
                var skins = part.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                var branches = new HashSet<Transform>();
                var branch = part.transform.Find("Position");
                if (branch) branches.Add(branch);
                foreach (var skin in skins)
                {
                    branch = skin.rootBone;
                    if (!branch || branch == part.transform || !branch.IsChildOf(part.transform)) continue;
                    while (branch.parent != part.transform) branch = branch.parent;
                    branches.Add(branch);
                }
                foreach (var b in branches) Join(b, root);
                foreach (var skin in skins)
                {
                    skin.rootBone = Keep(skin.rootBone);
                    skin.bones = skin.bones.Select(Keep).ToArray();
                }
            }
            foreach (var part in new[] { body, head, tail })
            {
                if (!part) continue;
                foreach (var child in part.transform.Cast<Transform>().ToArray())
                    if (!replacements.ContainsKey(child)) child.SetParent(root, true);
                part.SetActive(false);
                part.transform.SetParent(null, false);
                Object.Destroy(part);
            }
        }

        // Runtime-only key resolution from env, local .env, or an existing UmaViewer Config.json.
        // Keys are never hardcoded or persisted by Aidoru.
        sealed class UmaKeys
        {
            public byte[] DbBaseKey, DbKey, GlobalDbKey, AbKey;
            public int Region = 1; // 1 = JP, 0 = Global
            public bool Explicit;

            public static string ResolveConfigPath(string overridePath, bool allowAutoDiscover)
            {
                string dbBase = null, dbKey = null, globalDbKey = null, abKey = null;
                string cfgPath = !string.IsNullOrWhiteSpace(overridePath) ? overridePath : (Arg("--uma-config") ?? Env("UMA_CONFIG_PATH"));
                foreach (string dotEnv in CandidateDotEnvs())
                    ReadDotEnv(dotEnv, ref dbBase, ref dbKey, ref globalDbKey, ref abKey, ref cfgPath);
                if (string.IsNullOrEmpty(cfgPath) && allowAutoDiscover)
                    cfgPath = FindUmaViewerConfig();
                return !string.IsNullOrEmpty(cfgPath) && File.Exists(cfgPath) ? Path.GetFullPath(cfgPath) : null;
            }

            public static UmaKeys Resolve(bool allowAutoDiscover)
            {
                var keys = new UmaKeys();
                string dbBase = manualDbBaseHex ?? Env("UMA_DB_BASE_KEY");
                string dbKey = manualDbKeyHex ?? Env("UMA_DB_KEY");
                string globalDbKey = manualGlobalDbKeyHex ?? Env("UMA_GLOBAL_DB_KEY");
                string abKey = manualAbKeyHex ?? Env("UMA_AB_KEY");
                string cfgPath = !string.IsNullOrWhiteSpace(runtimeConfigPath)
                    ? runtimeConfigPath
                    : (Arg("--uma-config") ?? Env("UMA_CONFIG_PATH"));

                foreach (string dotEnv in CandidateDotEnvs())
                {
                    ReadDotEnv(dotEnv, ref dbBase, ref dbKey, ref globalDbKey, ref abKey, ref cfgPath);
                }

                keys.Explicit = !string.IsNullOrEmpty(dbBase) || !string.IsNullOrEmpty(dbKey) ||
                                !string.IsNullOrEmpty(globalDbKey) || !string.IsNullOrEmpty(abKey) ||
                                !string.IsNullOrEmpty(cfgPath);

                if (string.IsNullOrEmpty(cfgPath) && allowAutoDiscover &&
                    (string.IsNullOrEmpty(dbBase) || (string.IsNullOrEmpty(dbKey) && string.IsNullOrEmpty(globalDbKey)) || string.IsNullOrEmpty(abKey)))
                {
                    cfgPath = FindUmaViewerConfig();
                }

                if (!string.IsNullOrEmpty(cfgPath) && File.Exists(cfgPath))
                {
                    try
                    {
                        string json = File.ReadAllText(cfgPath, Encoding.UTF8);
                        if (string.IsNullOrEmpty(dbBase)) dbBase = JsonString(json, "DBBaseKeyText");
                        if (string.IsNullOrEmpty(dbKey)) dbKey = JsonString(json, "DBKeyText");
                        if (string.IsNullOrEmpty(globalDbKey)) globalDbKey = JsonString(json, "GlobalDBKeyText");
                        if (string.IsNullOrEmpty(abKey)) abKey = JsonString(json, "ABKeyText");
                        if (JsonInt(json, "Region", out int reg)) keys.Region = reg;
                    }
                    catch { }
                }

                keys.DbBaseKey = HexToBytes(dbBase);
                keys.DbKey = HexToBytes(dbKey);
                keys.GlobalDbKey = HexToBytes(globalDbKey);
                keys.AbKey = HexToBytes(abKey);
                return keys;
            }

            public IEnumerable<byte[]> CandidateFinalDbKeys()
            {
                if (DbBaseKey == null || DbBaseKey.Length < 13) yield break;
                var ordered = Region == 0 ? new[] { GlobalDbKey, DbKey } : new[] { DbKey, GlobalDbKey };
                foreach (var raw in ordered)
                {
                    if (raw == null || raw.Length == 0) continue;
                    var finalKey = new byte[raw.Length];
                    for (int i = 0; i < raw.Length; i++)
                        finalKey[i] = (byte)(raw[i] ^ DbBaseKey[i % 13]);
                    yield return finalKey;
                }
            }

            static string Env(string name)
            {
                string val = Environment.GetEnvironmentVariable(name);
                return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
            }

            static string Arg(string flag)
            {
                try
                {
                    var args = Environment.GetCommandLineArgs();
                    for (int i = 0; i + 1 < args.Length; i++)
                        if (args[i] == flag && !string.IsNullOrWhiteSpace(args[i + 1]))
                            return args[i + 1].Trim().Trim('"');
                }
                catch { }
                return null;
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            static string UnityDataParent() => mainThreadDataParent ?? Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

            static IEnumerable<string> SearchAnchors()
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string dataParent = null;
                try { dataParent = UnityDataParent(); } catch { }
                foreach (string start in new[] { dataParent, AppDomain.CurrentDomain.BaseDirectory, Environment.CurrentDirectory })
                {
                    if (string.IsNullOrWhiteSpace(start)) continue;
                    string cursor = null;
                    try { cursor = Path.GetFullPath(start); } catch { continue; }
                    for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(cursor); depth++)
                    {
                        if (seen.Add(cursor)) yield return cursor;
                        cursor = Directory.GetParent(cursor)?.FullName;
                    }
                }
            }

            static IEnumerable<string> CandidateDotEnvs()
            {
                foreach (string dir in SearchAnchors())
                {
                    string p = Path.Combine(dir, ".env");
                    if (File.Exists(p)) yield return p;
                }
            }

            static string FindUmaViewerConfig()
            {
                foreach (string dir in SearchAnchors())
                {
                    foreach (string rel in new[] { "Config.json", Path.Combine("UmaViewer", "Config.json"), Path.Combine("_work", "phase1", "UmaViewer", "Config.json") })
                    {
                        string p = Path.Combine(dir, rel);
                        if (File.Exists(p)) return p;
                    }
                }
                return null;
            }

            static void ReadDotEnv(string path, ref string dbBase, ref string dbKey, ref string globalDbKey, ref string abKey, ref string cfgPath)
            {
                try
                {
                    foreach (string raw in File.ReadAllLines(path))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#') continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim().Trim('"', '\'');
                        if (v.Length == 0) continue;
                        if (k == "UMA_DB_BASE_KEY" && string.IsNullOrEmpty(dbBase)) dbBase = v;
                        else if (k == "UMA_DB_KEY" && string.IsNullOrEmpty(dbKey)) dbKey = v;
                        else if (k == "UMA_GLOBAL_DB_KEY" && string.IsNullOrEmpty(globalDbKey)) globalDbKey = v;
                        else if (k == "UMA_AB_KEY" && string.IsNullOrEmpty(abKey)) abKey = v;
                        else if (k == "UMA_CONFIG_PATH" && string.IsNullOrEmpty(cfgPath)) cfgPath = v;
                    }
                }
                catch { }
            }

            internal static string JsonString(string json, string prop)
            {
                var m = Regex.Match(json, "\"" + Regex.Escape(prop) + "\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"");
                return m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null;
            }

            static bool JsonInt(string json, string prop, out int value)
            {
                var m = Regex.Match(json, "\"" + Regex.Escape(prop) + "\"\\s*:\\s*(-?\\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                    return true;
                value = 0;
                return false;
            }

            static byte[] HexToBytes(string hex)
            {
                if (string.IsNullOrWhiteSpace(hex)) return null;
                hex = hex.Trim();
                if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex.Substring(2);
                if (hex.Length == 0 || (hex.Length & 1) != 0) return null;
                var bytes = new byte[hex.Length / 2];
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                        return null;
                }
                return bytes;
            }
        }

        sealed class Db : IDisposable
        {
            const string PlainLib = "winsqlite3.dll";
            const string McLib = "sqlite3mc_x64";

            [DllImport(PlainLib, EntryPoint = "sqlite3_open_v2")] static extern int plain_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
            [DllImport(PlainLib, EntryPoint = "sqlite3_close")] static extern int plain_close(IntPtr db);
            [DllImport(PlainLib, EntryPoint = "sqlite3_prepare16_v2", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int plain_prepare16_v2(IntPtr db, string sql, int size, out IntPtr stmt, IntPtr tail);
            [DllImport(PlainLib, EntryPoint = "sqlite3_step")] static extern int plain_step(IntPtr stmt);
            [DllImport(PlainLib, EntryPoint = "sqlite3_column_text16")] static extern IntPtr plain_column_text16(IntPtr stmt, int col);
            [DllImport(PlainLib, EntryPoint = "sqlite3_finalize")] static extern int plain_finalize(IntPtr stmt);
            [DllImport(PlainLib, EntryPoint = "sqlite3_errmsg16")] static extern IntPtr plain_errmsg16(IntPtr db);

            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_open_v2")] static extern int mc_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_close")] static extern int mc_close(IntPtr db);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3mc_config")] static extern int mc_config(IntPtr db, [MarshalAs(UnmanagedType.LPStr)] string paramName, int newValue);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_key")] static extern int mc_key(IntPtr db, byte[] pKey, int nKey);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_prepare_v2")] static extern int mc_prepare_v2(IntPtr db, byte[] sql, int size, out IntPtr stmt, IntPtr tail);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_step")] static extern int mc_step(IntPtr stmt);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_text")] static extern IntPtr mc_column_text(IntPtr stmt, int col);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_bytes")] static extern int mc_column_bytes(IntPtr stmt, int col);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_finalize")] static extern int mc_finalize(IntPtr stmt);
            [DllImport(McLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_errmsg")] static extern IntPtr mc_errmsg(IntPtr db);

            readonly IntPtr db;
            readonly string path;
            readonly bool useMc;

            Db(IntPtr handle, string file, bool mc) { db = handle; path = file; useMc = mc; }

            public static Db OpenPlain(string file)
            {
                var uri = Encoding.UTF8.GetBytes(new Uri(file).AbsoluteUri + "?immutable=1\0");
                if (plain_open_v2(uri, out IntPtr handle, 0x41, IntPtr.Zero) == 0)
                    return new Db(handle, file, false);
                string msg = handle != IntPtr.Zero ? Marshal.PtrToStringUni(plain_errmsg16(handle)) : "open failed";
                if (handle != IntPtr.Zero) plain_close(handle);
                throw new InvalidDataException("Expected plain Uma SQLite database " + file + ": " + msg);
            }

            public static Db OpenMeta(string file, out UmaKeys keys, out bool encryptedMeta)
            {
                encryptedMeta = false;
                var plain = OpenPlain(file);
                try
                {
                    foreach (var _ in plain.Rows("SELECT name FROM sqlite_master LIMIT 1", 1)) { }
                    keys = UmaKeys.Resolve(allowAutoDiscover: false);
                    return plain;
                }
                catch
                {
                    plain.Dispose();
                }

                keys = UmaKeys.Resolve(allowAutoDiscover: true);
                var candidates = keys.CandidateFinalDbKeys().ToArray();
                if (candidates.Length == 0)
                    throw new InvalidDataException("Encrypted Uma meta detected. Browse to UmaViewer Config.json (or set UMA_DB_BASE_KEY, UMA_DB_KEY, UMA_AB_KEY in .env).");

                string lastErr = "unable to decrypt meta";
                var uri = Encoding.UTF8.GetBytes(new Uri(file).AbsoluteUri + "?immutable=1\0");
                var rawPath = Encoding.UTF8.GetBytes(file + "\0");
                foreach (var finalKey in candidates)
                {
                    IntPtr handle = IntPtr.Zero;
                    try
                    {
                        int rc = mc_open_v2(uri, out handle, 0x41, IntPtr.Zero);
                        if (rc != 0 || handle == IntPtr.Zero)
                        {
                            if (handle != IntPtr.Zero) mc_close(handle);
                            rc = mc_open_v2(rawPath, out handle, 0x01, IntPtr.Zero);
                        }
                        if (rc != 0 || handle == IntPtr.Zero)
                        {
                            lastErr = handle != IntPtr.Zero ? PtrToStringUtf8(mc_errmsg(handle)) : $"sqlite3mc open rc={rc}";
                            if (handle != IntPtr.Zero) mc_close(handle);
                            continue;
                        }
                        mc_config(handle, "cipher", 3);
                        int krc = mc_key(handle, finalKey, finalKey.Length);
                        if (krc != 0)
                        {
                            lastErr = PtrToStringUtf8(mc_errmsg(handle));
                            mc_close(handle);
                            continue;
                        }
                        var mcDb = new Db(handle, file, true);
                        try
                        {
                            foreach (var _ in mcDb.Rows("SELECT name FROM sqlite_master LIMIT 1", 1)) { }
                            encryptedMeta = true;
                            return mcDb;
                        }
                        catch (Exception ex)
                        {
                            lastErr = ex.Message;
                            mcDb.Dispose();
                        }
                    }
                    catch (DllNotFoundException e)
                    {
                        throw new InvalidDataException("Encrypted Uma meta requires sqlite3mc_x64.dll in Assets/Plugins: " + e.Message);
                    }
                }
                throw new InvalidDataException("Failed to decrypt Uma meta " + file + ": " + lastErr);
            }

            static string PtrToStringUtf8(IntPtr ptr, int len = -1)
            {
                if (ptr == IntPtr.Zero) return null;
                if (len < 0)
                {
                    len = 0;
                    while (Marshal.ReadByte(ptr, len) != 0) len++;
                }
                if (len == 0) return string.Empty;
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return Encoding.UTF8.GetString(buf);
            }

            InvalidDataException Error()
            {
                string msg = useMc ? PtrToStringUtf8(mc_errmsg(db)) : Marshal.PtrToStringUni(plain_errmsg16(db));
                return new InvalidDataException("Uma SQLite error on " + path + ": " + msg);
            }

            public void Dispose()
            {
                if (db == IntPtr.Zero) return;
                if (useMc) mc_close(db);
                else plain_close(db);
            }

            public IEnumerable<string[]> Rows(string sql, int count)
            {
                if (useMc)
                {
                    byte[] sqlBytes = Encoding.UTF8.GetBytes(sql + "\0");
                    if (mc_prepare_v2(db, sqlBytes, -1, out var stmt, IntPtr.Zero) != 0) throw Error();
                    try
                    {
                        int code;
                        while ((code = mc_step(stmt)) == 100)
                        {
                            var row = new string[count];
                            for (int i = 0; i < count; i++)
                            {
                                IntPtr p = mc_column_text(stmt, i);
                                row[i] = p == IntPtr.Zero ? "" : PtrToStringUtf8(p, mc_column_bytes(stmt, i));
                            }
                            yield return row;
                        }
                        if (code != 101) throw Error();
                    }
                    finally { mc_finalize(stmt); }
                }
                else
                {
                    if (plain_prepare16_v2(db, sql, -1, out var stmt, IntPtr.Zero) != 0) throw Error();
                    try
                    {
                        int code;
                        while ((code = plain_step(stmt)) == 100)
                        {
                            var row = new string[count];
                            for (int i = 0; i < count; i++) row[i] = Marshal.PtrToStringUni(plain_column_text16(stmt, i)) ?? "";
                            yield return row;
                        }
                        if (code != 101) throw Error();
                    }
                    finally { plain_finalize(stmt); }
                }
            }
        }
    }

    internal sealed class UmaMaterialOverride
    {
        public Texture MainTex, ToonMap, TripleMaskMap, OptionMaskMap, EnvMap, EmissiveTex, High0Tex, MaskColorTex, ZekkenNumberTex;
        public float UseOptionMaskMap = -1f, EnvRate = 0.5f, EnvBias = 1.0f, EmissiveIntensity = 1.0f;
        public float SpecularPower = 0.2f, RimStep = 0.5f, RimFeather = 0.3f, OutlineWidth = 1.0f, Cutoff = 0.0f;
        public Color SpecularColor = Color.white, RimColor = new Color(1f, 1f, 1f, 0.392f), EmissiveColor = Color.white;
        public Color OutlineColor = new Color(0.125f, 0.047f, 0f, 0.196f);
        public UmaModels.ColorSet ColorSet;
        public bool IsBodyPrimary, IsNoLine, IsCheek;
    }

    internal sealed class UmaAssetBundleStream : FileStream
    {
        const int HeaderSize = 256;
        readonly byte[] keys;

        public UmaAssetBundleStream(string filename, byte[] keys) : base(filename, FileMode.Open, FileAccess.Read, FileShare.Read)
        {
            this.keys = keys;
        }

        public static byte[] DeriveFKey(byte[] baseKeys, long entryKey)
        {
            int baseLen = baseKeys.Length;
            var fKey = new byte[baseLen * 8];
            byte[] keyBytes = BitConverter.GetBytes(entryKey);
            if (!BitConverter.IsLittleEndian) Array.Reverse(keyBytes);
            for (int i = 0; i < baseLen; ++i)
            {
                byte b = baseKeys[i];
                int baseOffset = i << 3;
                for (int j = 0; j < 8; ++j)
                    fKey[baseOffset + j] = (byte)(b ^ keyBytes[j]);
            }
            return fKey;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long start = Position;
            int res = base.Read(buffer, offset, count);
            for (long i = (start < HeaderSize ? HeaderSize - start : 0); i < res; i++)
                buffer[offset + i] ^= keys[(int)((start + i) % keys.Length)];
            return res;
        }
    }

    // Unity cannot open the same bundle twice. Keep it until the last live model releases it.
    internal sealed class UmaModelResources : MonoBehaviour
    {
        static readonly Dictionary<string, (AssetBundle bundle, Stream stream, int count)> Bundles =
            new Dictionary<string, (AssetBundle, Stream, int)>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> paths = new List<string>();
        internal readonly List<Material> Materials = new List<Material>();
        internal readonly Dictionary<Material, UmaMaterialOverride> Overrides = new Dictionary<Material, UmaMaterialOverride>();
        internal readonly Dictionary<string, (UmaModels.ColorSet, Texture2D)> Palettes = new();
        internal string CurrentColorSetId;

        internal AssetBundle Acquire(string path, string name, long key, byte[] abKey)
        {
            if (!Bundles.TryGetValue(path, out var item))
            {
                if (key == 0)
                {
                    item.bundle = AssetBundle.LoadFromFile(path);
                }
                else
                {
                    var stream = new UmaAssetBundleStream(path, UmaAssetBundleStream.DeriveFKey(abKey, key));
                    item.stream = stream;
                    item.bundle = AssetBundle.LoadFromStream(stream);
                    if (!item.bundle) { stream.Dispose(); item.stream = null; }
                }
                if (!item.bundle) throw new InvalidDataException("Unity could not load Uma bundle (check Windows platform/version or ABKey): " + name);
            }
            Bundles[path] = (item.bundle, item.stream, item.count + 1);
            paths.Add(path);
            return item.bundle;
        }

        void OnDestroy() => Release();
        internal void Release()
        {
            foreach (var material in Materials) if (material) Destroy(material);
            Materials.Clear();
            Overrides.Clear();
            Palettes.Clear();
            for (int i = paths.Count - 1; i >= 0; i--)
            {
                var path = paths[i];
                if (!Bundles.TryGetValue(path, out var item)) continue;
                if (item.count > 1) Bundles[path] = (item.bundle, item.stream, item.count - 1);
                else
                {
                    Bundles.Remove(path);
                    if (item.bundle) item.bundle.Unload(true);
                    item.stream?.Dispose();
                }
            }
            paths.Clear();
        }
    }
}
