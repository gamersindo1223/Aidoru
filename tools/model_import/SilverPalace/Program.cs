// Adapted from SilverPalace/tools/extractor (source SHA-256 prefixes):
// VfsLoader.cs f5a25b91c382795e, YamlConfig.cs d176d348fe5f39fb (Paks subdirectories),
// CatalogBuilder.cs 420dd9a95d3145ac (v1 entry identity), ModelExtractor.cs 354b1eaf189c9605 (assembly).
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using Newtonsoft.Json.Linq;
using OodleDotNet;

namespace Aidoru.Import.SilverPalace;

internal sealed class ImportError(string message) : Exception(message) { }
internal sealed record CatalogEntry(string Id, string Name, string Category, string AssetClass,
    string PackagePath, string ObjectPath, string? GroupKey);

internal static class Program
{
    private sealed record Catalog(int FormatVersion, string Game, CatalogEntry[] Models);
    private const string Usage = "--game-dir <absolute path> --catalog <catalog.json> --extract <exact catalog ID> " +
        "--out <fresh folder> [--keys <configured file> [--settings-extra <file>]] [--usmap <file>] [--oodle <file>] OR " +
        "--build-catalog --game-dir <absolute path> --out <catalog.json> [--keys ...] [--usmap ...] [--oodle ...] OR " +
        "--extract-icons --game-dir <absolute path> --catalog <catalog.json> --out <portraits dir> [--keys ...] [--usmap ...] [--oodle ...]";

