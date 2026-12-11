using System.Text.Json;
using System.Text.RegularExpressions;
using DVModManager.Helpers;
using DVModManager.Models;
using Microsoft.Extensions.Logging;
using Octokit;

namespace DVModManager.Services;

public class GitHubModsService : IGitHubModsService
{
    private readonly ILogger<GitHubModsService> _logger;
    private readonly IHttpClientFactory _httpFactory;
    private GitHubClient? _client;

    public GitHubModsService(IHttpClientFactory httpFactory, ILogger<GitHubModsService> logger)
    {
        _httpFactory = httpFactory;
        _logger = logger;
    }

    private GitHubClient GetClient()
    {
        if (_client != null) return _client;

        _client = new GitHubClient(new ProductHeaderValue("DVModManager"));

        return _client;
    }

    public async Task<ModUpdateInfo?> CheckUpdateAsync(ModInfo mod, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(mod.Repository)) return null;

        // UMM convention: Repository may point directly to a releases JSON file
        if (mod.Repository.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return await CheckUpdateViaJsonAsync(mod, ct);

        var (owner, repo) = ParseGitHubUrl(mod.Repository);
        if (owner == null || repo == null) return null;

        try
        {
            var release = await GetClient().Repository.Release.GetLatest(owner, repo);
            var latestVersion = NormalizeVersion(release.TagName);

            // If we can't parse a valid semver from the tag, skip — don't use string compare
            if (!Version.TryParse(latestVersion, out _))
            {
                _logger.LogDebug(
                    "Skipping update for {Id}: tag '{Tag}' couldn't be parsed as a version",
                    mod.Id, release.TagName);
                return null;
            }

            if (!IsNewerVersion(mod.Version, latestVersion)) return null;

            // Find the best downloadable asset (prefer .zip)
            var asset = release.Assets
                .OrderByDescending(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            return new ModUpdateInfo
            {
                ModId = mod.Id,
                CurrentVersion = mod.Version,
                LatestVersion = latestVersion,
                Source = "github",
                DownloadUrl = asset?.BrowserDownloadUrl,
                ChangelogUrl = release.HtmlUrl,
                ReleasedAt = release.PublishedAt?.UtcDateTime,
                ReleaseNotes = release.Body
            };
        }
        catch (NotFoundException)
        {
            _logger.LogDebug("No GitHub releases found for {Owner}/{Repo}", owner, repo);
            return null;
        }
        catch (RateLimitExceededException ex)
        {
            _logger.LogWarning("GitHub rate limit exceeded. Resets at {Reset}", ex.Reset);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking GitHub update for {Id}", mod.Id);
            return null;
        }
    }

    /// <summary>
    /// UMM mods sometimes set Repository to a raw URL pointing to a releases.json / repository.json.
    /// Format expected: { "Releases": [ { "Version": "1.2.3", "DownloadUrl": "..." } ] }
    /// </summary>
    private async Task<ModUpdateInfo?> CheckUpdateViaJsonAsync(ModInfo mod, CancellationToken ct)
    {
        try
        {
            var http = _httpFactory.CreateClient("github");
            var json = await http.GetStringAsync(mod.Repository, ct);
            using var doc = System.Text.Json.JsonDocument.Parse(json);

            // Support two common shapes: top-level "Version" or "Releases[0].Version"
            string? latestVersion = null;
            string? downloadUrl = null;

            if (doc.RootElement.TryGetProperty("Version", out var vProp))
                latestVersion = vProp.GetString();

            if (doc.RootElement.TryGetProperty("Releases", out var releases) &&
                releases.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var r in releases.EnumerateArray())
                {
                    // If the entry has an Id, only use it when it matches the mod we're checking.
                    // This prevents false updates for repos listing multiple mods.
                    if (r.TryGetProperty("Id", out var idProp))
                    {
                        var entryId = idProp.GetString();
                        if (!string.Equals(entryId, mod.Id, StringComparison.OrdinalIgnoreCase))
                            continue; // Not this mod — skip
                    }

                    if (r.TryGetProperty("Version", out var rv))
                        latestVersion ??= rv.GetString();
                    if (r.TryGetProperty("DownloadUrl", out var du))
                        downloadUrl ??= du.GetString();

                    // If we matched by ID, we have our entry — stop searching
                    if (r.TryGetProperty("Id", out _)) break;
                }
            }

            if (latestVersion == null) return null;
            latestVersion = NormalizeVersion(latestVersion);
            if (!IsNewerVersion(mod.Version, latestVersion)) return null;

            return new ModUpdateInfo
            {
                ModId = mod.Id,
                CurrentVersion = mod.Version,
                LatestVersion = latestVersion,
                Source = "github",
                DownloadUrl = downloadUrl,
                ChangelogUrl = mod.Repository
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            // A moved or broken releases file in the mod's repository, repeated on every
            // update check, so one line without the stack trace.
            _logger.LogWarning("Update check for {Id} failed, {Url}: {Reason}", mod.Id, mod.Repository, ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching releases JSON for {Id} from {Url}", mod.Id, mod.Repository);
            return null;
        }
    }

    public async Task<ModUpdateInfo?> ResolveVersionAsync(
        string repositoryUrl, string modId, string version, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(repositoryUrl) || string.IsNullOrWhiteSpace(version)) return null;

        return repositoryUrl.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? await ResolveVersionViaJsonAsync(repositoryUrl, modId, version, ct)
            : await ResolveVersionViaReleasesAsync(repositoryUrl, modId, version);
    }

    /// <summary>
    /// Scans every entry of a UMM releases JSON for the requested version. Never falls back
    /// to another entry: a missing version must surface as a failure, not as a different install.
    /// </summary>
    private async Task<ModUpdateInfo?> ResolveVersionViaJsonAsync(
        string repositoryUrl, string modId, string version, CancellationToken ct)
    {
        try
        {
            var http = _httpFactory.CreateClient("github");
            var json = await http.GetStringAsync(repositoryUrl, ct);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("Releases", out var releases) &&
                releases.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in releases.EnumerateArray())
                {
                    if (r.TryGetProperty("Id", out var idProp) &&
                        !string.Equals(idProp.GetString(), modId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!r.TryGetProperty("Version", out var rv) || !VersionMatcher.Matches(rv.GetString(), version))
                        continue;

                    if (r.TryGetProperty("DownloadUrl", out var du) && du.GetString() is { Length: > 0 } url)
                        return BuildResolved(modId, version, url, repositoryUrl);
                }
            }

            _logger.LogWarning("Version {Version} of {Id} not listed in {Url}", version, modId, repositoryUrl);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogWarning("Resolving {Id} v{Version} failed, {Url}: {Reason}", modId, version, repositoryUrl, ex.Message);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error fetching releases JSON for {Id} from {Url}", modId, repositoryUrl);
            return null;
        }
    }

