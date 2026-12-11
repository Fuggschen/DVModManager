using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DVModManager.Helpers;
using DVModManager.Models;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

/// <summary>
/// Downloads, validates and caches the Unity Mod Manager loader package.
/// </summary>
/// <remarks>
/// Nothing from the package is ever executed: the manifest is checked
/// structurally and <c>UnityModManager.dll</c> is inspected via
/// System.Reflection.Metadata (assembly identity only). Validation rejects
/// UMM's patch-only update zips (they lack the loader DLL) so a fresh install
/// can never end up half-populated.
/// </remarks>
public class UmmPayloadService : IUmmPayloadService
{
    /// <summary>Files UMM itself installs, relative to the loader folder. Missing any = not a full package.</summary>
    public static readonly IReadOnlyList<string> RequiredFiles =
    [
        "UnityModManager.dll",
        "0Harmony.dll",
        "dnlib.dll",
        "System.Xml.dll",
        Path.Combine("Harmony", "2.2", "0Harmony.dll"),
        Path.Combine("Harmony", "1.2", "0Harmony12.dll"),
        Path.Combine("Harmony", "1.2", "0Harmony-1.2.dll")
    ];

    /// <summary>
    /// UMM's XML documentation. Installed when the package has it; UMM's NuGet
    /// packages before 0.33 do not, and the loader runs without it.
    /// </summary>
    public const string LoaderDocFile = "UnityModManager.xml";

    /// <summary>Known extra files worth extracting when present.</summary>
    public static readonly IReadOnlyList<string> OptionalFiles =
    [
        LoaderDocFile,
        "winhttp_x64.dll",
        "winhttp_x86.dll",
        "UnityModManagerConfig.xml"
    ];

    /// <summary>Files copied into the game's loader folder.</summary>
    public static readonly IReadOnlyList<string> LibraryFiles = [.. RequiredFiles, LoaderDocFile];

    private const string LoaderAssemblyName = "UnityModManager";
    private const string ManagerConfigFileName = "UnityModManagerConfig.xml";

    private readonly IUmmReleaseFeedService _feed;
    private readonly ISettingsService _settings;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<UmmPayloadService> _logger;

    public UmmPayloadService(IUmmReleaseFeedService feed, ISettingsService settings,
        IHttpClientFactory httpFactory, ILogger<UmmPayloadService> logger)
    {
        _feed = feed;
        _settings = settings;
        _httpFactory = httpFactory;
        _logger = logger;
    }

    private string CacheRoot => Path.Combine(_settings.Settings.DownloadsPath, "umm");

    public async Task<UmmPayloadInfo?> GetPayloadAsync(string? version = null,
        UmmSource source = UmmSource.Official, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (version != null)
        {
            var cachedPayload = TryLoadCached(version, source);
            if (cachedPayload != null) return cachedPayload;
        }

        var candidates = (await _feed.GetCandidatesAsync(source, ct))
            .Where(c => version == null || SameVersion(c.Version, version))
            .ToList();

        foreach (var candidate in candidates)
        {
            var payload = TryLoadCached(candidate.Version, source);
            if (payload != null) return payload;

            try
            {
                var zipPath = source == UmmSource.Alternative
                    ? await AssembleFromNuGetAsync(candidate.Version, progress, ct)
                    : await DownloadAsync(candidate, progress, ct);
                try
                {
                    payload = ValidateAndExtract(zipPath, candidate.Version, source);
                    if (payload != null) return payload;
                    _logger.LogWarning(
                        "UMM package {Version} from {Url} failed validation — trying next candidate",
                        candidate.Version, candidate.DownloadUrl);
                }
                finally
                {
                    try { File.Delete(zipPath); } catch { /* best-effort cleanup */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch UMM {Version} from {Url}",
                    candidate.Version, candidate.DownloadUrl);
            }
        }

        // A chosen version is never swapped for another one.
        if (version != null)
        {
            _logger.LogWarning("UMM {Version} is neither in the feeds nor cached", version);
            return null;
        }

        // Offline / broken feeds: fall back to any cached payload so installs
        // stay possible without network.
        var fallback = FindNewestCachedPayload(source);
        if (fallback != null)
        {
            _logger.LogWarning("All UMM feeds failed — falling back to cached payload {Version}", fallback.Version);
            return fallback;
        }
        return null;
    }

    public UmmPayloadInfo? ImportFromZip(string zipPath)
    {
        if (!File.Exists(zipPath))
        {
            _logger.LogWarning("UMM package {Path} does not exist", zipPath);
            return null;
        }
        return ValidateAndExtract(zipPath, feedVersion: null, UmmSource.Official);
    }

    public UmmPackageCheck CheckPackage(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            return CheckArchive(archive, out _);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UMM package {Path} could not be read", zipPath);
            return new UmmPackageCheck(UmmPackageProblem.Unreadable, null, []);
        }
    }

