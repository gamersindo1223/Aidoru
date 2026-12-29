// Adapted from the supplied ZZZModelExtractor/Program.cs ().
// Reuse the Unity GMDL writer. Never invoke the FBX app or load animation clips.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AnimeStudio;
using K4os.Hash.xxHash;
using Newtonsoft.Json.Linq;

namespace Aidoru.Import.StarRail;

internal static class Zzz
{
    internal static void Extract(string gameDir, string catalog, string id, string output)
    {
        var clock = Stopwatch.StartNew();
        var catalogDir = Path.GetDirectoryName(catalog) ?? "";
        var local = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "ZZZ"));
        if (!Path.GetFileName(catalog).Equals("zzz.json", StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(id, @"\AAvatar_(Male|Female)_Size\d+_[A-Za-z0-9]+_Model\z") || new FileInfo(catalog).Length > 2 << 20)
            throw new InvalidDataException();
        var data = JObject.Parse(File.ReadAllText(catalog));
        if ((string)data["game"] != "zzz" || (int)data["formatVersion"] != 1) throw new InvalidDataException();
        var row = data["models"].Single(m => (string)m["id"] == id && (string)m["category"] == "character");
        if (Program.IsChibiVariant(id) || Program.IsChibiVariant((string)row["name"]))
            throw new InvalidDataException("Chibi models are not supported.");
        var pathId = (long)row["pathId"];
        var streaming = Path.Combine(gameDir, "ZenlessZoneZero_Data", "StreamingAssets");
        var blocks = Program.CheckPath(Path.Combine(streaming, "Blocks"));
        string Block(string name)
        {
            if (string.IsNullOrEmpty(name) || !Regex.IsMatch(name, @"\A\d+\.blk\z")) throw new InvalidDataException();
            return Program.CheckPath(Path.Combine(blocks, name));
        }
        var file = Block((string)row["block"]);
        var map = Path.Combine(catalogDir, "zzz.bin");
        if (!File.Exists(map)) map = Path.Combine(local, "zzz.bin");
        map = Program.CheckPath(map);
        using (var br = new BinaryReader(File.OpenRead(map)))
            if (!br.ReadString().Equals(blocks, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        Directory.CreateDirectory(output);
        Environment.CurrentDirectory = output;
        Logger.Flags = LoggerEvent.None;
        var game = GameManager.GetGame("ZZZ") ?? throw new InvalidDataException();
        Program.Stage = "ZZZ dependency map";
        if (!AssetsHelper.LoadCABMap(map)) throw new InvalidDataException();
        ConfigureTypeFlags();
        Animator Find(AssetsManager reader) => reader.assetsFileList.SelectMany(f => f.Objects).OfType<Animator>()
            .First(a => a.m_PathID == pathId && a.Name == id && a.m_HasTransformHierarchy);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var needed = new Dictionary<string, string>(StringComparer.Ordinal);
        var probe = new AssetsManager { Game = game, ResolveDependencies = false };
        try
        {
            Program.Stage = "ZZZ selected animator";
            probe.LoadFiles(new[] { file }, mergeSplitAssets: false);
            var animator = Find(probe);
            if (!animator.m_GameObject.TryGet(out var root)) throw new InvalidDataException();
            cabs.Add(animator.assetsFile.fileName);
            if (!AssetsHelper.TryGetCABLocation(animator.assetsFile.fileName, out _, out _)) files.Add(file);
            foreach (var ext in animator.assetsFile.m_Externals) cabs.Add(ext.fileName);
            var children = new List<string>();
            var lod = new Dictionary<string, string>();
            CollectNullMeshChildren(root.m_Transform, children, lod);
            if (children.Count > 0)
            {
                Program.Stage = "ZZZ LOD index";
                var master = FindIndexBlock(Program.CheckPath(Path.Combine(streaming, "res_version")), blocks);
                var lookup = LoadMasterAssetIndex(Block(Path.GetFileName(master)), blocks, game);
                bool Resolve(string child, string path)
                {
                    if (path == null || !TryLookupBlock(path, lookup, blocks, out var meshFile)) return false;
                    files.Add(Block(Path.GetFileName(meshFile)));
                    needed[child] = Path.GetFileNameWithoutExtension(path);
                    return true;
                }
                var missing = children.ToHashSet(StringComparer.Ordinal);
                foreach (var child in children.Distinct())
                {
                    string PathFor(string model) => $"Assets/OriginalResRepos/ART/DiscreteMeshAssets/{model}/SeparateMesh_{model}_{child}.mesh";
                    if (Resolve(child, lod.GetValueOrDefault(child)) || Resolve(child, PathFor(id)) || Resolve(child, PathFor(id[..^6])))
                        missing.Remove(child);
                }
                // Some _Model prefabs store LOD paths only on their UI or city companion.
                var companions = row["companions"]?.Values<string>() ?? Enumerable.Empty<string>();
                foreach (string other in companions.Take(4))
                {
                    if (missing.Count == 0) break;
                    var companion = new AssetsManager { Game = game, ResolveDependencies = false };
                    try
                    {
                        companion.LoadFiles(new[] { Block(other) }, mergeSplitAssets: false);
                        foreach (var mb in companion.assetsFileList.SelectMany(f => f.Objects).OfType<MonoBehaviour>())
                            if (mb.Name == "NapLodController" && mb.m_GameObject.TryGet(out var go) && missing.Contains(go.Name) &&
                                Resolve(go.Name, ExtractLod0MeshPath(mb))) missing.Remove(go.Name);
                    }
                    finally { companion.Clear(); }
                }
                Console.WriteLine($"LOD: {children.Count} targets, {needed.Count} resolved, {lookup.Count} catalog paths, {files.Count} blocks");
            }
        }
        finally { probe.Clear(); }

        // Expanding whole blocks pulls in unrelated scenes. Follow only this Animator's CAB graph,
        // retaining whole-file reads for the separate LOD blocks identified by the asset index.
        Program.Stage = "ZZZ character dependencies";
        AssetsHelper.AddCABOffsetsFast(files, cabs);
        foreach (var cab in cabs)
            if (AssetsHelper.TryGetCABLocation(cab, out var path, out _)) files.Add(Block(Path.GetFileName(path)));
        var reader = new AssetsManager { Game = game, ResolveDependencies = false };
        try
        {
            Program.Stage = "ZZZ load character";
            reader.LoadFiles(files.ToArray(), mergeSplitAssets: false);
            var animator = Find(reader);
            if (!animator.m_GameObject.TryGet(out var root) || root.Name != id) throw new InvalidDataException();
            var meshes = reader.assetsFileList.SelectMany(f => f.Objects).OfType<Mesh>().ToLookup(m => m.m_Name);
            void Attach(Transform t)
            {
                if (t == null) return;
                if (t.m_GameObject.TryGet(out var go) && needed.TryGetValue(go.Name, out var name))
                {
                    var mesh = meshes[name].FirstOrDefault() ?? throw new InvalidDataException("Missing ZZZ LOD mesh: " + name);
                    var ptr = new PPtr<Mesh>(0, mesh.m_PathID, mesh.assetsFile);
                    if (go.m_SkinnedMeshRenderer?.m_Mesh.IsNull == true) go.m_SkinnedMeshRenderer.m_Mesh = ptr;
                    if (go.m_MeshFilter?.m_Mesh.IsNull == true) go.m_MeshFilter.m_Mesh = ptr;
                }
                foreach (var child in t.m_Children) if (child.TryGet(out var bone)) Attach(bone);
            }
            Program.Stage = "ZZZ LOD binding";
            Attach(root.m_Transform);
            var entry = new CatalogEntry { Id = id, Name = (string)row["name"], Category = "character", Container = id };
            ModelExtractor.ExportRoot(entry, root, null, output, clock, "zzz");
        }
        finally { reader.Clear(); }
    }

    static void CollectNullMeshChildren(Transform t, List<string> nullMeshChildren, Dictionary<string, string> lodPaths)
    {
        if (t == null) return;
        if (t.m_GameObject.TryGet(out var g))
        {
            bool needsMesh = (g.m_SkinnedMeshRenderer != null && g.m_SkinnedMeshRenderer.m_Mesh.IsNull)
                          || (g.m_MeshFilter != null && g.m_MeshFilter.m_Mesh.IsNull);
            if (needsMesh)
            {
                nullMeshChildren.Add(g.Name);
                foreach (var compPtr in g.m_Components)
                {
                    if (compPtr.TryGet<MonoBehaviour>(out var mb) && mb.Name == "NapLodController")
                    {
                        var p = ExtractLod0MeshPath(mb);
                        if (p != null) lodPaths[g.Name] = p;
                    }
                }
            }
        }
        foreach (var c in t.m_Children)
            if (c.TryGet(out var ct))
                CollectNullMeshChildren(ct, nullMeshChildren, lodPaths);
    }

    static string ExtractLod0MeshPath(MonoBehaviour mb)
    {
        var raw = mb.GetRawData();
        if (raw == null || raw.Length == 0) return null;
        var ascii = Encoding.UTF8.GetString(raw);
        var matches = Regex.Matches(ascii, @"Assets/[A-Za-z0-9_/\.-]+\.mesh");
        if (matches.Count == 0) return null;
        foreach (Match m in matches)
        {
            if (!Regex.IsMatch(m.Value, @"_LOD[1-9]\.mesh$", RegexOptions.IgnoreCase))
                return m.Value;
        }
        return matches[0].Value;
    }

    static bool TryLookupBlock(string assetPath, Dictionary<ulong, ulong> hashToBlock, string blocksDir, out string blkPath)
    {
        blkPath = null;
        var hasher = new XXH64(0);
        hasher.Update(Encoding.UTF8.GetBytes(assetPath.ToLowerInvariant()));
        ulong h = hasher.Digest();
        if (hashToBlock.TryGetValue(h, out var blkId))
        {
            var candidate = Path.Combine(blocksDir, $"{blkId}.blk");
            if (File.Exists(candidate))
            {
                blkPath = candidate;
                return true;
            }
        }
        return false;
    }

    static string FindIndexBlock(string resVersionPath, string blocksDir)
    {
        if (File.Exists(resVersionPath))
        {
            var root = JObject.Parse(File.ReadAllText(resVersionPath));
            var files = root["files"] as JArray;
            if (files != null)
            {
                // ZZZ's master NapAssetBundleIndexAsset block is the single Blocks/*.blk entry without "tags"
                foreach (var item in files.Reverse())
                {
                    var remoteName = item["remoteName"]?.ToString() ?? "";
                    var tags = item["tags"] as JArray;
                    if (remoteName.StartsWith("Blocks/", StringComparison.OrdinalIgnoreCase)
                        && !remoteName.StartsWith("Blocks/Data/", StringComparison.OrdinalIgnoreCase)
                        && (tags == null || tags.Count == 0))
                    {
                        var candidate = Path.Combine(blocksDir, Path.GetFileName(remoteName));
                        if (File.Exists(candidate))
                            return candidate;
                    }
                }
            }
        }
        throw new FileNotFoundException($"Could not auto-detect master NapAssetBundleIndexAsset .blk from {resVersionPath}");
    }

    static Dictionary<ulong, ulong> LoadMasterAssetIndex(string indexBlkPath, string blocksDir, Game game)
    {
        var amIdx = new AssetsManager { Game = game, SkipProcess = true, ResolveDependencies = false };
        byte[] indexRaw = null;
        try
        {
            amIdx.LoadFiles(indexBlkPath);
            foreach (var af in amIdx.assetsFileList)
            {
                foreach (var info in af.m_Objects)
                {
                    if (info.classID == 6776977) // NapAssetBundleIndexAsset
                    {
                        if (info.byteSize > 256 << 20) throw new InvalidDataException();
                        var or = new ObjectReader(af.reader, af, info, game);
                        or.Reset();
                        indexRaw = or.ReadBytes((int)info.byteSize);
                        break;
                    }
                }
                if (indexRaw != null) break;
            }
        }
        finally { amIdx.Clear(); }

        if (indexRaw == null)
            throw new InvalidDataException($"NapAssetBundleIndexAsset (classID 6776977) not found in {indexBlkPath}");

        using var ms = new MemoryStream(indexRaw);
        using var br = new BinaryReader(ms);

        int nlen = br.ReadInt32();
        ms.Position += nlen;
        int rem = (int)(ms.Position % 4);
        if (rem != 0) ms.Position += 4 - rem;

        int assetCnt = br.ReadInt32();
        if (assetCnt <= 0 || assetCnt > (ms.Length - ms.Position) / 12) throw new InvalidDataException();
        var assets = new (uint bundle, ulong pathHash)[assetCnt];
        for (int i = 0; i < assetCnt; i++)
            assets[i] = (br.ReadUInt32(), br.ReadUInt64());

        int bundleCnt = br.ReadInt32();
        if (bundleCnt <= 0 || bundleCnt > (ms.Length - ms.Position) / 32) throw new InvalidDataException();
        long bundleStart = ms.Position;

        // Auto-detect IndexBundleRef struct stride (44 bytes in current ZZZ, 36 bytes in older ZZZ)
        // by verifying that the parsed block table starts with real .blk filenames in blocksDir.
        int detectedStride = -1;
        foreach (int stride in new[] { 44, 36, 40, 48, 32, 52 })
        {
            long blockCntPos = bundleStart + (long)bundleCnt * stride;
            if (blockCntPos + 4 > indexRaw.Length) continue;
            ms.Position = blockCntPos;
            int candBlockCnt = br.ReadInt32();
            if (candBlockCnt <= 0 || candBlockCnt > 200_000) continue;
            if (blockCntPos + 4 + (long)candBlockCnt * 9 > indexRaw.Length) continue;

            int verifyCount = Math.Min(5, candBlockCnt);
            int hits = 0;
            for (int v = 0; v < verifyCount; v++)
            {
                ulong blkId = br.ReadUInt64();
                byte loc = br.ReadByte();
                if (loc <= 16 && File.Exists(Path.Combine(blocksDir, $"{blkId}.blk")))
                    hits++;
            }
            if (hits >= Math.Min(3, verifyCount))
            {
                detectedStride = stride;
                break;
            }
        }
        if (detectedStride < 0)
            throw new InvalidDataException("Unable to detect IndexBundleRef stride in NapAssetBundleIndexAsset.");

        ms.Position = bundleStart;
        var bundleBlockIdx = new uint[bundleCnt];
        for (int i = 0; i < bundleCnt; i++)
        {
            long p = ms.Position;
            bundleBlockIdx[i] = br.ReadUInt32();
            ms.Position = p + detectedStride;
        }

        int blockCnt = br.ReadInt32();
        var blocks = new ulong[blockCnt];
        for (int i = 0; i < blockCnt; i++)
        {
            blocks[i] = br.ReadUInt64();
            br.ReadByte(); // location
        }

        var map = new Dictionary<ulong, ulong>(assetCnt);
        for (int i = 0; i < assetCnt; i++)
        {
            uint bIdx = assets[i].bundle;
            if (bIdx < bundleCnt)
            {
                uint blkIdx = bundleBlockIdx[bIdx];
                if (blkIdx < blockCnt)
                    map[assets[i].pathHash] = blocks[blkIdx];
            }
        }
        return map;
    }

    internal static void ExtractIcons(string gameDir, string catalogPath, string outDir)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outDir);

        var data = JObject.Parse(File.ReadAllText(catalogPath));
        var models = data["models"] as JArray;
        if (models == null || models.Count == 0) return;

        var pending = new List<(string Id, string Stem, string Dest)>();
        foreach (var m in models)
        {
            if ((string)m["category"] != "character") continue;
            string id = (string)m["id"];
            if (string.IsNullOrEmpty(id)) continue;
            string dest = Path.Combine(outDir, IconExtractor.HashCatalogId(id) + ".png");
            if (File.Exists(dest)) continue;
            var rm = Regex.Match(id, @"^Avatar_(?:Male|Female)_Size\d+_([A-Za-z0-9]+)_Model$", RegexOptions.IgnoreCase);
            if (!rm.Success) continue;
            pending.Add((id, rm.Groups[1].Value, dest));
        }

        if (pending.Count == 0)
        {
            Console.WriteLine("[ZZZ] All native icons already cached.");
            return;
        }

        string streaming = Path.Combine(gameDir, "ZenlessZoneZero_Data", "StreamingAssets");
        string blocksDir = Program.CheckPath(Path.Combine(streaming, "Blocks"));
        string dataBlocksDir = Path.Combine(blocksDir, "Data");
        if (!Directory.Exists(dataBlocksDir))
            throw new DirectoryNotFoundException("ZZZ Blocks/Data directory not found.");

        Logger.Flags = LoggerEvent.None;
        var game = GameManager.GetGame("ZZZ") ?? throw new InvalidDataException("Missing ZZZ profile.");

        // 1. Discover character stem -> IconRole suffix automatically from ZZZ config TextAssets.
        // Sort Data/*.blk by file size ascending so the ~8-10MB gameplay config block is read first.
        var nameToSuffix = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool foundSkins = false, foundPartner = false;
        var dataBlks = new DirectoryInfo(dataBlocksDir).EnumerateFiles("*.blk").OrderBy(f => f.Length).ToArray();
        var amData = new AssetsManager { Game = game, Silent = true, SkipProcess = true, ResolveDependencies = false };
        foreach (var blk in dataBlks)
        {
            if (foundSkins && foundPartner) break;
            try
            {
                amData.LoadFiles(new[] { blk.FullName }, mergeSplitAssets: false);
                foreach (var af in amData.assetsFileList)
                {
                    foreach (var info in af.m_Objects)
                    {
                        if (info.classID != 49 || info.byteSize <= 0 || info.byteSize > 4 * 1024 * 1024) continue;
                        var reader = new ObjectReader(af.reader, af, info, game);
                        reader.Reset();
                        var raw = reader.ReadBytes((int)info.byteSize);

                        if (!foundSkins && raw.AsSpan().IndexOf("AvatarSkin_"u8) >= 0 && raw.AsSpan().IndexOf("IconRole"u8) >= 0)
                        {
                            string ascii = Encoding.Latin1.GetString(raw);
                            var tokens = Regex.Matches(ascii, @"[A-Za-z0-9_/\.]{4,}").Select(x => x.Value).ToArray();
                            int parsed = 0;
                            for (int i = 0; i < tokens.Length; i++)
                            {
                                var sm = Regex.Match(tokens[i], @"^AvatarSkin_([A-Za-z0-9]+)_Name_+(\d+)$");
                                if (!sm.Success) continue;
                                string charName = sm.Groups[1].Value;
                                string skinVer = sm.Groups[2].Value;
                                string variantName = i > 0 && Regex.IsMatch(tokens[i - 1], @"^[A-Z][A-Za-z0-9]{3,}$") &&
                                    !tokens[i - 1].StartsWith("AvatarSkin_", StringComparison.Ordinal) &&
                                    !tokens[i - 1].StartsWith("IconRole", StringComparison.Ordinal)
                                    ? tokens[i - 1] : null;
                                for (int j = i + 1; j < Math.Min(i + 5, tokens.Length); j++)
                                {
                                    if (!tokens[j].StartsWith("IconRole", StringComparison.Ordinal)) continue;
                                    string suffix = tokens[j].Substring("IconRole".Length);
                                    if (!Regex.IsMatch(suffix, @"^\d+(?:_\d+)?$")) continue;
                                    if (skinVer == "000" || !nameToSuffix.ContainsKey(charName))
                                        nameToSuffix[charName] = suffix;
                                    if (!string.IsNullOrEmpty(variantName) && !nameToSuffix.ContainsKey(variantName))
                                        nameToSuffix[variantName] = suffix;
                                    parsed++;
                                    break;
                                }
                            }
                            if (parsed >= 10) foundSkins = true;
                        }

                        if (!foundPartner && raw.AsSpan().IndexOf("IconRole/UnPacker/IconRole"u8) >= 0 &&
                            raw.AsSpan().IndexOf("Avatar_"u8) >= 0)
                        {
                            string ascii = Encoding.Latin1.GetString(raw);
                            var matches = Regex.Matches(ascii, @"IconRole/UnPacker/IconRole(\d+(?:_\d+)?)|Avatar_(?:Male|Female)_Size\d+_([A-Za-z0-9]+)\b");
                            string lastSuffix = null;
                            int lastEnd = -1;
                            int parsed = 0;
                            foreach (Match rm in matches)
                            {
                                if (rm.Groups[1].Success)
                                {
                                    lastSuffix = rm.Groups[1].Value;
                                    lastEnd = rm.Index + rm.Length;
                                }
                                else if (rm.Groups[2].Success && lastSuffix != null && rm.Index - lastEnd < 200)
                                {
                                    string charName = rm.Groups[2].Value;
                                    if (!nameToSuffix.ContainsKey(charName))
                                        nameToSuffix[charName] = lastSuffix;
                                    parsed++;
                                    lastSuffix = null;
                                }
                            }
                            if (parsed >= 10) foundPartner = true;
                        }
                    }
                }
            }
            catch { }
            finally { amData.Clear(); }
        }

        if (nameToSuffix.Count == 0)
        {
            Console.WriteLine("[ZZZ] Could not locate character icon table in Blocks/Data.");
            return;
        }

        // 2. Resolve each pending character stem -> icon asset path -> .blk via NapAssetBundleIndexAsset.
        string masterBlk = FindIndexBlock(Program.CheckPath(Path.Combine(streaming, "res_version")), blocksDir);
        var assetIndex = LoadMasterAssetIndex(masterBlk, blocksDir, game);

        // blkPath -> (texName -> list of destination PNG files)
        var blkPlan = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);

        string ResolveSuffix(string stem)
        {
            if (nameToSuffix.TryGetValue(stem, out string exact)) return exact;
            string bestKey = null;
            foreach (string k in nameToSuffix.Keys)
            {
                if (k.Length >= 4 && stem.StartsWith(k, StringComparison.OrdinalIgnoreCase) &&
                    (bestKey == null || k.Length > bestKey.Length))
                    bestKey = k;
            }
            return bestKey != null ? nameToSuffix[bestKey] : null;
        }

        bool ResolveIconAsset(string suffix, out string blkPath, out string texName)
        {
            blkPath = null;
            texName = null;
            var candidates = new List<string>(4)
            {
                $"Assets/NapResources/UI/Sprite/A1DynamicLoad/IconRoleCircle/UnPacker/IconRoleCircle{suffix}.png",
                $"Assets/NapResources/UI/Sprite/A1DynamicLoad/IconRole/UnPacker/IconRole{suffix}.png",
            };
            int us = suffix.IndexOf('_');
            if (us > 0)
            {
                string baseSuf = suffix.Substring(0, us);
                candidates.Add($"Assets/NapResources/UI/Sprite/A1DynamicLoad/IconRoleCircle/UnPacker/IconRoleCircle{baseSuf}.png");
                candidates.Add($"Assets/NapResources/UI/Sprite/A1DynamicLoad/IconRole/UnPacker/IconRole{baseSuf}.png");
            }
            foreach (string path in candidates)
            {
                if (TryLookupBlock(path, assetIndex, blocksDir, out blkPath))
                {
                    texName = Path.GetFileNameWithoutExtension(path);
                    return true;
                }
            }
            return false;
        }

        foreach (var item in pending)
        {
            string suffix = ResolveSuffix(item.Stem);
            if (string.IsNullOrEmpty(suffix)) continue;
            if (!ResolveIconAsset(suffix, out string blkPath, out string texName)) continue;
            if (!blkPlan.TryGetValue(blkPath, out var map))
                blkPlan[blkPath] = map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (!map.TryGetValue(texName, out var dests))
                map[texName] = dests = new List<string>();
            dests.Add(item.Dest);
        }

        // 3. Extract matching Texture2D icons from only the required blocks.
        TypeFlags.SetTypes(new Dictionary<ClassIDType, (bool, bool)>
        {
            { ClassIDType.Texture2D, (true, false) },
        });
        int written = 0;
        var amTex = new AssetsManager { Game = game, Silent = true, ResolveDependencies = false };
        foreach (var kv in blkPlan)
        {
            try
            {
                amTex.LoadFiles(new[] { kv.Key }, mergeSplitAssets: false);
                var neededNames = kv.Value;
                var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var tex in amTex.assetsFileList.SelectMany(af => af.Objects.OfType<Texture2D>()))
                {
                    if (string.IsNullOrEmpty(tex.m_Name) || !neededNames.TryGetValue(tex.m_Name, out var dests)) continue;
                    if (!done.Add(tex.m_Name)) continue;
                    using var pngMs = tex.ConvertToStream(ImageFormat.Png, flip: true);
                    if (pngMs == null) continue;
                    byte[] pngBytes = pngMs.ToArray();
                    foreach (string dest in dests)
                    {
                        string tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        File.WriteAllBytes(tmp, pngBytes);
                        File.Move(tmp, dest, overwrite: true);
                        written++;
                    }
                    if (done.Count == neededNames.Count) break;
                }
            }
            catch { }
            finally { amTex.Clear(); }
        }

        Console.WriteLine($"[ZZZ] Native icons extracted in {sw.Elapsed.TotalSeconds:F1}s: {written}/{pending.Count} characters ({blkPlan.Count} blocks)");
    }

    static void ConfigureTypeFlags()
    {
        // AnimationClip intentionally disabled to avoid ACL.ZZZV2 native crash (0xC0000005)
        TypeFlags.SetTypes(new Dictionary<ClassIDType, (bool, bool)> {
            { ClassIDType.Animator, (true, true) },
            { ClassIDType.AssetBundle, (true, false) },
            { ClassIDType.Avatar, (true, false) },
            { ClassIDType.GameObject, (true, false) },
            { ClassIDType.IndexObject, (true, false) },
            { ClassIDType.Material, (true, false) },
            { ClassIDType.Mesh, (true, false) },
            { ClassIDType.MeshFilter, (true, false) },
            { ClassIDType.MeshRenderer, (true, false) },
            { ClassIDType.MonoBehaviour, (true, false) },
            { ClassIDType.MonoScript, (true, false) },
            { ClassIDType.RectTransform, (true, false) },
            { ClassIDType.Shader, (true, false) },
            { ClassIDType.SkinnedMeshRenderer, (true, false) },
            { ClassIDType.Texture2D, (true, false) },
            { ClassIDType.Transform, (true, false) },
        });
    }
}
