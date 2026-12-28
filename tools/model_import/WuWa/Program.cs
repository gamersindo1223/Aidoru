// Adapted from WutheringWaves/tools/extractor/{Program,PakProviderFactory,CatalogBuilder}.cs
// . Only explicitly supplied local inputs.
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
using OodleDotNet;
using Aidoru.Import.WuWa;

const string Usage = "--game-dir <dir> --catalog <catalog.json> --extract <exact character ID> --out <new directory> [--keys <file>] [--usmap <file>] [--oodle <file>] OR --build-catalog --game-dir <dir> --out <catalog.json> [...] OR --extract-icons --game-dir <dir> --catalog <catalog.json> --out <portraits dir> [...]";
var error = Usage;
try
{
    bool buildCatalog = args.Length > 0 && args[0] == "--build-catalog";
    bool extractIcons = args.Length > 0 && args[0] == "--extract-icons";
    int startIdx = (buildCatalog || extractIcons) ? 1 : 0;
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = startIdx; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
            args[i] is not ("--game-dir" or "--catalog" or "--extract" or "--out" or "--keys" or "--usmap" or "--oodle") ||
            !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException();
    }
    var output = LocalPath(options["--out"]);
    var game = new DirectoryInfo(LocalPath(options["--game-dir"]));

    error = "Expected a local game root with Client/Content/Paks or a Paks directory.";
    var paks = game.EnumerateFiles("*.pak").Any() ? game : new DirectoryInfo(Path.Combine(game.FullName, "Client", "Content", "Paks"));
    if (!paks.EnumerateFiles("*.pak").Any()) throw new DirectoryNotFoundException();
    var hd = new DirectoryInfo(Path.Combine(paks.Parent!.FullName, "HD"));
    DirectoryInfo[] extras = hd.Exists && !hd.FullName.Equals(paks.FullName, StringComparison.OrdinalIgnoreCase) ? [hd] : [];

    error = "Invalid local reader configuration. Check --oodle, --usmap and --keys files.";
    if (options.TryGetValue("--oodle", out var oodle))
        OodleHelper.Initialize(new Oodle(LocalFile(oodle)));
    using var provider = new DefaultFileProvider(paks, extras, SearchOption.TopDirectoryOnly,
        new VersionContainer(EGame.GAME_WutheringWaves), StringComparer.OrdinalIgnoreCase) { ReadShaderMaps = false };
    if (options.TryGetValue("--usmap", out var mapping))
        provider.MappingsContainer = new FileUsmapTypeMappingsProvider(LocalFile(mapping));
    var keys = options.TryGetValue("--keys", out var config) ? ReadConfig(LocalFile(config)) : null;

    error = "Could not mount the game packages. Check game build and local reader configuration.";
    provider.Initialize();
    provider.Mount();
    if (keys != null) provider.SubmitKeys(keys);

    if (buildCatalog)
    {
        error = "Catalog build failed.";
        BuildCatalog(provider, output);
        return 0;
    }

    if (extractIcons)
    {
        error = "Icon extraction failed.";
        ExtractIcons(provider, LocalPath(options["--catalog"]), output);
        return 0;
    }

    var id = options["--extract"];
    var catalog = LocalPath(options["--catalog"]);

    error = "Expected exactly one matching character SkeletalMesh ID in the WuWa v1 catalog.";
    var (name, package, vfs) = SelectCharacter(catalog, id);

    error = "--out must be new, outside the game files and not redirected by links.";
    if (Path.Exists(output)) throw new IOException();
    for (var dir = new DirectoryInfo(output); dir != null; dir = dir.Parent)
    {
        if (dir.LinkTarget != null || dir.FullName.Equals(Path.TrimEndingDirectorySeparator(game.FullName), StringComparison.OrdinalIgnoreCase) ||
            extras.Any(d => d.FullName.Equals(dir.FullName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException();
    }

    if (!provider.Files.TryGetValue(vfs, out var file) || file.Path != vfs) throw new FileNotFoundException();

    error = "Expected one named SkeletalMesh export matching the catalog.";
    var mesh = provider.LoadPackage(file).GetExports().OfType<USkeletalMesh>().Single(m => m.Name == name);
    error = "Character export failed. Check local dependencies, asset data and output permissions.";
    ModelExporter.ExtractModel(provider, mesh, id, package, vfs, output);
    Console.WriteLine($"Extracted {id}");
    return 0;
}
catch (Exception ex)
{
    // Reader and JSON exceptions can contain configuration values. Never echo their messages.
    Console.Error.WriteLine($"{error} ({ex.GetType().Name})");
    return 1;
}

static string LocalPath(string value)
{
    var path = Path.GetFullPath(value);
    if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException();
    return path;
}

static string LocalFile(string value)
{
    var path = LocalPath(value);
    return File.Exists(path) ? path : throw new FileNotFoundException();
}

static JsonDocument ReadJson(string path) => JsonDocument.Parse(File.ReadAllText(path),
    new JsonDocumentOptions { AllowDuplicateProperties = false });

static (string Name, string Package, string Vfs) SelectCharacter(string path, string id)
{
    using var doc = ReadJson(path);
    var root = doc.RootElement;
    if (root.GetProperty("game").GetString() != "wutheringwaves" || root.GetProperty("formatVersion").GetInt32() != 1)
        throw new InvalidDataException();
    var entry = root.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("id").GetString() == id);
    var name = entry.GetProperty("name").GetString();
    var package = entry.GetProperty("packagePath").GetString();
    var vfs = entry.GetProperty("vfsPath").GetString();
    // CatalogBuilder.MakeId and VfsPathToGamePath: character IDs are the /Game/ suffix with separators flattened.
    if (entry.GetProperty("category").GetString() != "character" || entry.GetProperty("assetClass").GetString() != "SkeletalMesh" ||
        string.IsNullOrEmpty(name) || package == null || !package.StartsWith("/Game/Aki/Character/Role/", StringComparison.Ordinal) ||
        package.Contains("//") || package[6..].Any(c => !char.IsAsciiLetterOrDigit(c) && !"_-/".Contains(c)) ||
        id != package[6..].Replace("/", "_") || name != Path.GetFileName(package) ||
        entry.GetProperty("objectPath").GetString() != $"{package}.{name}" || vfs != $"Client/Content/{package[6..]}.uasset")
        throw new InvalidDataException();
    return (name, package, vfs);
}

static Dictionary<FGuid, FAesKey> ReadConfig(string path)
{
    using var doc = ReadJson(path);
    var root = doc.RootElement;
    var configured = new Dictionary<FGuid, FAesKey>();
    if (root.TryGetProperty("mainKey", out var main) && !string.IsNullOrWhiteSpace(main.GetString()))
        configured.Add(new FGuid(0u), new FAesKey(main.GetString()!.Trim()));
    if (root.TryGetProperty("dynamicKeys", out var entries))
    {
        foreach (var entry in entries.EnumerateArray())
        {
            var guid = Guid.Parse(entry.GetProperty("guid").GetString()!).ToString("N");
            configured.Add(new FGuid(guid), new FAesKey(entry.GetProperty("key").GetString()!.Trim()));
        }
    }
    return configured.Count > 0 ? configured : throw new InvalidDataException();
}

static void BuildCatalog(DefaultFileProvider provider, string outPath)
{
    var models = new List<object>();
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    const string prefix = "Client/Content/Aki/Character/Role/";
    foreach (var kv in provider.Files)
    {
        var vfs = kv.Value.Path;
        if (!vfs.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !vfs.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) ||
            !vfs.Contains("/Model/", StringComparison.OrdinalIgnoreCase))
            continue;
        var stem = Path.GetFileNameWithoutExtension(vfs);
        if (string.IsNullOrEmpty(stem) || stem.Contains("Skeleton", StringComparison.OrdinalIgnoreCase) ||
            stem.Contains("Physics", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("MI_", StringComparison.OrdinalIgnoreCase) ||
            stem.StartsWith("T_", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("ABP_", StringComparison.OrdinalIgnoreCase))
            continue;
        try
        {
            var pkg = provider.LoadPackage(kv.Value);
            var skel = pkg.GetExports().OfType<USkeletalMesh>().FirstOrDefault(m => m.Name == stem);
            if (skel == null) continue;
            var rel = vfs["Client/Content/".Length..^".uasset".Length];
            var packagePath = "/Game/" + rel;
            var cid = rel.Replace("/", "_");
            if (!seen.Add(cid)) continue;
            models.Add(new
            {
                id = cid,
                name = stem,
                category = "character",
                assetClass = "SkeletalMesh",
                objectPath = $"{packagePath}.{stem}",
                packagePath,
                vfsPath = vfs,
            });
        }
        catch { }
    }
    var dir = Path.GetDirectoryName(outPath);
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    var doc = new { formatVersion = 1, game = "wutheringwaves", totalModels = models.Count, models };
    var tmp = outPath + ".tmp";
    File.WriteAllText(tmp, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
    File.Move(tmp, outPath, overwrite: true);
    Console.WriteLine($"[WuWa] Catalog built: {models.Count} characters");
}

static string HashCatalogId(string id)
{
    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id));
    return Convert.ToHexString(hash.AsSpan(0, 12));
}

static void ExtractIcons(DefaultFileProvider provider, string catalogPath, string outDir)
{
    Directory.CreateDirectory(outDir);
    if (!provider.TrySaveAsset("Client/Content/Aki/ConfigDB/db_role.db", out var dbBytes))
    {
        Console.Error.WriteLine("[WuWa] db_role.db not found in mounted packages.");
        return;
    }

    var text = Encoding.Latin1.GetString(dbBytes);
    var roleMatches = Regex.Matches(text, @"/Game/Aki/Character/Role/[^/]+/([^/]+)/([^/]+)/");
    var iconMatches = Regex.Matches(text, @"/Game/Aki/UI/UIResources/Common/Image/IconRoleHeadCircle256/(T_IconRoleHeadCircle256_[A-Za-z0-9_]+_UI)");

    var mdToIcon = new Dictionary<string, (string Icon, int Dist)>(StringComparer.OrdinalIgnoreCase);
    var codeToIcon = new Dictionary<string, (string Icon, int Dist)>(StringComparer.OrdinalIgnoreCase);
    foreach (Match im in iconMatches)
    {
        Match? best = null;
        int bestDist = 2500;
        foreach (Match rm in roleMatches)
        {
            int d = Math.Abs(rm.Index - im.Index);
            if (d < bestDist) { bestDist = d; best = rm; }
        }
        if (best == null) continue;
        string code = best.Groups[1].Value;
        string md = best.Groups[2].Value;
        string icon = im.Groups[1].Value;
        if (!mdToIcon.TryGetValue(md, out var prevMd) || bestDist < prevMd.Dist)
            mdToIcon[md] = (icon, bestDist);
        if (!codeToIcon.TryGetValue(code, out var prevCode) || bestDist < prevCode.Dist)
            codeToIcon[code] = (icon, bestDist);
    }

    // Index available IconRoleHeadCircle256 uassets
    var iconVfs = new Dictionary<string, CUE4Parse.FileProvider.Objects.GameFile>(StringComparer.OrdinalIgnoreCase);
    foreach (var kv in provider.Files)
    {
        if (kv.Value.Path.Contains("/IconRoleHeadCircle256/", StringComparison.OrdinalIgnoreCase) &&
            kv.Value.Path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
        {
            iconVfs[Path.GetFileNameWithoutExtension(kv.Value.Path)] = kv.Value;
        }
    }

    var exportOpts = new ExportOptions(
        naniteMeshFormat: ENaniteMeshFormat.NoNanite,
        meshQuality: EMeshQuality.Highest,
        textureFormat: ETextureFormat.Png,
        exportHdrTexturesAsHdr: false,
        exportMorphTargets: false);

    using var doc = ReadJson(catalogPath);
    var pngCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    int written = 0, skipped = 0;

    foreach (var entry in doc.RootElement.GetProperty("models").EnumerateArray())
    {
        if (entry.GetProperty("category").GetString() != "character") continue;
        var id = entry.GetProperty("id").GetString();
        var pkgPath = entry.GetProperty("packagePath").GetString();
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(pkgPath)) continue;

        string dest = Path.Combine(outDir, HashCatalogId(id) + ".png");
        if (File.Exists(dest)) { skipped++; continue; }

        // /Game/Aki/Character/Role/<Body>/<Code>/<Md>/Model/<Stem>
        var m = Regex.Match(pkgPath, @"/Game/Aki/Character/Role/[^/]+/([^/]+)/([^/]+)/", RegexOptions.IgnoreCase);
        if (!m.Success) continue;
        string code = m.Groups[1].Value;
        string md = m.Groups[2].Value;

        string? iconName = null;
        if (mdToIcon.TryGetValue(md, out var byMd)) iconName = byMd.Icon;
        else if (codeToIcon.TryGetValue(code, out var byCode)) iconName = byCode.Icon;
        else
        {
            // Prefix fallback for alternate forms like AimisiGD -> Aimisi, XinyuehuShen -> Xinyuehu
            var pref = codeToIcon.Keys.Where(k => k.Length >= 4 && code.StartsWith(k, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(k => k.Length).FirstOrDefault();
            if (pref != null) iconName = codeToIcon[pref].Icon;
        }
        if (iconName == null || !iconVfs.TryGetValue(iconName, out var gf)) continue;

        try
        {
            if (!pngCache.TryGetValue(iconName, out var png))
            {
                var pkg = provider.LoadPackage(gf);
                var tex = pkg.GetExports().OfType<UTexture2D>().FirstOrDefault();
                var decoded = tex?.Decode(exportOpts);
                if (decoded == null) continue;
                png = decoded.Encode(exportOpts, out _);
                pngCache[iconName] = png;
            }
            File.WriteAllBytes(dest, png);
            written++;
        }
        catch { }
    }
    Console.WriteLine($"[WuWa] Native icons extracted: {written} new, {skipped} existing ({iconVfs.Count} source icons)");
}