    private static bool SameVersion(string a, string b) =>
        UmmReleaseFeedService.ParseVersionOrNull(a) is { } va && va == UmmReleaseFeedService.ParseVersionOrNull(b);

    //  Cache

    // Packages assembled from NuGet are kept apart from UMM's own, so choosing
    // one source never installs a package that came from the other.
    private string GetPayloadRoot(UmmSource source) =>
        Path.Combine(CacheRoot, source == UmmSource.Alternative ? "payload-nuget" : "payload");

    private string GetPayloadDirectory(string version, UmmSource source) =>
        Path.Combine(GetPayloadRoot(source), SanitizeVersion(version));

    private UmmPayloadInfo? TryLoadCached(string version, UmmSource source)
    {
        var dir = GetPayloadDirectory(version, source);
        if (!Directory.Exists(dir)) return null;

        // Older builds named the folder after the feed label, which can differ
        // from the package. Only a folder whose DLL matches counts.
        var actual = ReadCachedVersion(dir);
        if (actual == null) return null;
        if (!SameVersion(actual, version))
        {
            _logger.LogWarning("Cached UMM folder {Folder} holds {Actual}, ignoring it", dir, actual);
            return null;
        }
        return DescribePayload(dir, actual);
    }

    private UmmPayloadInfo? FindNewestCachedPayload(UmmSource source)
    {
        var payloadRoot = GetPayloadRoot(source);
        if (!Directory.Exists(payloadRoot)) return null;

        UmmPayloadInfo? best = null;
        Version? bestVersion = null;
        foreach (var dir in Directory.GetDirectories(payloadRoot))
        {
            var version = ReadCachedVersion(dir);
            var parsed = UmmReleaseFeedService.ParseVersionOrNull(version);
            if (version == null || parsed == null) continue;
            if (best == null || parsed > bestVersion)
            {
                best = DescribePayload(dir, version);
                bestVersion = parsed;
            }
        }
        return best;
    }

