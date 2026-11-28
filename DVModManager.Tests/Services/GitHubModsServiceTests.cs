using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class GitHubModsServiceTests
{
    private const string FeedUrl = "https://example.invalid/repository.json";

    private static GitHubModsService CreateService(string feedJson)
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(FeedUrl, feedJson);
        return new GitHubModsService(new StubHttpClientFactory(handler), NullLogger<GitHubModsService>.Instance);
    }

    [Fact]
    public async Task ResolveVersionAsync_PicksRequestedEntryNotFirst()
    {
        var service = CreateService("""
        { "Releases": [
            { "Id": "RealisticBrakes", "Version": "1.4.4", "DownloadUrl": "https://example.invalid/1.4.4.zip" },
            { "Id": "RealisticBrakes", "Version": "1.4.0", "DownloadUrl": "https://example.invalid/1.4.0.zip" }
        ] }
        """);

        var result = await service.ResolveVersionAsync(FeedUrl, "RealisticBrakes", "1.4.0");

        Assert.NotNull(result);
        Assert.Equal("https://example.invalid/1.4.0.zip", result.DownloadUrl);
        Assert.Equal("1.4.0", result.LatestVersion);
    }

    [Fact]
    public async Task ResolveVersionAsync_MatchesPrereleaseVersion()
    {
        var service = CreateService("""
        { "Releases": [
            { "Id": "GRDNConnect", "Version": "0.92.1", "DownloadUrl": "https://example.invalid/0.92.1.zip" },
            { "Id": "GRDNConnect", "Version": "0.93.0-beta.4", "DownloadUrl": "https://example.invalid/beta4.zip" }
        ] }
        """);

        var result = await service.ResolveVersionAsync(FeedUrl, "GRDNConnect", "0.93.0-beta.4");

        Assert.Equal("https://example.invalid/beta4.zip", result?.DownloadUrl);
    }

    [Fact]
    public async Task ResolveVersionAsync_ToleratesLeadingV()
    {
        var service = CreateService("""
        { "Releases": [ { "Version": "v1.4.0", "DownloadUrl": "https://example.invalid/1.4.0.zip" } ] }
        """);

        var result = await service.ResolveVersionAsync(FeedUrl, "AnyMod", "1.4.0");

        Assert.Equal("https://example.invalid/1.4.0.zip", result?.DownloadUrl);
    }

    [Fact]
    public async Task ResolveVersionAsync_MissingVersion_ReturnsNull()
    {
        var service = CreateService("""
        { "Releases": [ { "Id": "custom_map_image", "Version": "1.0.0", "DownloadUrl": "https://example.invalid/1.0.0.zip" } ] }
        """);

        Assert.Null(await service.ResolveVersionAsync(FeedUrl, "custom_map_image", "2.1.0"));
    }

    [Fact]
    public async Task ResolveVersionAsync_IgnoresOtherModsInFeed()
    {
        var service = CreateService("""
        { "Releases": [
            { "Id": "OtherMod", "Version": "2.0.0", "DownloadUrl": "https://example.invalid/other.zip" },
            { "Id": "TargetMod", "Version": "1.0.0", "DownloadUrl": "https://example.invalid/target.zip" }
        ] }
        """);

        Assert.Null(await service.ResolveVersionAsync(FeedUrl, "TargetMod", "2.0.0"));
        Assert.Equal("https://example.invalid/target.zip",
            (await service.ResolveVersionAsync(FeedUrl, "TargetMod", "1.0.0"))?.DownloadUrl);
    }
}
