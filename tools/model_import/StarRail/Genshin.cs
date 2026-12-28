// Direct Genshin Impact (Blb3) package indexer and GMDL v1 character extractor.
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AnimeStudio;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aidoru.Import.StarRail;

internal static class Genshin
{
    private const string UnityVersion = "2017.4.30f1";

    private static readonly Regex PlayableBodyRegex = new(
        @"\AAvatar_(?:Girl|Lady|Boy|Male|Loli)_(?:Sword|Claymore|Pole|Bow|Catalyst)_([A-Za-z0-9]+)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex ExcludeNameRegex = new(
        @"(?:RP\d+|Pre|LittleIdol|Test|Trial|Npc|Monster|Weapon|Gadget|Effect|Eff|Cutscene|Preview|Dummy|Clone|LOD[1-9])\z" +
        @"|(?:^|[^a-z]|(?-i:(?<=[a-z])(?=[A-Z])))(?:chibi|mini|puchi|petit|dresspetit|super[_ -]?deformed|sd[_ -]?chara|mbdy|mchr)(?:(?![a-z])|(?-i:(?<=[a-z])(?=[A-Z])))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Alhatham"] = "Alhaitham",
        ["Ambor"] = "Amber",
        ["Ayaka"] = "Kamisato Ayaka",
        ["Ayato"] = "Kamisato Ayato",
        ["Baizhuer"] = "Baizhu",
        ["Feiyan"] = "Yanfei",
        ["Heizo"] = "Shikanoin Heizou",
        ["Hutao"] = "Hu Tao",
        ["Itto"] = "Arataki Itto",
        ["Kazuha"] = "Kaedehara Kazuha",
        ["Kokomi"] = "Sangonomiya Kokomi",
        ["Liney"] = "Lyney",
        ["Liuyun"] = "Xianyun",
        ["Momoka"] = "Kirara",
        ["Noel"] = "Noelle",
        ["PlayerBoy"] = "Aether",
        ["PlayerGirl"] = "Lumine",
        ["Qin"] = "Jean",
        ["Sara"] = "Kujou Sara",
        ["Shinobu"] = "Kuki Shinobu",
        ["Shougun"] = "Raiden Shogun",
        ["Tohma"] = "Thoma",
        ["Yae"] = "Yae Miko",
        ["Yunjin"] = "Yun Jin",
    };

    internal static string ResolveDataRoot(string gameDir)
    {
        foreach (string sub in new[] { "GenshinImpact_Data", "YuanShen_Data" })
        {
            string candidate = Path.Combine(gameDir, sub);
            if (Directory.Exists(candidate)) return Program.CheckPath(candidate);
        }
        if (Directory.Exists(Path.Combine(gameDir, "StreamingAssets", "AssetBundles", "blocks")))
            return Program.CheckPath(gameDir);
        throw new DirectoryNotFoundException("GenshinImpact_Data or YuanShen_Data not found.");
    }

    internal static string ResolveBlocksRoot(string gameDir)
    {
        string dataRoot = ResolveDataRoot(gameDir);
        string blocks = Path.Combine(dataRoot, "StreamingAssets", "AssetBundles", "blocks");
        if (!Directory.Exists(blocks))
            throw new DirectoryNotFoundException("AssetBundles/blocks directory not found.");
        return Program.CheckPath(blocks);
    }

    private sealed class CabEntry
    {
        public string Path;
        public long Offset;
        public List<string> Dependencies;
    }

    private sealed class AvatarCandidate
    {
        public string Id;
        public string Name;
        public string Block;
        public long Offset;
        public string Cab;
        public long PathId;
        public int SkinnedCount;
        public int TransformCount;
        public bool HasTransformHierarchy;
    }

    private readonly struct BlockInfo
    {
        public readonly uint CompressedSize;
        public readonly uint UncompressedSize;
        public readonly CompressionType Compression;
        public BlockInfo(uint c, uint u, CompressionType comp)
        {
            CompressedSize = c;
            UncompressedSize = u;
            Compression = comp;
        }
    }

    private readonly struct NodeInfo
    {
        public readonly int Offset;
        public readonly int Size;
        public readonly string Path;
        public NodeInfo(int o, int s, string p)
        {
            Offset = o;
            Size = s;
            Path = p;
        }
    }

    internal static void BuildCatalog(string gameDir, string outDir, bool dumpAllAvatars = false)
    {
        var clock = Stopwatch.StartNew();
        Program.Stage = "Genshin paths";
        string dataRoot = ResolveDataRoot(gameDir);
        string streaming = Path.Combine(dataRoot, "StreamingAssets");
        string blocksRoot = ResolveBlocksRoot(gameDir);

        // Enumerate resource .blk files (prefer res_versions_streaming so MiHoYoBinData-only data blocks are skipped).
        var blkFiles = CollectResourceBlocks(streaming, blocksRoot);
        if (blkFiles.Count == 0)
            throw new FileNotFoundException("No Genshin .blk files found.");

        Program.Stage = "Genshin Blb3 init";
        Logger.Flags = LoggerEvent.None;
        var game = GameManager.GetGame("GI") ?? throw new InvalidDataException("Missing AnimeStudio GI profile.");
        BlbUtils.InitKeys(CryptoHelper.Blb3RC4Key, CryptoHelper.Blb3SBox, CryptoHelper.Blb3ShiftRow, CryptoHelper.Blb3Key, CryptoHelper.Blb3Mul);

        var cabMap = new ConcurrentDictionary<string, CabEntry>(StringComparer.OrdinalIgnoreCase);
        var avatars = new ConcurrentBag<AvatarCandidate>();
        var allAvatarNames = dumpAllAvatars ? new ConcurrentBag<string>() : null;
        int processed = 0;
        int totalChunks = 0;
        int errors = 0;

        Program.Stage = "Genshin block scan";
        int workers = Math.Clamp(Environment.ProcessorCount, 2, 16);
        var opts = new ParallelOptions { MaxDegreeOfParallelism = workers };

        Parallel.ForEach(blkFiles, opts, () => new AssetsManager
        {
            Game = game,
            SkipProcess = true,
            ResolveDependencies = false,
            Silent = true,
            SpecifyUnityVersion = UnityVersion,
        }, (blkPath, _, localAm) =>
        {
            try
            {
                int chunks = ScanBlkFile(blkPath, blocksRoot, game, localAm, cabMap, avatars, allAvatarNames);
                Interlocked.Add(ref totalChunks, chunks);
            }
            catch
            {
                Interlocked.Increment(ref errors);
            }
            int done = Interlocked.Increment(ref processed);
            if (done % 250 == 0 || done == blkFiles.Count)
                Console.WriteLine($"[Genshin] Scanned {done}/{blkFiles.Count} blocks ({cabMap.Count:N0} CABs, {avatars.Count} avatar hits) in {clock.Elapsed.TotalSeconds:F1}s");
            return localAm;
        }, localAm => localAm.Clear());

        Program.Stage = "Genshin catalog filter";
        Directory.CreateDirectory(outDir);
        Program.CheckPath(outDir);

        if (dumpAllAvatars && allAvatarNames != null)
        {
            var sortedAll = allAvatarNames.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
            File.WriteAllLines(Path.Combine(outDir, "all_avatars_debug.txt"), sortedAll);
            Console.WriteLine($"[Genshin] Wrote {sortedAll.Length} raw Avatar_* names to all_avatars_debug.txt");
        }

        // Select best playable Avatar prefab per unique ID (preferring highest skinnedMeshCount + transformCount).
        var bestById = new Dictionary<string, AvatarCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var cand in avatars)
        {
            if (!IsPlayableAvatarId(cand.Id)) continue;
            if (!cand.HasTransformHierarchy || cand.SkinnedCount <= 0 || cand.TransformCount < 20) continue;
            if (!bestById.TryGetValue(cand.Id, out var prev) ||
                cand.SkinnedCount > prev.SkinnedCount ||
                (cand.SkinnedCount == prev.SkinnedCount && cand.TransformCount > prev.TransformCount))
            {
                bestById[cand.Id] = cand;
            }
        }

        if (bestById.Count == 0)
            throw new InvalidDataException($"No playable Genshin characters found in {blkFiles.Count} blocks ({errors} errors).");

        string runTag = Guid.NewGuid().ToString("N");
        Program.Stage = "Genshin write CABMap";
        string mapPath = Path.Combine(outDir, "genshin.bin");
        string mapTmp = mapPath + "." + runTag + ".tmp";
        var orderedCabs = cabMap.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            using (var fs = new FileStream(mapTmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write(blocksRoot);
                bw.Write(orderedCabs.Length);
                foreach (var kv in orderedCabs)
                {
                    bw.Write(kv.Key);
                    bw.Write(kv.Value.Path);
                    bw.Write(kv.Value.Offset);
                    var deps = kv.Value.Dependencies;
                    bw.Write(deps.Count);
                    for (int i = 0; i < deps.Count; i++) bw.Write(deps[i]);
                }
            }
            File.Move(mapTmp, mapPath, overwrite: true);
        }
        finally { try { if (File.Exists(mapTmp)) File.Delete(mapTmp); } catch { } }

        Program.Stage = "Genshin write catalog";
        var modelsOut = bestById.Values
            .OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(c => new
            {
                id = c.Id,
                name = FormatDisplayName(c.Id),
                category = "character",
                block = c.Block,
                offset = c.Offset,
                cab = c.Cab,
                pathId = c.PathId,
                hasAnimator = true,
                hasSkinnedMesh = true,
                skinnedCount = c.SkinnedCount,
                boneCount = c.TransformCount,
            })
            .ToArray();

        var doc = new
        {
            game = "genshin",
            formatVersion = 1,
            generatedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            totalBlocks = blkFiles.Count,
            totalCabs = orderedCabs.Length,
            models = modelsOut,
        };
        string catPath = Path.Combine(outDir, "genshin.json");
        string catTmp = catPath + "." + runTag + ".tmp";
        try
        {
            File.WriteAllText(catTmp, JsonConvert.SerializeObject(doc, Formatting.Indented), new UTF8Encoding(false));
            File.Move(catTmp, catPath, overwrite: true);
        }
        finally { try { if (File.Exists(catTmp)) File.Delete(catTmp); } catch { } }

        clock.Stop();
        Console.WriteLine($"[Genshin] Catalog built in {clock.Elapsed.TotalSeconds:F2}s: {modelsOut.Length} playable characters, {orderedCabs.Length:N0} CABs across {blkFiles.Count} blocks ({totalChunks:N0} chunks, {errors} errors)");
    }

    internal static List<string> CollectResourceBlocksPublic(string streaming, string blocksRoot) =>
        CollectResourceBlocks(streaming, blocksRoot);

    internal static void ScanBlkForIcons(
        string blkPath,
        string blocksRoot,
        Game game,
        AssetsManager localAm,
        byte[] needle,
        HashSet<string> neededNames,
        Dictionary<string, List<string>> keyToIds,
        ConcurrentDictionary<string, (bool isFront, byte[] png)> bestIcon)
    {
        using var fs = new FileStream(blkPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        long fileLen = fs.Length;
        Span<byte> prefix = stackalloc byte[28];

        while (fs.Position + 28 <= fileLen)
        {
            if (fs.Read(prefix) < 28) break;
            if (prefix[0] != (byte)'B' || prefix[1] != (byte)'l' || prefix[2] != (byte)'b' || prefix[3] != 3) break;
            uint headerSize = BitConverter.ToUInt32(prefix.Slice(4, 4));
            if (headerSize == 0 || headerSize > (16 << 20) || fs.Position + headerSize > fileLen) break;

            byte[] iv = prefix.Slice(12, 16).ToArray();
            byte[] headerBytes = ArrayPool<byte>.Shared.Rent((int)headerSize);
            try
            {
                fs.ReadExactly(headerBytes, 0, (int)headerSize);
                BlbUtils.Decrypt(iv, headerBytes.AsSpan(0, (int)headerSize));
                ParseBlb3Header(headerBytes, (int)headerSize, out var blocks, out var nodes);
                long dataStart = fs.Position;
                long totalCompressed = 0;
                for (int i = 0; i < blocks.Length; i++) totalCompressed += blocks[i].CompressedSize;
                long nextChunk = dataStart + totalCompressed;
                if (nextChunk > fileLen) break;

                long maxCabNeeded = 0;
                long maxAllNeeded = 0;
                for (int i = 0; i < nodes.Length; i++)
                {
                    long end = (long)nodes[i].Offset + nodes[i].Size;
                    if (end > maxAllNeeded) maxAllNeeded = end;
                    if (!IsResourceNode(nodes[i].Path) && end > maxCabNeeded) maxCabNeeded = end;
                }

                // UI icon bundles are small (< 4MB CAB).
                if (maxCabNeeded > 0 && maxCabNeeded <= (4 << 20))
                {
                    byte[] partialBuf = ArrayPool<byte>.Shared.Rent((int)maxCabNeeded);
                    bool matchedChunk = false;
                    try
                    {
                        int written = DecompressPrefix(fs, iv, blocks, partialBuf, (int)maxCabNeeded);
                        matchedChunk = partialBuf.AsSpan(0, written).IndexOf(needle) >= 0;
                        if (matchedChunk && maxAllNeeded <= (16 << 20))
                        {
                            // Decompress full chunk (including .resS) and load via AssetsManager.LoadFile/LoadFiles on temp bundle chunk.
                            long chunkSize = nextChunk - (dataStart - 28 - headerSize);
                            if (chunkSize > 0 && chunkSize <= (16 << 20))
                            {
                                long chunkStart = dataStart - 28 - headerSize;
                                byte[] rawChunk = ArrayPool<byte>.Shared.Rent((int)chunkSize);
                                string tmpBlk = Path.Combine(Path.GetTempPath(), $"gi_icon_{Guid.NewGuid():N}.blk");
                                try
                                {
                                    fs.Position = chunkStart;
                                    fs.ReadExactly(rawChunk, 0, (int)chunkSize);
                                    using (var tfs = new FileStream(tmpBlk, FileMode.Create, FileAccess.Write, FileShare.None))
                                        tfs.Write(rawChunk, 0, (int)chunkSize);

                                    var chunkAm = new AssetsManager
                                    {
                                        Game = game,
                                        ResolveDependencies = false,
                                        Silent = true,
                                        SpecifyUnityVersion = UnityVersion,
                                    };
                                    try
                                    {
                                        chunkAm.LoadFiles(new[] { tmpBlk }, mergeSplitAssets: false);
                                        foreach (var af in chunkAm.assetsFileList)
                                        {
                                            foreach (var tex in af.Objects.OfType<Texture2D>())
                                            {
                                                string name = tex.m_Name;
                                                if (string.IsNullOrEmpty(name) || !neededNames.Contains(name)) continue;
                                                bool isSide = name.StartsWith("UI_AvatarIcon_Side_", StringComparison.OrdinalIgnoreCase);
                                                string key = isSide ? name.Substring("UI_AvatarIcon_Side_".Length) : name.Substring("UI_AvatarIcon_".Length);
                                                if (!keyToIds.ContainsKey(key)) continue;
                                                if (bestIcon.TryGetValue(key, out var cur) && cur.isFront) continue;

                                                using var pngMs = tex.ConvertToStream(ImageFormat.Png, flip: true);
                                                if (pngMs == null) continue;
                                                byte[] png = pngMs.ToArray();
                                                bestIcon.AddOrUpdate(key, (!isSide, png), (_, prev) => prev.isFront ? prev : (!isSide, png));
                                            }
                                        }
                                    }
                                    finally { chunkAm.Clear(); }
                                }
                                finally
                                {
                                    ArrayPool<byte>.Shared.Return(rawChunk);
                                    try { if (File.Exists(tmpBlk)) File.Delete(tmpBlk); } catch { }
                                }
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(partialBuf);
                    }
                }

                fs.Position = nextChunk;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(headerBytes);
            }
        }
    }

    private static List<string> CollectResourceBlocks(string streaming, string blocksRoot)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string resVer = Path.Combine(streaming, "res_versions_streaming");
        if (File.Exists(resVer))
        {
            foreach (string line in File.ReadLines(resVer))
            {
                if (string.IsNullOrWhiteSpace(line) || !line.Contains(".blk", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var obj = JObject.Parse(line);
                    string remote = (string)obj["remoteName"];
                    if (string.IsNullOrEmpty(remote) || !remote.StartsWith("blocks/", StringComparison.OrdinalIgnoreCase) ||
                        !remote.EndsWith(".blk", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string rel = remote.Substring("blocks/".Length).Replace('/', Path.DirectorySeparatorChar);
                    string full = Path.GetFullPath(Path.Combine(blocksRoot, rel));
                    if (File.Exists(full) && seen.Add(full))
                        files.Add(full);
                }
                catch { }
            }
        }
        if (files.Count == 0)
        {
            foreach (string full in Directory.EnumerateFiles(blocksRoot, "*.blk", SearchOption.AllDirectories))
            {
                if (seen.Add(full)) files.Add(full);
            }
        }
        return files;
    }

    private static int ScanBlkFile(
        string blkPath,
        string blocksRoot,
        Game game,
        AssetsManager localAm,
        ConcurrentDictionary<string, CabEntry> cabMap,
        ConcurrentBag<AvatarCandidate> avatars,
        ConcurrentBag<string> allAvatarNames)
    {
        string relPath = Path.GetRelativePath(blocksRoot, blkPath);
        string blockKey = relPath.Replace('\\', '/');
        int chunks = 0;

        using var fs = new FileStream(blkPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        long fileLen = fs.Length;
        Span<byte> prefix = stackalloc byte[28];

        while (fs.Position + 28 <= fileLen)
        {
            long chunkOffset = fs.Position;
            int read = fs.Read(prefix);
            if (read < 28) break;
            if (prefix[0] != (byte)'B' || prefix[1] != (byte)'l' || prefix[2] != (byte)'b' || prefix[3] != 3)
                break;

            uint headerSize = BitConverter.ToUInt32(prefix.Slice(4, 4));
            if (headerSize == 0 || headerSize > (16 << 20) || fs.Position + headerSize > fileLen)
                break;

            byte[] iv = prefix.Slice(12, 16).ToArray();
            byte[] headerBytes = ArrayPool<byte>.Shared.Rent((int)headerSize);
            try
            {
                fs.ReadExactly(headerBytes, 0, (int)headerSize);
                BlbUtils.Decrypt(iv, headerBytes.AsSpan(0, (int)headerSize));

                ParseBlb3Header(headerBytes, (int)headerSize, out var blocks, out var nodes);
                long dataStart = fs.Position;
                long totalCompressed = 0;
                for (int i = 0; i < blocks.Length; i++) totalCompressed += blocks[i].CompressedSize;
                long nextChunk = dataStart + totalCompressed;
                if (nextChunk > fileLen) break;

                chunks++;

                // Determine maximum uncompressed byte needed to read non-resource CAB SerializedFiles only.
                long maxNeeded = 0;
                bool anyCab = false;
                for (int i = 0; i < nodes.Length; i++)
                {
                    if (IsResourceNode(nodes[i].Path)) continue;
                    anyCab = true;
                    long end = (long)nodes[i].Offset + nodes[i].Size;
                    if (end > maxNeeded) maxNeeded = end;
                }

                if (anyCab && maxNeeded > 0 && maxNeeded <= (64 << 20))
                {
                    byte[] partialBuf = ArrayPool<byte>.Shared.Rent((int)maxNeeded);
                    try
                    {
                        int written = DecompressPrefix(fs, iv, blocks, partialBuf, (int)maxNeeded);
                        for (int i = 0; i < nodes.Length; i++)
                        {
                            var node = nodes[i];
                            if (IsResourceNode(node.Path)) continue;
                            if (node.Offset < 0 || node.Size <= 0 || (long)node.Offset + node.Size > written) continue;
                            string nodeName = Path.GetFileName(node.Path);
                            if (string.IsNullOrEmpty(nodeName)) continue;

                            using var ms = new MemoryStream(partialBuf, node.Offset, node.Size, writable: false);
                            var dummyPath = Path.Combine(Path.GetDirectoryName(blkPath) ?? blocksRoot, nodeName);
                            using var cabReader = new FileReader(dummyPath, ms, leaveOpen: true);
                            if (cabReader.FileType != FileType.AssetsFile) continue;

                            var sf = new SerializedFile(cabReader, localAm);
                            if (sf.IsVersionStripped) sf.SetVersion(UnityVersion);

                            var deps = sf.m_Externals != null && sf.m_Externals.Count > 0
                                ? sf.m_Externals.Select(e => e.fileName).ToList()
                                : new List<string>(0);

                            cabMap.TryAdd(sf.fileName, new CabEntry
                            {
                                Path = relPath,
                                Offset = chunkOffset,
                                Dependencies = deps,
                            });

                            InspectSerializedFileForAvatars(sf, game, blockKey, chunkOffset, avatars, allAvatarNames);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(partialBuf);
                    }
                }

                fs.Position = nextChunk;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(headerBytes);
            }
        }
        return chunks;
    }

    private static bool IsResourceNode(string path) =>
        path.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".resource", StringComparison.OrdinalIgnoreCase);

    private static void ParseBlb3Header(byte[] headerBytes, int headerLen, out BlockInfo[] blocks, out NodeInfo[] nodes)
    {
        using var ms = new MemoryStream(headerBytes, 0, headerLen, writable: false);
        using var reader = new EndianBinaryReader(ms, EndianType.LittleEndian);

        _ = reader.ReadUInt32(); // m_Header.size
        uint lastUncompressedSize = reader.ReadUInt32();
        reader.Position += 4;
        _ = reader.ReadInt32(); // blobOffset
        _ = reader.ReadUInt32(); // blobSize
        var compressionType = (CompressionType)reader.ReadByte();
        byte shift = reader.ReadByte();
        if (shift >= 31) throw new InvalidDataException("Invalid Blb3 uncompressed block shift.");
        uint uncompressedSize = 1u << shift;
        reader.AlignStream();

        int blocksInfoCount = reader.ReadInt32();
        int nodesCount = reader.ReadInt32();
        long blocksInfoOffset = reader.Position + reader.ReadInt64();
        long nodesInfoOffset = reader.Position + reader.ReadInt64();
        _ = reader.ReadInt64(); // flagInfoOffset

        if (blocksInfoCount < 0 || nodesCount < 0 || blocksInfoCount > 65536 || nodesCount > 65536 ||
            blocksInfoOffset < 0 || blocksInfoOffset + (long)blocksInfoCount * 4 > headerLen ||
            nodesInfoOffset < 0 || nodesInfoOffset > headerLen)
            throw new InvalidDataException("Invalid Blb3 header table bounds.");

        reader.Position = blocksInfoOffset;
        var rawComp = new uint[blocksInfoCount];
        for (int i = 0; i < blocksInfoCount; i++) rawComp[i] = reader.ReadUInt32();

        blocks = new BlockInfo[blocksInfoCount];
        for (int i = 0; i < blocksInfoCount; i++)
        {
            if (i > 0 && rawComp[i] < rawComp[i - 1])
                throw new InvalidDataException("Non-monotonic Blb3 compressed block offsets.");
            uint csz = i == 0 ? rawComp[0] : rawComp[i] - rawComp[i - 1];
            uint usz = i == blocksInfoCount - 1 ? lastUncompressedSize : uncompressedSize;
            var comp = i > 0 && csz == usz ? CompressionType.None : compressionType;
            blocks[i] = new BlockInfo(csz, usz, comp);
        }

        reader.Position = nodesInfoOffset;
        nodes = new NodeInfo[nodesCount];
        for (int i = 0; i < nodesCount; i++)
        {
            int off = reader.ReadInt32();
            int sz = reader.ReadInt32();
            long pathOffset = reader.Position + reader.ReadInt64();
            long pos = reader.Position;
            reader.Position = pathOffset;
            string p = reader.ReadStringToNull();
            reader.Position = pos;
            nodes[i] = new NodeInfo(off, sz, p);
        }
    }

    private static int DecompressPrefix(FileStream fs, byte[] iv, BlockInfo[] blocks, byte[] dst, int neededBytes)
    {
        int outPos = 0;
        for (int i = 0; i < blocks.Length && outPos < neededBytes; i++)
        {
            var b = blocks[i];
            int csz = (int)b.CompressedSize;
            int usz = (int)b.UncompressedSize;
            int copyLen = Math.Min(usz, neededBytes - outPos);

            switch (b.Compression)
            {
                case CompressionType.None:
                    {
                        byte[] buf = ArrayPool<byte>.Shared.Rent(usz);
                        try
                        {
                            fs.ReadExactly(buf, 0, usz);
                            BlbUtils.Decrypt(iv, buf.AsSpan(0, usz));
                            Buffer.BlockCopy(buf, 0, dst, outPos, copyLen);
                        }
                        finally { ArrayPool<byte>.Shared.Return(buf); }
                        break;
                    }
                case CompressionType.Oodle:
                    {
                        byte[] cmp = ArrayPool<byte>.Shared.Rent(csz);
                        byte[] dec = ArrayPool<byte>.Shared.Rent(usz);
                        try
                        {
                            fs.ReadExactly(cmp, 0, csz);
                            if (csz > 6) BlbUtils.Decrypt(iv, cmp.AsSpan(0, csz));
                            int decLen = OodleHelper.Decompress(cmp.AsSpan(0, csz), dec.AsSpan(0, usz));
                            if (decLen < copyLen) throw new InvalidDataException("Oodle decompression short read.");
                            Buffer.BlockCopy(dec, 0, dst, outPos, copyLen);
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(cmp);
                            ArrayPool<byte>.Shared.Return(dec);
                        }
                        break;
                    }
                case CompressionType.Lz4:
                case CompressionType.Lz4HC:
                    {
                        byte[] cmp = ArrayPool<byte>.Shared.Rent(csz);
                        byte[] dec = ArrayPool<byte>.Shared.Rent(usz);
                        try
                        {
                            fs.ReadExactly(cmp, 0, csz);
                            BlbUtils.Decrypt(iv, cmp.AsSpan(0, csz));
                            int decLen = LZ4.Instance.Decompress(cmp.AsSpan(0, csz), dec.AsSpan(0, usz));
                            if (decLen < copyLen) throw new InvalidDataException("LZ4 decompression short read.");
                            Buffer.BlockCopy(dec, 0, dst, outPos, copyLen);
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(cmp);
                            ArrayPool<byte>.Shared.Return(dec);
                        }
                        break;
                    }
                case CompressionType.Lzma:
                    {
                        using var tmp = new MemoryStream(usz);
                        SevenZipHelper.StreamDecompress(fs, tmp, b.CompressedSize, b.UncompressedSize);
                        if (tmp.Length < copyLen) throw new InvalidDataException("LZMA decompression short read.");
                        Buffer.BlockCopy(tmp.GetBuffer(), 0, dst, outPos, copyLen);
                        break;
                    }
                default:
                    return outPos;
            }
            outPos += copyLen;
        }
        return outPos;
    }

    private static void InspectSerializedFileForAvatars(
        SerializedFile sf,
        Game game,
        string blockKey,
        long chunkOffset,
        ConcurrentBag<AvatarCandidate> avatars,
        ConcurrentBag<string> allAvatarNames)
    {
        if (sf.m_Objects == null || sf.m_Objects.Count == 0) return;

        int animatorCount = 0;
        int skinnedCount = 0;
        int transformCount = 0;
        for (int i = 0; i < sf.m_Objects.Count; i++)
        {
            int cid = sf.m_Objects[i].classID;
            if (cid == (int)ClassIDType.Animator) animatorCount++;
            else if (cid == (int)ClassIDType.SkinnedMeshRenderer) skinnedCount++;
            else if (cid == (int)ClassIDType.Transform) transformCount++;
        }
        if (animatorCount == 0) return;

        Dictionary<long, ObjectInfo> goByPathId = null;

        for (int i = 0; i < sf.m_Objects.Count; i++)
        {
            var info = sf.m_Objects[i];
            if (info.classID != (int)ClassIDType.Animator) continue;
            try
            {
                var animReader = new ObjectReader(sf.reader, sf, info, game);
                var anim = new Animator(animReader);
                if (anim.m_GameObject == null || anim.m_GameObject.m_FileID != 0 || anim.m_GameObject.m_PathID == 0)
                    continue;

                if (goByPathId == null)
                {
                    goByPathId = new Dictionary<long, ObjectInfo>();
                    for (int k = 0; k < sf.m_Objects.Count; k++)
                        if (sf.m_Objects[k].classID == (int)ClassIDType.GameObject)
                            goByPathId[sf.m_Objects[k].m_PathID] = sf.m_Objects[k];
                }

                if (!goByPathId.TryGetValue(anim.m_GameObject.m_PathID, out var goInfo)) continue;
                var goReader = new ObjectReader(sf.reader, sf, goInfo, game);
                var go = new GameObject(goReader);
                string goName = go.m_Name ?? "";
                if (!goName.StartsWith("Avatar_", StringComparison.OrdinalIgnoreCase)) continue;

                allAvatarNames?.Add($"{goName}\tskin={skinnedCount}\ttr={transformCount}\thier={anim.m_HasTransformHierarchy}\tblk={blockKey}");

                avatars.Add(new AvatarCandidate
                {
                    Id = goName,
                    Name = FormatDisplayName(goName),
                    Block = blockKey,
                    Offset = chunkOffset,
                    Cab = sf.fileName,
                    PathId = info.m_PathID,
                    SkinnedCount = skinnedCount,
                    TransformCount = transformCount,
                    HasTransformHierarchy = anim.m_HasTransformHierarchy,
                });
            }
            catch { }
        }
    }

    internal static bool IsPlayableAvatarId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var m = PlayableBodyRegex.Match(id);
        if (!m.Success) return false;
        string tail = m.Groups[1].Value;
        if (ExcludeNameRegex.IsMatch(tail)) return false;
        return true;
    }

    internal static string FormatDisplayName(string id)
    {
        var m = PlayableBodyRegex.Match(id ?? "");
        if (!m.Success) return id ?? "Model";
        string raw = m.Groups[1].Value;
        string baseKey = raw;
        string costume = "";
        int costIdx = raw.IndexOf("Costume", StringComparison.OrdinalIgnoreCase);
        if (costIdx > 0)
        {
            baseKey = raw.Substring(0, costIdx);
            costume = raw.Substring(costIdx + "Costume".Length);
        }
        string charName = KnownNames.TryGetValue(baseKey, out var mapped) ? mapped : SplitCamel(baseKey);
        if (string.IsNullOrEmpty(costume) || costume.Equals("Default", StringComparison.OrdinalIgnoreCase))
            return charName;
        string cleanCostume = SplitCamel(costume.Replace('_', ' ')).Trim();
        return string.IsNullOrEmpty(cleanCostume) ? charName : $"{charName} ({cleanCostume})";
    }

    private static string SplitCamel(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Regex.Replace(s, @"(?<=[a-z])(?=[A-Z])", " ");
        s = Regex.Replace(s, @"(?<=[A-Za-z])(?=\d)", " ");
        return s.Trim();
    }

    internal static void Extract(string gameDir, string catalogPath, string id, string output)
    {
        var clock = Stopwatch.StartNew();
        if (!IsPlayableAvatarId(id))
            throw new InvalidDataException("Unsupported or chibi Genshin character ID.");
        if (new FileInfo(catalogPath).Length > (16 << 20))
            throw new InvalidDataException("Genshin catalog is oversized.");
        var data = JObject.Parse(File.ReadAllText(catalogPath));
        if ((string)data["game"] != "genshin" || (int)data["formatVersion"] != 1)
            throw new InvalidDataException("Expected a Genshin v1 catalog.");

        var row = data["models"]?.SingleOrDefault(m =>
            string.Equals((string)m["id"], id, StringComparison.Ordinal) &&
            string.Equals((string)m["category"], "character", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Character ID not found in Genshin catalog.");

        string blocksRoot = ResolveBlocksRoot(gameDir);
        string catalogDir = Path.GetDirectoryName(catalogPath) ?? "";
        string mapPath = Path.Combine(catalogDir, "genshin.bin");
        if (!File.Exists(mapPath))
            mapPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Genshin", "genshin.bin"));
        Program.CheckPath(mapPath);
        using (var br = new BinaryReader(File.OpenRead(mapPath), Encoding.UTF8))
        {
            string storedRoot = br.ReadString();
            if (!string.Equals(Path.GetFullPath(storedRoot).TrimEnd('\\', '/'),
                    Path.GetFullPath(blocksRoot).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("genshin.bin was indexed for a different Genshin install; rebuild catalog.");
        }

        string blockRel = ((string)row["block"] ?? "").Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(blockRel) || blockRel.Contains("..", StringComparison.Ordinal) ||
            !blockRel.EndsWith(".blk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid Genshin block reference.");
        string blockFile = Program.CheckPath(Path.GetFullPath(Path.Combine(blocksRoot, blockRel)));
        if (!blockFile.StartsWith(blocksRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Block reference escapes blocks root.");

        string rootCab = (string)row["cab"] ?? "";
        long pathId = (long)row["pathId"];
        long rootOffset = (long?)row["offset"] ?? -1;

        Directory.CreateDirectory(output);
        Environment.CurrentDirectory = output;
        Logger.Flags = LoggerEvent.None;
        var game = GameManager.GetGame("GI") ?? throw new InvalidDataException("Missing AnimeStudio GI profile.");

        Program.Stage = "Genshin dependency map";
        if (!AssetsHelper.LoadCABMap(mapPath))
            throw new InvalidDataException("Failed to load genshin.bin CABMap.");

        ConfigureTypeFlags();

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(rootCab))
            cabs.Add(rootCab);

        Program.Stage = "Genshin character dependencies";
        AssetsHelper.ClearOffsets();
        if (cabs.Count > 0)
        {
            AssetsHelper.AddCABOffsetsFast(files, cabs);
            foreach (var cab in cabs)
            {
                if (AssetsHelper.TryGetCABLocation(cab, out var path, out _))
                    files.Add(Program.CheckPath(Path.GetFullPath(path)));
            }
        }
        if (files.Count == 0)
        {
            if (rootOffset >= 0) AssetsHelper.AddCABOffset(rootCab, blockFile, rootOffset);
            files.Add(blockFile);
        }

        var reader = new AssetsManager { Game = game, ResolveDependencies = false, SpecifyUnityVersion = UnityVersion };
        try
        {
            Program.Stage = "Genshin load character";
            reader.LoadFiles(files.ToArray(), mergeSplitAssets: false);

            var animator = reader.assetsFileList
                .SelectMany(f => f.Objects)
                .OfType<Animator>()
                .FirstOrDefault(a => a.m_PathID == pathId &&
                    string.Equals(a.Name, id, StringComparison.Ordinal) &&
                    a.m_HasTransformHierarchy)
                ?? reader.assetsFileList
                    .SelectMany(f => f.Objects)
                    .OfType<Animator>()
                    .FirstOrDefault(a => string.Equals(a.Name, id, StringComparison.Ordinal) && a.m_HasTransformHierarchy);

            if (animator == null || !animator.m_GameObject.TryGet(out var root))
                throw new InvalidDataException($"Genshin character Animator not found: {id}");

            var entry = new CatalogEntry
            {
                Id = id,
                Name = (string)row["name"] ?? FormatDisplayName(id),
                Category = "character",
                Container = id,
            };
            ModelExtractor.ExportRoot(entry, root, null, output, clock, "genshin");
        }
        finally
        {
            reader.Clear();
            AssetsHelper.ClearOffsets();
        }
    }

    private static void ConfigureTypeFlags()
    {
        TypeFlags.SetTypes(new Dictionary<ClassIDType, (bool, bool)>
        {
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