    /// <summary>Version of the <c>UnityModManager.dll</c> in a cache folder, or null when there is none.</summary>
    private static string? ReadCachedVersion(string dir)
    {
        var dll = Path.Combine(dir, "UnityModManager.dll");
        if (!File.Exists(dll)) return null;
        try
        {
            return TryReadAssemblyIdentity(File.ReadAllBytes(dll), out var name, out var version)
                   && string.Equals(name, LoaderAssemblyName, StringComparison.OrdinalIgnoreCase)
                ? version
                : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    //  Download 

    private async Task<string> DownloadAsync(UmmReleaseInfo release, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(CacheRoot);
        var zipPath = Path.Combine(CacheRoot, $"umm-{SanitizeVersion(release.Version)}.zip");

        _logger.LogInformation("Downloading UMM {Version} from {Url}", release.Version, release.DownloadUrl);

        var http = _httpFactory.CreateClient("github");
        using var response = await http.GetAsync(
            release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var netStream = await response.Content.ReadAsStreamAsync(ct);
        await using (var fileStream = File.Create(zipPath))
        {
            var buffer = new byte[81920];
            long downloaded = 0;
            int read;
            while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                downloaded += read;
                if (totalBytes > 0)
                    progress?.Report((double)downloaded / totalBytes.Value);
            }
        }
        return zipPath;
    }

    //  Alternative source: NuGet + GitHub

    /// <summary>
    /// Files UMM's build copies from the <c>lib</c> folder of its repository,
    /// as (path in the package, path in the repository).
    /// </summary>
    public static readonly IReadOnlyList<(string PackagePath, string RepoPath)> RepositoryLibFiles =
    [
        ("System.Xml.dll", "lib/System.Xml.dll"),
        ("Harmony/2.2/0Harmony.dll", "lib/Harmony/2.2/0Harmony.dll"),
        ("Harmony/1.2/0Harmony12.dll", "lib/Harmony/1.2/0Harmony12.dll"),
        ("Harmony/1.2/0Harmony-1.2.dll", "lib/Harmony/1.2/0Harmony-1.2.dll"),
        ("winhttp_x64.dll", "lib/winhttp_x64.dll"),
        ("winhttp_x86.dll", "lib/winhttp_x86.dll")
    ];

    /// <summary>
    /// Harmony builds to take, best first. UMM's own package ships the net48
    /// build of Lib.Harmony next to the loader.
    /// </summary>
    private static readonly string[] HarmonyFrameworks = ["net48", "net472", "net45", "net35"];

    /// <summary>
    /// Puts a UMM package together the way UMM's build does: the loader from
    /// its NuGet package, Harmony and dnlib from the NuGet versions it names,
    /// and the remaining files from the <c>lib</c> folder of UMM's repository.
    /// Returns the path of the zip it wrote.
    /// </summary>
    private async Task<string> AssembleFromNuGetAsync(string version, IProgress<double>? progress, CancellationToken ct)
    {
        var http = _httpFactory.CreateClient("github");
        var id = UmmReleaseFeedService.NuGetPackageId;
        var nuspec = await http.GetStringAsync(NuGetFileUrl(id, version, $"{id}.nuspec"), ct);
        var dependencies = ParseNuSpecDependencies(nuspec);
        var harmonyVersion = dependencies.GetValueOrDefault("Lib.Harmony")
            ?? throw new InvalidDataException($"UMM {version} on NuGet names no Harmony version");
        var dnlibVersion = dependencies.GetValueOrDefault("dnlib")
            ?? throw new InvalidDataException($"UMM {version} on NuGet names no dnlib version");
        _logger.LogInformation("Assembling UMM {Version} from NuGet with Harmony {Harmony} and dnlib {Dnlib}",
            version, harmonyVersion, dnlibVersion);

        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var steps = 3 + RepositoryLibFiles.Count;
        var done = 0;
        void Step() => progress?.Report((double)++done / steps);

        using (var umm = await OpenNuGetPackageAsync(http, id, version, ct))
        {
            files["UnityModManager.dll"] = ReadEntry(umm, "lib/net35/UnityModManager.dll")
                ?? throw new InvalidDataException($"UMM {version} on NuGet holds no lib/net35/UnityModManager.dll");
            if (ReadEntry(umm, "lib/net35/UnityModManager.xml") is { } doc)
                files[LoaderDocFile] = doc;
        }
        Step();

        using (var harmony = await OpenNuGetPackageAsync(http, "lib.harmony", harmonyVersion, ct))
        {
            files["0Harmony.dll"] = HarmonyFrameworks
                .Select(tfm => ReadEntry(harmony, $"lib/{tfm}/0Harmony.dll"))
                .FirstOrDefault(bytes => bytes != null)
                ?? throw new InvalidDataException($"Lib.Harmony {harmonyVersion} holds no .NET Framework build");
        }
        Step();

        using (var dnlib = await OpenNuGetPackageAsync(http, "dnlib", dnlibVersion, ct))
        {
            files["dnlib.dll"] = ReadEntry(dnlib, "lib/net35/dnlib.dll")
                ?? throw new InvalidDataException($"dnlib {dnlibVersion} holds no lib/net35/dnlib.dll");
        }
        Step();

        foreach (var (packagePath, repoPath) in RepositoryLibFiles)
        {
            files[packagePath] = await http.GetByteArrayAsync(UmmReleaseFeedService.RawBase + repoPath, ct);
            Step();
        }

        Directory.CreateDirectory(CacheRoot);
        var zipPath = Path.Combine(CacheRoot, $"umm-nuget-{SanitizeVersion(version)}.zip");
        await using (var stream = File.Create(zipPath))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var (path, bytes) in files)
            {
                await using var entry = zip.CreateEntry(path).Open();
                await entry.WriteAsync(bytes, ct);
            }
        }
        return zipPath;
    }

    public static string NuGetFileUrl(string packageId, string version, string fileName) =>
        $"{UmmReleaseFeedService.NuGetBase}{packageId.ToLowerInvariant()}/{version.ToLowerInvariant()}/{fileName.ToLowerInvariant()}";

