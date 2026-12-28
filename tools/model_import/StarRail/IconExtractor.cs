// Native character icon extraction for Honkai: Star Rail (AsbV avatarroundicon/avatar)
// and Genshin Impact (Blb3 UI_AvatarIcon_*).
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AnimeStudio;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aidoru.Import.StarRail;

internal static class IconExtractor
{
    internal static string HashCatalogId(string id)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id));
        return Convert.ToHexString(hash.AsSpan(0, 12));
    }

    // Standard HSR playable AvatarId -> catalog character folder/stem aliases.
    private static readonly Dictionary<string, string[]> HsrIdToNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1001"] = new[] { "mar_7th", "march7th" },
        ["1002"] = new[] { "danheng" },
        ["1003"] = new[] { "himeko" },
        ["1004"] = new[] { "welt" },
        ["1005"] = new[] { "kafka" },
        ["1006"] = new[] { "silwolf", "silverwolf" },
        ["1008"] = new[] { "arlan" },
        ["1009"] = new[] { "asta" },
        ["1013"] = new[] { "herta" },
        ["1014"] = new[] { "saber" },
        ["1015"] = new[] { "archer" },
        ["1101"] = new[] { "bronya" },
        ["1102"] = new[] { "seele" },
        ["1103"] = new[] { "serval" },
        ["1104"] = new[] { "gepard" },
        ["1105"] = new[] { "natasha" },
        ["1106"] = new[] { "pela" },
        ["1107"] = new[] { "klara", "clara" },
        ["1108"] = new[] { "sampo" },
        ["1109"] = new[] { "hook" },
        ["1110"] = new[] { "lynx" },
        ["1111"] = new[] { "luka" },
        ["1112"] = new[] { "topaz" },
        ["1201"] = new[] { "qingque" },
        ["1202"] = new[] { "tingyun" },
        ["1203"] = new[] { "luocha" },
        ["1204"] = new[] { "jingyuan" },
        ["1205"] = new[] { "ren", "blade" },
        ["1206"] = new[] { "sushang" },
        ["1207"] = new[] { "yukong" },
        ["1208"] = new[] { "fuxuan" },
        ["1209"] = new[] { "yanqing" },
        ["1210"] = new[] { "guinaifen" },
        ["1211"] = new[] { "bailu" },
        ["1212"] = new[] { "jingliu" },
        ["1213"] = new[] { "danhengil" },
        ["1214"] = new[] { "xueyi" },
        ["1215"] = new[] { "hanya" },
        ["1217"] = new[] { "huohuo" },
        ["1218"] = new[] { "jiaoqiu" },
        ["1220"] = new[] { "feixiao" },
        ["1221"] = new[] { "yunli" },
        ["1222"] = new[] { "lingsha" },
        ["1223"] = new[] { "moze" },
        ["1224"] = new[] { "mar_7th_01", "mar_7th" },
        ["1225"] = new[] { "fugue" },
        ["1301"] = new[] { "gallagher" },
        ["1302"] = new[] { "argenti" },
        ["1303"] = new[] { "ruanmei" },
        ["1304"] = new[] { "aventurine", "aventurinew" },
        ["1305"] = new[] { "dr_ratio" },
        ["1306"] = new[] { "sparkle" },
        ["1307"] = new[] { "blackswan" },
        ["1308"] = new[] { "acheron" },
        ["1309"] = new[] { "robin", "robins" },
        ["1310"] = new[] { "firefly", "sam" },
        ["1312"] = new[] { "misha" },
        ["1313"] = new[] { "sunday" },
        ["1314"] = new[] { "jade" },
        ["1315"] = new[] { "boothill" },
        ["1317"] = new[] { "rappa" },
        ["1321"] = new[] { "constance" },
        ["1401"] = new[] { "theherta" },
        ["1402"] = new[] { "aglaea" },
        ["1403"] = new[] { "tribbie" },
        ["1404"] = new[] { "mydeimos" },
        ["1405"] = new[] { "anaxa" },
        ["1406"] = new[] { "cipher" },
        ["1407"] = new[] { "castorice" },
        ["1408"] = new[] { "phainon" },
        ["1409"] = new[] { "hyacine" },
        ["1410"] = new[] { "harscyline", "hysilens" },
        ["1412"] = new[] { "cerydra" },
        ["1413"] = new[] { "evernight" },
        ["1414"] = new[] { "danhengpt" },
        ["1415"] = new[] { "cyrene" },
        ["1501"] = new[] { "sparxie" },
        ["1502"] = new[] { "yaoguang" },
        ["1504"] = new[] { "ashveil" },
        ["1505"] = new[] { "evanescia" },
        ["1506"] = new[] { "silverwolf999" },
        ["1508"] = new[] { "pearl" },
        ["1511"] = new[] { "himekonova" },
        ["8001"] = new[] { "playerboy" },
        ["8002"] = new[] { "playergirl" },
        ["8003"] = new[] { "playerboy" },
        ["8004"] = new[] { "playergirl" },
        ["8005"] = new[] { "playerboy" },
        ["8006"] = new[] { "playergirl" },
        ["8007"] = new[] { "playerboy" },
        ["8008"] = new[] { "playergirl" },
    };

    internal static void ExtractHsrIcons(string gameDir, string catalogPath, string outDir)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outDir);
        var catalog = JsonConvert.DeserializeObject<CatalogDocument>(File.ReadAllText(catalogPath))
            ?? throw new InvalidDataException("Invalid Star Rail catalog.");
        var chars = catalog.Models?.Where(m => m?.Category == "character").ToList() ?? new List<CatalogEntry>();
        if (chars.Count == 0) return;

        // Build alias -> list of catalog IDs
        var aliasToIds = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void MapAlias(string alias, string id)
        {
            if (string.IsNullOrEmpty(alias)) return;
            if (!aliasToIds.TryGetValue(alias, out var list)) aliasToIds[alias] = list = new List<string>();
            if (!list.Contains(id)) list.Add(id);
        }
        foreach (var c in chars)
        {
            var parts = (c.Container ?? "").Split('/');
            int avIdx = Array.FindIndex(parts, p => p.Equals("avatar", StringComparison.OrdinalIgnoreCase));
            if (avIdx >= 0 && avIdx + 1 < parts.Length)
                MapAlias(parts[avIdx + 1], c.Id);
            string stem = Regex.Replace(c.Name ?? "", @"^(art_|avatar_|player_[^_]+_)", "", RegexOptions.IgnoreCase);
            stem = Regex.Replace(stem, @"_\d{2}(?:_.*)?$", "");
            MapAlias(stem, c.Id);
        }

        // Load SRAM index without verifying a specific entry
        var index = SramIndex.LoadRaw(gameDir);
        var srGame = GameManager.GetGame("SR") ?? throw new InvalidDataException("Missing SR profile.");
        Logger.Flags = LoggerEvent.None;
        TypeFlags.SetTypes(new Dictionary<ClassIDType, (bool, bool)>
        {
            { ClassIDType.AssetBundle, (true, false) },
            { ClassIDType.Texture2D, (true, false) },
        });

        string tmpDir = Path.Combine(outDir, ".hsr-icons-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            // Binary search Range 1 [0 .. min(40000, Bundles.Length)) for "assets/asbres/spriteoutput/avatarroundicon/avatar/"
            uint upper = (uint)Math.Min(40000, index.Bundles.Length);
            string targetPrefix = "assets/asbres/spriteoutput/avatarroundicon/avatar/";

            string PeekKey(uint bid)
            {
                var b = index.Bundles[bid];
                if (b.Size == 0 || b.Size > (16 << 20)) return "";
                string bp;
                try { bp = index.GetBlockPath(b.BlockIndex); } catch { return ""; }
                if (!File.Exists(bp)) return "";
                string tf = Path.Combine(tmpDir, $"p_{bid}.block");
                using (var fs = File.OpenRead(bp))
                {
                    fs.Seek(b.Offset, SeekOrigin.Begin);
                    var buf = new byte[b.Size];
                    fs.ReadExactly(buf);
                    File.WriteAllBytes(tf, buf);
                }
                var am = new AssetsManager { Game = srGame, Silent = true, ResolveDependencies = false };
                try
                {
                    am.LoadFiles(new[] { tf }, mergeSplitAssets: false);
                    var ab = am.assetsFileList.SelectMany(af => af.Objects.OfType<AssetBundle>()).FirstOrDefault();
                    return ab?.m_Container?.FirstOrDefault().Key ?? "";
                }
                catch { return ""; }
                finally { am.Clear(); try { File.Delete(tf); } catch { } }
            }

            // Find lower bound in Range 1 (bundles in [5000..upper) are sorted lexicographically by container path)
            uint lo = 5000, hi = upper;
            while (lo < hi)
            {
                uint mid = lo + (hi - lo) / 2;
                string k = PeekKey(mid);
                if (string.IsNullOrEmpty(k) || string.CompareOrdinal(k, targetPrefix) < 0) lo = mid + 1;
                else hi = mid;
            }

            // Scan forward from lo (with a small backstep of 16) until we leave avatarroundicon/avatar/
            uint start = lo > 16 ? lo - 16 : 0;
            uint end = Math.Min(upper, lo + 320);
            var batchFiles = new List<string>();
            for (uint bid = start; bid < end; bid++)
            {
                var b = index.Bundles[bid];
                if (b.Size == 0 || b.Size > (4 << 20)) continue;
                string bp;
                try { bp = index.GetBlockPath(b.BlockIndex); } catch { continue; }
                if (!File.Exists(bp)) continue;
                string tf = Path.Combine(tmpDir, $"b_{bid}.block");
                using (var fs = File.OpenRead(bp))
                {
                    fs.Seek(b.Offset, SeekOrigin.Begin);
                    var buf = new byte[b.Size];
                    fs.ReadExactly(buf);
                    File.WriteAllBytes(tf, buf);
                }
                batchFiles.Add(tf);
            }

            var amAll = new AssetsManager { Game = srGame, Silent = true, ResolveDependencies = false };
            int written = 0, matchedIcons = 0;
            try
            {
                amAll.LoadFiles(batchFiles.ToArray(), mergeSplitAssets: false);
                foreach (var af in amAll.assetsFileList)
                {
                    var ab = af.Objects.OfType<AssetBundle>().FirstOrDefault();
                    var key = ab?.m_Container?.FirstOrDefault().Key ?? "";
                    if (!key.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string avatarId = Path.GetFileNameWithoutExtension(key);
                    if (!HsrIdToNames.TryGetValue(avatarId, out var aliases)) continue;

                    var tex = af.Objects.OfType<Texture2D>().FirstOrDefault();
                    if (tex == null) continue;
                    byte[] png;
                    using (var ms = tex.ConvertToStream(ImageFormat.Png, flip: true))
                    {
                        if (ms == null) continue;
                        png = ms.ToArray();
                    }
                    matchedIcons++;
                    foreach (var alias in aliases)
                    {
                        if (!aliasToIds.TryGetValue(alias, out var ids)) continue;
                        foreach (var cid in ids)
                        {
                            string dest = Path.Combine(outDir, HashCatalogId(cid) + ".png");
                            if (!File.Exists(dest))
                            {
                                File.WriteAllBytes(dest, png);
                                written++;
                            }
                        }
                    }
                }
            }
            finally { amAll.Clear(); }
            Console.WriteLine($"[StarRail] Native icons extracted in {sw.Elapsed.TotalSeconds:F1}s: {written} files from {matchedIcons} avatar icons");
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }
    }

    internal static void ExtractGenshinIcons(string gameDir, string catalogPath, string outDir)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outDir);
        var doc = JObject.Parse(File.ReadAllText(catalogPath));
        var models = doc["models"] as JArray;
        if (models == null || models.Count == 0) return;

        // Map character key (e.g. "Barbara", "Hutao", "PlayerBoy") -> list of catalog IDs
        var keyToIds = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in models)
        {
            string id = (string)m["id"];
            if (string.IsNullOrEmpty(id)) continue;
            string dest = Path.Combine(outDir, HashCatalogId(id) + ".png");
            if (File.Exists(dest)) continue;
            var rm = Regex.Match(id, @"^Avatar_(?:Girl|Lady|Boy|Male|Loli)_[^_]+_([A-Za-z0-9]+)$", RegexOptions.IgnoreCase);
            if (!rm.Success) continue;
            string key = rm.Groups[1].Value;
            if (!keyToIds.TryGetValue(key, out var list)) keyToIds[key] = list = new List<string>();
            list.Add(id);
            needed.Add("UI_AvatarIcon_" + key);
            needed.Add("UI_AvatarIcon_Side_" + key);
        }
        if (keyToIds.Count == 0)
        {
            Console.WriteLine("[Genshin] All native icons already extracted.");
            return;
        }

        string dataRoot = Genshin.ResolveDataRoot(gameDir);
        string streaming = Path.Combine(dataRoot, "StreamingAssets");
        string blocksRoot = Genshin.ResolveBlocksRoot(gameDir);
        var blkFiles = Genshin.CollectResourceBlocksPublic(streaming, blocksRoot);

        Logger.Flags = LoggerEvent.None;
        var giGame = GameManager.GetGame("GI") ?? throw new InvalidDataException("Missing GI profile.");
        BlbUtils.InitKeys(CryptoHelper.Blb3RC4Key, CryptoHelper.Blb3SBox, CryptoHelper.Blb3ShiftRow, CryptoHelper.Blb3Key, CryptoHelper.Blb3Mul);

        // Prefer front icons (UI_AvatarIcon_<Key>) over Side icons (UI_AvatarIcon_Side_<Key>).
        var bestIcon = new ConcurrentDictionary<string, (bool isFront, byte[] png)>(StringComparer.OrdinalIgnoreCase);
        byte[] needle = Encoding.ASCII.GetBytes("UI_AvatarIcon_");

        Parallel.ForEach(blkFiles, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 16) },
            () => new AssetsManager { Game = giGame, SkipProcess = true, ResolveDependencies = false, Silent = true, SpecifyUnityVersion = "2017.4.30f1" },
            (blk, _, am) =>
            {
                try { Genshin.ScanBlkForIcons(blk, blocksRoot, giGame, am, needle, needed, keyToIds, bestIcon); }
                catch { }
                return am;
            },
            am => am.Clear());

        int written = 0;
        foreach (var kv in bestIcon)
        {
            if (!keyToIds.TryGetValue(kv.Key, out var ids)) continue;
            foreach (var cid in ids)
            {
                string dest = Path.Combine(outDir, HashCatalogId(cid) + ".png");
                File.WriteAllBytes(dest, kv.Value.png);
                written++;
            }
        }
        Console.WriteLine($"[Genshin] Native icons extracted in {sw.Elapsed.TotalSeconds:F1}s: {written} files ({bestIcon.Count}/{keyToIds.Count} characters)");
    }
}
