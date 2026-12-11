using System.Text.Json;
using System.Text.RegularExpressions;
using DVModManager.Models;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

/// <summary>
/// Reads Unity Mod Manager's official self-update feeds (the same JSON UMM's own
/// updater consumes) and returns release candidates sorted by version.
/// </summary>
/// <remarks>
/// UMM keeps one feed file per release line (Repository_beta_13.json for 0.33.x,
/// Repository_beta_34.json from 0.34 on), each holding only its newest release.
/// The files are listed through the GitHub contents API, so a future line is
/// picked up without a code change.
/// </remarks>
public class UmmReleaseFeedService : IUmmReleaseFeedService
{
    public const string RawBase = "https://raw.githubusercontent.com/newman55/unity-mod-manager/master/";
    public const string ContentsApiUrl = "https://api.github.com/repos/newman55/unity-mod-manager/contents/";

    /// <summary>Feed files read when the GitHub API cannot be reached and nothing was listed before.</summary>
    public static readonly IReadOnlyList<string> FallbackFeedFiles =
    [
        "Repository_beta_34.json",
        "Repository_beta_13.json"
    ];

    /// <summary>
    /// Oldest UMM offered or accepted for Derail Valley. UMM's own config only
    /// asks for 0.27.0, but older loaders do not work with the game. Releases
    /// below it are dropped, which also drops the legacy Repository.json
    /// (0.12.7, a patch-only package).
    /// </summary>
    public static readonly Version MinimumLoaderVersion = new(0, 27, 3);

    private static readonly Regex FeedFileName = new(@"^Repository(_beta_\d+)?\.json$", RegexOptions.IgnoreCase);

    private const string ReleaseId = "UnityModManager";

    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<UmmReleaseFeedService> _logger;

    // Versions per source, read once per app start. A source that returned
    // nothing (offline, rate-limited) is read again on the next call.
    private readonly Dictionary<UmmSource, Task<IReadOnlyList<UmmReleaseInfo>>> _candidates = [];
    private readonly Lock _candidatesLock = new();

    public UmmReleaseFeedService(IHttpClientFactory httpFactory, ILogger<UmmReleaseFeedService> logger)
    {
        _httpFactory = httpFactory;
        _logger = logger;
    }

    public static string FeedUrl(string fileName) => RawBase + fileName;

    /// <summary>NuGet's flat container, where package ids are lower case.</summary>
    public const string NuGetBase = "https://api.nuget.org/v3-flatcontainer/";
    public const string NuGetPackageId = "unitymodmanager";

    public static string NuGetVersionsUrl(string packageId) => $"{NuGetBase}{packageId}/index.json";

    public async Task<IReadOnlyList<UmmReleaseInfo>> GetCandidatesAsync(UmmSource source = UmmSource.Official,
        CancellationToken ct = default)
    {
        Task<IReadOnlyList<UmmReleaseInfo>> load;
        lock (_candidatesLock)
        {
            if (!_candidates.TryGetValue(source, out load!))
            {
                // Not tied to the caller's token: a closed Settings dialog must not
                // leave a cancelled read behind for everyone else.
                load = source == UmmSource.Alternative
                    ? GetNuGetReleasesAsync(CancellationToken.None)
                    : GetFeedReleasesAsync(CancellationToken.None);
                _candidates[source] = load;
            }
        }

        IReadOnlyList<UmmReleaseInfo> result;
        try
        {
            result = await load.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            Forget(source, load);
            throw;
        }

        if (result.Count == 0)
            Forget(source, load);
        return result;
    }

    private void Forget(UmmSource source, Task<IReadOnlyList<UmmReleaseInfo>> load)
    {
        lock (_candidatesLock)
        {
            if (_candidates.TryGetValue(source, out var current) && current == load)
                _candidates.Remove(source);
        }
    }

    /// <summary>UMM versions published on NuGet, newest first, down to Derail Valley's minimum.</summary>
    private async Task<IReadOnlyList<UmmReleaseInfo>> GetNuGetReleasesAsync(CancellationToken ct)
    {
        try
        {
            var http = _httpFactory.CreateClient("github");
            var json = await http.GetStringAsync(NuGetVersionsUrl(NuGetPackageId), ct);
            var result = ParseNuGetVersions(json)
                .Where(v => ParseVersionOrNull(v) >= MinimumLoaderVersion)
                .OrderByDescending(ParseVersionOrNull)
                .Select(v => new UmmReleaseInfo { Version = v, Source = UmmSource.Alternative })
                .ToList();
            _logger.LogInformation("UMM versions on NuGet: {Versions}",
                result.Count == 0 ? "none" : string.Join(", ", result.Select(r => r.Version)));
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not list the UMM versions on NuGet");
            return [];
        }
    }