    public static int Main(string[] args)
    {
        string stage = "arguments";
        try
        {
            bool buildCatalog = args.Length > 0 && args[0] == "--build-catalog";
            bool extractIcons = args.Length > 0 && args[0] == "--extract-icons";
            var options = Parse((buildCatalog || extractIcons) ? args[1..] : args, buildCatalog, extractIcons);
            var gameDir = options["--game-dir"];
            var output = options["--out"];
            CatalogEntry selected = null!;
            CatalogEntry[] parts = Array.Empty<CatalogEntry>();
            if (!buildCatalog && !extractIcons)
            {
                stage = "catalog selection";
                (selected, parts) = Select(options["--catalog"], options["--extract"]);
            }

            stage = "local reader initialization";
            if (options.TryGetValue("--oodle", out var oodle))
            {
                if (!Path.GetFileName(oodle).Equals(OodleHelper.OodleFileName, StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(oodle).Equals("oo2core_9_win64.dll", StringComparison.OrdinalIgnoreCase))
                    throw new ImportError("Expected an explicit local Oodle library.");
                // The string overload may download a missing library. Use the instance overload only.
                OodleHelper.Initialize(new Oodle(oodle));
            }
            DirectoryInfo[] locations = [new(Path.Combine(gameDir, "SilverPalace/Content/Paks")),
                new(Path.Combine(gameDir, "SilverPalace/Saved/PersistentDownloadDir/Paks"))];
            var paks = locations.Where(d => d.Exists).ToArray();
            if (paks.Length == 0) paks = [new DirectoryInfo(gameDir)];
            using var provider = new DefaultFileProvider(paks[0], paks[1..], SearchOption.AllDirectories,
                new VersionContainer(EGame.GAME_SilverPalace), StringComparer.OrdinalIgnoreCase) { ReadShaderMaps = false };
            if (options.TryGetValue("--usmap", out var usmap))
                provider.MappingsContainer = new FileUsmapTypeMappingsProvider(usmap);

            stage = "mounting local data";
            provider.Initialize();
            if (options.TryGetValue("--keys", out var settings))
            {
                var configured = ReadSettings(settings);
                if (options.TryGetValue("--settings-extra", out var extra))
                    foreach (var (id, value) in ReadSettings(extra)) configured[id] = value;
                provider.SubmitKeys(configured);
            }
            else provider.Mount();

            if (buildCatalog)
            {
                stage = "building catalog";
                BuildCatalog(provider, output);
                return 0;
            }

            if (extractIcons)
            {
                stage = "extracting native icons";
                ExtractIcons(provider, options["--catalog"], output);
                return 0;
            }

            var meshes = new USkeletalMesh[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                stage = $"locating {part.Name}";
                var packageName = $"{part.PackagePath}/{part.Name}";
                if (!provider.TryGetGameFile(packageName, out var file))
                    throw new ImportError($"{part.Name} absent at exact package path. " +
                        $"Mounted={provider.MountedVfs.Count}, unloaded={provider.UnloadedVfs.Count}, files={provider.Files.Count}. " +
                        "Check the matching install and explicit reader files.");

                stage = $"reading package data for {part.Name}";
                var package = provider.LoadPackage(file);
                if (package.Name != packageName) throw new ImportError($"Package identity mismatch for {part.Name}.");
                stage = $"reading export and dependencies for {part.Name}";
                var mesh = package.GetExportOrNull<USkeletalMesh>(part.Name);
                if (mesh == null || mesh.GetPathName() != part.ObjectPath)
                    throw new ImportError($"Exact skeletal export missing or mismatched for {part.Name}.");
                meshes[i] = mesh;
            }

            stage = "writing model package";
            CheckOutput(output, gameDir);
            ModelExtractor.Extract(provider, selected, meshes, output);
            return 0;
        }
        catch (ImportError error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error)
        {
            // Reader exceptions may contain private configuration values.
            Console.Error.WriteLine($"Silver Palace import failed during {stage} ({error.GetType().Name}).");
            return 1;
        }
    }

    private static Dictionary<string, string> Parse(string[] args, bool buildCatalog, bool extractIcons)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            var flag = args[i];
            if (flag is not ("--game-dir" or "--catalog" or "--extract" or "--out" or "--keys" or "--settings-extra" or "--usmap" or "--oodle") ||
                i + 1 == args.Length || options.ContainsKey(flag)) throw new ImportError(Usage);
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                throw new ImportError(Usage);
            if (flag != "--extract")
            {
                if (flag == "--game-dir" && !Path.IsPathFullyQualified(value)) throw new ImportError(Usage);
                value = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
                if (value.StartsWith(@"\\", StringComparison.Ordinal) || value[Path.GetPathRoot(value)!.Length..].Contains(":"))
                    throw new ImportError($"Expected a local path for {flag}.");
                if (flag == "--game-dir" ? !Directory.Exists(value) : flag != "--out" && !File.Exists(value))
                    throw new ImportError($"Missing input for {flag}.");
            }
            options.Add(flag, value);
        }
        if (!options.ContainsKey("--game-dir") || !options.ContainsKey("--out") ||
            (extractIcons && !options.ContainsKey("--catalog")) ||
            (!buildCatalog && !extractIcons && (!options.ContainsKey("--catalog") || !options.ContainsKey("--extract"))))
            throw new ImportError(Usage);
        if (options.ContainsKey("--settings-extra") && !options.ContainsKey("--keys")) throw new ImportError(Usage);
        if (!buildCatalog && !extractIcons) CheckOutput(options["--out"], options["--game-dir"]);
        return options;
    }

    private static string HashCatalogId(string id)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id));
        return Convert.ToHexString(hash.AsSpan(0, 12));
    }

    private static void ExtractIcons(DefaultFileProvider provider, string catalogPath, string outDir)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outDir);

        using var input = File.OpenRead(catalogPath);
        var catalog = JsonSerializer.Deserialize<Catalog>(input, new JsonSerializerOptions { AllowDuplicateProperties = false });
        if (catalog?.Models == null || catalog.Models.Length == 0) return;

        // 1. Parse heroName -> icon_character_head_<id> from c_characterclienttable.data (protobuf binary).
        var heroToIcon = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var clientTableFile = provider.Files.Values.FirstOrDefault(f =>
            f.Path.EndsWith("TableData/Binary/Client/c_characterclienttable.data", StringComparison.OrdinalIgnoreCase));
        if (clientTableFile != null)
        {
            byte[] raw = clientTableFile.Read();
            string latin = Encoding.Latin1.GetString(raw);
            // Field 5 (HeadIcon): icon_character_head_<id>, field 6 (Bust): T_Character_Bust_<id>, field 7 (NameIcon): <HeroName>
            foreach (Match m in Regex.Matches(latin, @"icon_character_head_(\d+)\x32.T_Character_Bust_\1\x3A(.)([A-Za-z][A-Za-z0-9_]{1,32})"))
            {
                string idNum = m.Groups[1].Value;
                int nameLen = (byte)m.Groups[2].Value[0];
                string rawName = m.Groups[3].Value;
                string heroName = nameLen > 0 && nameLen <= rawName.Length ? rawName[..nameLen] : rawName;
                string iconKey = "icon_character_head_" + idNum;
                if (!heroToIcon.ContainsKey(heroName))
                    heroToIcon[heroName] = iconKey;
            }
        }
        if (heroToIcon.Count == 0)
        {
            Console.WriteLine("[SilverPalace] Could not parse hero head icons from c_characterclienttable.data.");
            return;
        }

        // 2. Index CharacterHead UTexture2D assets in mounted paks.
        var iconVfs = new Dictionary<string, CUE4Parse.FileProvider.Objects.GameFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in provider.Files)
        {
            string p = kv.Value.Path.Replace('\\', '/');
            if (!p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
            if (p.IndexOf("/UI/Common/Atlas/Icon/Character/CharacterHead/", StringComparison.OrdinalIgnoreCase) < 0) continue;
            string stem = Path.GetFileNameWithoutExtension(p);
            iconVfs.TryAdd(stem, kv.Value);
        }

        var exportOpts = new ExportOptions(
            naniteMeshFormat: ENaniteMeshFormat.NoNanite,
            meshQuality: EMeshQuality.Highest,
            textureFormat: ETextureFormat.Png,
            exportHdrTexturesAsHdr: false,
            exportMorphTargets: false,
            pngCompressionLevel: 3);

        var pngCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        int written = 0, skipped = 0;

        foreach (var entry in catalog.Models)
        {
            if (!CharacterPart(entry)) continue;
            if (entry.Name.IndexOf("_Body", StringComparison.OrdinalIgnoreCase) < 0) continue;
            string dest = Path.Combine(outDir, HashCatalogId(entry.Id) + ".png");
            if (File.Exists(dest)) { skipped++; continue; }

            var hm = Regex.Match(entry.PackagePath ?? "", @"/Hero/([^/]+)/", RegexOptions.IgnoreCase);
            if (!hm.Success) continue;
            string heroFolder = hm.Groups[1].Value;

            if (!heroToIcon.TryGetValue(heroFolder, out var iconKey))
            {
                string? pref = heroToIcon.Keys
                    .Where(k => k.Length >= 3 && heroFolder.StartsWith(k, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(k => k.Length)
                    .FirstOrDefault();
                if (pref == null) continue;
                iconKey = heroToIcon[pref];
            }

            if (!iconVfs.TryGetValue(iconKey, out var gf)) continue;
            try
            {
                if (!pngCache.TryGetValue(iconKey, out var png))
                {
                    var pkg = provider.LoadPackage(gf);
                    var tex = pkg.GetExports().OfType<UTexture2D>().FirstOrDefault();
                    var decoded = tex?.Decode(exportOpts);
                    if (decoded == null) continue;
                    png = decoded.Encode(exportOpts, out _);
                    pngCache[iconKey] = png;
                }
                string tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tmp, png);
                File.Move(tmp, dest, overwrite: true);
                written++;
            }
            catch { }
        }

        Console.WriteLine($"[SilverPalace] Native icons extracted in {sw.Elapsed.TotalSeconds:F1}s: {written} new, {skipped} existing ({iconVfs.Count} source icons)");
    }

    private static void BuildCatalog(DefaultFileProvider provider, string outPath)
    {
        var models = new List<CatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string marker = "/ArtRes/CharRes/Hero/";
        foreach (var kv in provider.Files)
        {
            var path = kv.Value.Path.Replace('\\', '/');
            int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0 || !path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
            var name = Path.GetFileNameWithoutExtension(path);
            if (!name.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("LOD", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Shadow", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Physics", StringComparison.OrdinalIgnoreCase))
                continue;
            var relWithName = path[(idx + 1)..^".uasset".Length];
            var relDir = Path.GetDirectoryName(relWithName)?.Replace('\\', '/') ?? "";
            if (string.IsNullOrEmpty(relDir)) continue;
            var packagePath = "/Game/" + relDir;
            var fullPkgName = $"{packagePath}/{name}";
            try
            {
                var pkg = provider.LoadPackage(kv.Value);
                var mesh = pkg.GetExportOrNull<USkeletalMesh>(name);
                if (mesh == null) continue;
                var cid = $"{relDir}/{name}".Replace("/", "_").ToLowerInvariant();
                if (!seen.Add(cid)) continue;
                models.Add(new CatalogEntry(cid, name, "character", "SkeletalMesh", packagePath, $"{fullPkgName}.{name}", packagePath));
            }
            catch { }
        }
        var dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var doc = new { FormatVersion = 1, Game = "silverpalace", TotalModels = models.Count, Models = models };
        var tmp = outPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
        File.Move(tmp, outPath, overwrite: true);
        Console.WriteLine($"[SilverPalace] Catalog built: {models.Count} character parts");
    }

    private static void CheckOutput(string output, string gameDir)
    {
        if (Path.Exists(output)) throw new ImportError("--out must be a new directory.");
        for (var dir = new DirectoryInfo(output); dir != null; dir = dir.Parent)
            if (dir.FullName.Equals(gameDir, StringComparison.OrdinalIgnoreCase) || dir.LinkTarget != null)
                throw new ImportError("--out must be outside the game directory and not traverse links.");
    }

    private static (CatalogEntry Selected, CatalogEntry[] Parts) Select(string path, string id)
    {
        using var input = File.OpenRead(path);
        var catalog = JsonSerializer.Deserialize<Catalog>(input, new JsonSerializerOptions { AllowDuplicateProperties = false });
        if (catalog is not { FormatVersion: 1, Game: "silverpalace", Models: not null })
            throw new ImportError("Expected a Silver Palace v1 catalog.");
        var matches = catalog.Models.Where(m => m.Id == id).ToArray();
        if (matches.Length != 1 || !CharacterPart(matches[0]))
            throw new ImportError("Expected one exact character SkeletalMesh catalog ID.");
        var selected = matches[0];
        CatalogEntry[] parts = string.IsNullOrEmpty(selected.GroupKey) ? [selected] : catalog.Models
            .Where(m => string.Equals(m.GroupKey, selected.GroupKey, StringComparison.OrdinalIgnoreCase) && CharacterPart(m))
            .ToArray();

        // Validate the original package-derived ID as well as every loaded export. No name/path fallback.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (!part.PackagePath.StartsWith("/Game/", StringComparison.Ordinal) ||
                part.PackagePath.Contains("//") || !part.PackagePath.All(c => char.IsLetterOrDigit(c) || "_-/".Contains(c)) ||
                !part.Name.All(c => char.IsLetterOrDigit(c) || "_-".Contains(c)) ||
                (!string.IsNullOrEmpty(part.GroupKey) && part.GroupKey != part.PackagePath) ||
                part.ObjectPath != $"{part.PackagePath}/{part.Name}.{part.Name}" ||
                part.Id != $"{part.PackagePath[6..]}/{part.Name}".Replace("/", "_").ToLowerInvariant() || !seen.Add(part.Id))
                throw new ImportError("Inconsistent or duplicate character part in catalog.");
        }
        if (!seen.Contains(id)) throw new ImportError("Selected part missing from assembly.");
        return (selected, parts);
    }

    private static bool CharacterPart(CatalogEntry m) =>
        m is { Category: "character", AssetClass: "SkeletalMesh", Name.Length: > 0 } &&
        !m.Name.Contains("LOD", StringComparison.OrdinalIgnoreCase) &&
        !m.Name.Contains("Shadow", StringComparison.OrdinalIgnoreCase) &&
        !m.Name.Contains("Physics", StringComparison.OrdinalIgnoreCase);

    // VfsLoader.ParseKeysFile layouts. Read only the explicitly supplied files.
    private static Dictionary<FGuid, FAesKey> ReadSettings(string path)
    {
        var root = JToken.Parse(File.ReadAllText(path), new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        var keys = new Dictionary<FGuid, FAesKey>();
        string? main = null;
        JToken? entries = root;
        if (root is JObject obj)
        {
            main = obj.GetValue("mainKey", StringComparison.OrdinalIgnoreCase)?.Value<string>();
            entries = obj.GetValue("dynamicKeys", StringComparison.OrdinalIgnoreCase);
        }
        else if (root is JArray pair && pair.Count == 2 && pair[0].Type == JTokenType.String)
        {
            main = pair[0].Value<string>();
            entries = pair[1];
        }
        if (!string.IsNullOrWhiteSpace(main)) keys[default] = new FAesKey(main.Trim());
        if (entries is JArray dynamicEntries)
        {
            foreach (JObject item in dynamicEntries)
            {
                var guid = item.GetValue("guid", StringComparison.OrdinalIgnoreCase)?.Value<string>()?.Trim().Replace("-", "");
                var value = item.GetValue("key", StringComparison.OrdinalIgnoreCase)?.Value<string>();
                if (guid == null || !Guid.TryParseExact(guid, "N", out _) || string.IsNullOrWhiteSpace(value))
                    throw new ImportError("Invalid reader configuration.");
                keys[new FGuid(guid)] = new FAesKey(value.Trim());
            }
        }
        else if (entries != null && entries.Type != JTokenType.Null) throw new ImportError("Invalid reader configuration.");
        if (keys.Count == 0) throw new ImportError("Empty reader configuration.");
        return keys;
    }
}