    public static string NuGetPackageUrl(string packageId, string version) =>
        NuGetFileUrl(packageId, version, $"{packageId}.{version}.nupkg");

    private static async Task<ZipArchive> OpenNuGetPackageAsync(HttpClient http, string packageId, string version,
        CancellationToken ct)
    {
        var bytes = await http.GetByteArrayAsync(NuGetPackageUrl(packageId, version), ct);
        return new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
    }

    private static byte[]? ReadEntry(ZipArchive archive, string path)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(Normalize(e.FullName), path, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return null;
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// The .NET Framework dependencies of a nuspec, mapped to the lowest version
    /// each allows: "2.4.3" and "[2.4.3, )" both give 2.4.3, the version UMM was
    /// built against.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseNuSpecDependencies(string nuspec)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var doc = System.Xml.Linq.XDocument.Parse(nuspec);
        var groups = doc.Descendants().Where(e => e.Name.LocalName == "group").ToList();
        var group = groups.FirstOrDefault(g =>
                        ((string?)g.Attribute("targetFramework"))?.StartsWith(".NETFramework", StringComparison.OrdinalIgnoreCase) == true)
                    ?? groups.FirstOrDefault();
        var dependencies = group?.Elements().Where(e => e.Name.LocalName == "dependency")
                           ?? doc.Descendants().Where(e => e.Name.LocalName == "dependency");
        foreach (var dependency in dependencies)
        {
            var id = (string?)dependency.Attribute("id");
            var range = (string?)dependency.Attribute("version");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(range)) continue;
            var lowest = range.Trim('[', '(', ']', ')', ' ').Split(',')[0].Trim();
            if (lowest.Length > 0) result[id] = lowest;
        }
        return result;
    }

    //  Validate & extract

    /// <summary>
    /// Validates the zip against the expected UMM package manifest and extracts
    /// it to the cache, under the version read from UnityModManager.dll.
    /// <paramref name="feedVersion"/> is the version the feed claims, or null
    /// for manual imports; a mismatch is logged, the DLL wins.
    /// </summary>
    private UmmPayloadInfo? ValidateAndExtract(string zipPath, string? feedVersion, UmmSource source)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var check = CheckArchive(archive, out var resolved);
            switch (check.Problem)
            {
                case UmmPackageProblem.NoLoaderAssembly:
                    _logger.LogWarning("UMM package {Path} does not contain a real UnityModManager assembly", zipPath);
                    return null;
                case UmmPackageProblem.MissingFiles:
                    _logger.LogWarning(
                        "UMM package {Path} is not a full loader package — missing: {Missing}",
                        zipPath, string.Join(", ", check.MissingFiles));
                    return null;
                case UmmPackageProblem.TooOld:
                    _logger.LogWarning("UMM package {Path} holds {Version}, older than the minimum {Minimum}",
                        zipPath, check.Version, UmmReleaseFeedService.MinimumLoaderVersion);
                    return null;
            }

            var version = check.Version!;
            if (feedVersion != null && !SameVersion(feedVersion, version))
                _logger.LogWarning("The UMM feed says {FeedVersion}, but its package holds {Version}",
                    feedVersion, version);

            var targetDir = GetPayloadDirectory(version, source);
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
            Directory.CreateDirectory(targetDir);

            foreach (var (rel, entry) in resolved)
            {
                var dest = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                ZipExtraction.ExtractEntry(entry, dest);
            }

            return DescribePayload(targetDir, version);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to validate/extract UMM package {Path}", zipPath);
            return null;
        }
    }

    /// <summary>
    /// Finds the loader folder inside the zip, wherever it sits: the folder of
    /// the first <c>UnityModManager.dll</c> that really is UMM's assembly. The
    /// required files must all be in that folder, so a zip holding several
    /// copies can never mix files from different ones.
    /// </summary>
    private static UmmPackageCheck CheckArchive(ZipArchive archive, out Dictionary<string, ZipArchiveEntry> resolved)
    {
        resolved = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);

        var loaders = archive.Entries
            .Where(e => string.Equals(e.Name, "UnityModManager.dll", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => Normalize(e.FullName).Length);
        string? root = null;
        string? version = null;
        foreach (var loader in loaders)
        {
            using var stream = loader.Open();
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            if (TryReadAssemblyIdentity(ms.ToArray(), out var name, out var asmVersion)
                && string.Equals(name, LoaderAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                var path = Normalize(loader.FullName);
                root = path[..^loader.Name.Length];
                version = asmVersion;
                break;
            }
        }
        if (root == null || version == null)
            return new UmmPackageCheck(UmmPackageProblem.NoLoaderAssembly, null, []);

        var found = ResolveEntries(archive, root);
        resolved = found;
        var missing = RequiredFiles.Where(f => !found.ContainsKey(Normalize(f))).ToList();
        if (missing.Count > 0)
            return new UmmPackageCheck(UmmPackageProblem.MissingFiles, version, missing);

        if (UmmReleaseFeedService.ParseVersionOrNull(version) < UmmReleaseFeedService.MinimumLoaderVersion)
            return new UmmPackageCheck(UmmPackageProblem.TooOld, version, []);

        return new UmmPackageCheck(UmmPackageProblem.None, version, []);
    }

    private UmmPayloadInfo DescribePayload(string dir, string version)
    {
        UmmGameInfo? gameInfo = null;
        var configPath = Path.Combine(dir, ManagerConfigFileName);
        if (File.Exists(configPath))
        {
            try
            {
                gameInfo = UmmGameInfo.ParseFromManagerConfig(
                    File.ReadAllText(configPath), UmmGameInfo.DerailValleyName);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not parse {Path}", configPath);
            }
        }

        return new UmmPayloadInfo
        {
            Version = version,
            Directory = dir,
            GameInfo = gameInfo ?? UmmGameInfo.DerailValleyFallback(),
            HasDoorstopProxies =
                File.Exists(Path.Combine(dir, "winhttp_x64.dll"))
                || File.Exists(Path.Combine(dir, "winhttp_x86.dll"))
        };
    }

    /// <summary>
    /// Maps each expected relative path to a zip entry below <paramref name="root"/>
    /// (the loader folder, "" or ending in "/"). Optional files outside it, such
    /// as a config next to UMM's installer exe, are taken from the shortest path
    /// that ends with their name.
    /// </summary>
    private static Dictionary<string, ZipArchiveEntry> ResolveEntries(ZipArchive archive, string root)
    {
        var entries = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name)) // skip directory entries
            .Select(e => (Entry: e, Path: Normalize(e.FullName)))
            .ToList();

        var resolved = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in RequiredFiles.Concat(OptionalFiles))
        {
            var key = Normalize(target);
            if (resolved.ContainsKey(key)) continue;

            var exact = entries.FirstOrDefault(x => string.Equals(x.Path, root + key, StringComparison.OrdinalIgnoreCase));
            if (exact.Entry != null)
            {
                resolved[key] = exact.Entry;
                continue;
            }
            if (!OptionalFiles.Contains(target)) continue;

            var match = entries
                .Where(x => x.Path.EndsWith("/" + key, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Path.Length)
                .FirstOrDefault();
            if (match.Entry != null)
                resolved[key] = match.Entry;
        }
        return resolved;
    }

    private static string Normalize(string path) =>
        path.Replace('\\', '/').TrimStart('.', '/');

    private static string SanitizeVersion(string version)
    {
        var chars = version.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        return new string(chars);
    }

    /// <summary>
    /// Reads assembly name/version from PE metadata. Returns false when the
    /// bytes are not a valid .NET assembly — used to reject foreign DLLs.
    /// </summary>
    internal static bool TryReadAssemblyIdentity(byte[] data, out string? name, out string? version)
    {
        name = null;
        version = null;
        try
        {
            using var ms = new MemoryStream(data, writable: false);
            using var peReader = new PEReader(ms, PEStreamOptions.LeaveOpen);
            if (!peReader.HasMetadata) return false;

            var reader = peReader.GetMetadataReader();
            if (!reader.IsAssembly) return false;

            var def = reader.GetAssemblyDefinition();
            name = reader.GetString(def.Name);
            // Normalize "0.33.2.0" → "0.33.2" so feed versions and metadata
            // versions map to the same cache directory.
            var v = def.Version;
            version = v.Revision <= 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : v.ToString();
            return !string.IsNullOrEmpty(name);
        }
        catch
        {
            return false;
        }
    }
}