    /// <summary>Release versions from a NuGet flat-container index; prereleases are left out.</summary>
    public static IReadOnlyList<string> ParseNuGetVersions(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("versions", out var versions)
                || versions.ValueKind != JsonValueKind.Array)
                return [];
            return versions.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()!)
                .Where(v => !v.Contains('-') && ParseVersionOrNull(v) != null)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<UmmReleaseInfo>> GetFeedReleasesAsync(CancellationToken ct)
    {
        var releases = new List<UmmReleaseInfo>();

        foreach (var feedUrl in (await DiscoverFeedFilesAsync(ct)).Select(FeedUrl))
        {
            try
            {
                var http = _httpFactory.CreateClient("github");
                using var response = await http.GetAsync(feedUrl, ct);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(ct);

                foreach (var release in ParseFeed(json, feedUrl))
                    releases.Add(release);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read UMM release feed {Url}", feedUrl);
            }
        }

        var tooOld = releases.Where(r => ParseVersionOrNull(r.Version) < MinimumLoaderVersion).ToList();
        if (tooOld.Count > 0)
            _logger.LogInformation("Skipping UMM {Versions}, older than the minimum {Minimum} for Derail Valley",
                string.Join(", ", tooOld.Select(r => r.Version)), MinimumLoaderVersion);

        var result = releases
            .Except(tooOld)
            .OrderByDescending(r => ParseVersionOrNull(r.Version))
            .DistinctBy(r => ParseVersionOrNull(r.Version))
            .ToList();
        _logger.LogInformation("UMM versions in the feeds: {Versions}",
            result.Count == 0 ? "none" : string.Join(", ", result.Select(r => r.Version)));
        return result;
    }

    /// <summary>
    /// Names of UMM's feed files in its repository root. Falls back to the last
    /// listing, then to <see cref="FallbackFeedFiles"/>, when the API fails.
    /// </summary>
    private async Task<IReadOnlyList<string>> DiscoverFeedFilesAsync(CancellationToken ct)
    {
        try
        {
            var http = _httpFactory.CreateClient("github");
            using var response = await http.GetAsync(ContentsApiUrl, ct);
            if (response.IsSuccessStatusCode)
            {
                var files = ParseRepoListing(await response.Content.ReadAsStringAsync(ct));
                if (files.Count > 0)
                {
                    _logger.LogInformation("UMM feed files: {Files}", string.Join(", ", files));
                    return files;
                }
                _logger.LogWarning("The UMM repository listing holds no feed files");
            }
            else
            {
                var reset = response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
                    && long.TryParse(values.FirstOrDefault(), out var epoch)
                        ? DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("T")
                        : "unknown";
                _logger.LogWarning("Could not list the UMM feed files: HTTP {Status}, rate limit resets at {Reset}",
                    (int)response.StatusCode, reset);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not list the UMM feed files");
        }

        _logger.LogInformation("Using the built-in UMM feed files: {Files}", string.Join(", ", FallbackFeedFiles));
        return FallbackFeedFiles;
    }

    /// <summary>
    /// Feed file names from a GitHub contents API listing. Only names are taken
    /// from the response; URLs are always built from <see cref="RawBase"/>.
    /// </summary>
    public static IReadOnlyList<string> ParseRepoListing(string json)
    {
        var result = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var name = GetString(item, "name");
                var type = GetString(item, "type");
                if (name != null && type == "file" && FeedFileName.IsMatch(name))
                    result.Add(name);
            }
        }
        catch (JsonException)
        {
            // Not a listing
        }
        return result;
    }

    /// <summary>
    /// Parses UMM's feed shape: <c>{"Releases":[{"Id","Version","DownloadUrl"}]}</c>.
    /// Only the UnityModManager self-release is of interest; mod release feeds
    /// use the same schema and must be ignored here.
    /// </summary>
    public static IReadOnlyList<UmmReleaseInfo> ParseFeed(string json, string feedUrl)
    {
        var result = new List<UmmReleaseInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (!doc.RootElement.TryGetProperty("Releases", out var releases) ||
                releases.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in releases.EnumerateArray())
            {
                var id = GetString(item, "Id");
                if (!string.Equals(id, ReleaseId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var version = GetString(item, "Version");
                var url = GetString(item, "DownloadUrl");
                if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (ParseVersionOrNull(version) == null)
                    continue;

                result.Add(new UmmReleaseInfo
                {
                    Version = version.Trim(),
                    DownloadUrl = url.Trim(),
                    FeedUrl = feedUrl
                });
            }
        }
        catch (Exception)
        {
            // Malformed feed
        }
        return result;
    }

    /// <summary>
    /// Tolerant version parse in UMM's own style (non-digits stripped per part),
    /// so versions like "0.33.2" or "v0.33" compare correctly.
    /// </summary>
    public static Version? ParseVersionOrNull(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var parts = text.Split('.');
        var numbers = new List<int>(4);
        foreach (var part in parts)
        {
            var digits = new string(part.Where(char.IsDigit).ToArray());
            if (digits.Length == 0) continue;
            if (!int.TryParse(digits, out var n)) return null;
            numbers.Add(n);
        }

        return numbers.Count switch
        {
            0 => null,
            1 => new Version(numbers[0], 0),
            2 => new Version(numbers[0], numbers[1]),
            3 => new Version(numbers[0], numbers[1], numbers[2]),
            _ => new Version(numbers[0], numbers[1], numbers[2], numbers[3])
        };
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == JsonValueKind.String)
                return prop.Value.GetString();
        }
        return null;
    }
}