    private async Task<ModUpdateInfo?> ResolveVersionViaReleasesAsync(
        string repositoryUrl, string modId, string version)
    {
        var (owner, repo) = ParseGitHubUrl(repositoryUrl);
        if (owner == null || repo == null) return null;

        try
        {
            var release = await FindReleaseByVersionAsync(owner, repo, version);
            if (release == null)
            {
                _logger.LogWarning("No GitHub release for {Id} v{Version} in {Owner}/{Repo}",
                    modId, version, owner, repo);
                return null;
            }

            var asset = release.Assets
                .OrderByDescending(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (asset == null)
            {
                _logger.LogWarning("GitHub release {Tag} of {Owner}/{Repo} has no assets", release.TagName, owner, repo);
                return null;
            }

            var resolved = BuildResolved(modId, version, asset.BrowserDownloadUrl, release.HtmlUrl);
            resolved.ReleasedAt = release.PublishedAt?.UtcDateTime;
            resolved.ReleaseNotes = release.Body;
            return resolved;
        }
        catch (RateLimitExceededException ex)
        {
            _logger.LogWarning("GitHub rate limit exceeded. Resets at {Reset}", ex.Reset);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving GitHub release for {Id} v{Version}", modId, version);
            return null;
        }
    }

    private async Task<Release?> FindReleaseByVersionAsync(string owner, string repo, string version)
    {
        // Common tag spellings first: one request each instead of paging the whole list.
        foreach (var tag in new[] { "v" + version, version })
        {
            try { return await GetClient().Repository.Release.Get(owner, repo, tag); }
            catch (NotFoundException) { }
        }

        try
        {
            var all = await GetClient().Repository.Release.GetAll(owner, repo,
                new ApiOptions { PageSize = 100, PageCount = 3 });
            return all.FirstOrDefault(r => VersionMatcher.Matches(NormalizeVersion(r.TagName), version));
        }
        catch (NotFoundException)
        {
            return null;
        }
    }

    private static ModUpdateInfo BuildResolved(string modId, string version, string downloadUrl, string? changelogUrl) => new()
    {
        ModId = modId,
        CurrentVersion = "0.0.0",
        LatestVersion = version,
        Source = "github",
        DownloadUrl = downloadUrl,
        ChangelogUrl = changelogUrl
    };

    public async Task<string> DownloadReleaseAssetAsync(
        string downloadUrl, string destinationPath,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        try
        {
            // GitHub release asset downloads are plain HTTPS — use the shared client (M7)
            var http = _httpFactory.CreateClient("github");

            using var response = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var file = File.Create(destinationPath);

            var buffer = new byte[81920];
            long downloaded = 0;
            int read;

            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                downloaded += read;
                if (totalBytes.HasValue)
                    progress?.Report((double)downloaded / totalBytes.Value);
            }

            return destinationPath;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading release asset from {Url}", downloadUrl);
            throw;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static (string? Owner, string? Repo) ParseGitHubUrl(string url)
    {
        var match = Regex.Match(url, @"github\.com/([^/]+)/([^/\s?#]+)", RegexOptions.IgnoreCase);
        if (!match.Success) return (null, null);
        return (match.Groups[1].Value, match.Groups[2].Value.TrimEnd('/'));
    }

    /// <summary>
    /// Extracts the numeric semver from a release tag.
    /// Handles: "v1.2.3", "V1.2.3", "ModName-v1.2.3", "ModName_v1.2.3", "1.2.3"
    /// </summary>
    private static string NormalizeVersion(string tag)
    {
        var s = tag.Trim();

        // Simple leading-v case
        if (Regex.IsMatch(s, @"^[vV]\d")) return s[1..].Trim();

        // Complex tag: extract trailing semver-like number (e.g. "ModName-v1.2.3" → "1.2.3")
        var match = Regex.Match(s, @"[vV]?(\d+\.\d+(?:\.\d+){0,2})$");
        if (match.Success) return match.Groups[1].Value;

        return s;
    }

    /// <summary>
    /// Returns true only when both versions parse as System.Version and latest &gt; current.
    /// Deliberately returns false when versions are unparseable to avoid false positives.
    /// </summary>
    private static bool IsNewerVersion(string current, string latest)
    {
        if (Version.TryParse(NormalizeVersion(current), out var c) &&
            Version.TryParse(NormalizeVersion(latest), out var l))
            return l > c;

        // Cannot compare reliably — do not report as an update
        return false;
    }
}
