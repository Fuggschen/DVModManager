using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class UmmReleaseFeedServiceTests
{
    [Fact]
    public void ParseFeed_ReturnsUnityModManagerReleasesOnly()
    {
        var json = """
        {
          "Releases": [
            { "Id": "UnityModManager", "Version": "0.33.2", "DownloadUrl": "https://example.invalid/umm_update.zip" },
            { "Id": "SomeMod", "Version": "9.9.9", "DownloadUrl": "https://example.invalid/mod.zip" }
          ]
        }
        """;

        var releases = UmmReleaseFeedService.ParseFeed(json, "https://example.invalid/feed.json");

        var release = Assert.Single(releases);
        Assert.Equal("0.33.2", release.Version);
        Assert.Equal("https://example.invalid/umm_update.zip", release.DownloadUrl);
    }

    [Fact]
    public void ParseFeed_MalformedJson_ReturnsEmpty()
    {
        Assert.Empty(UmmReleaseFeedService.ParseFeed("not json", "feed"));
    }

    [Theory]
    [InlineData("0.33.2", "0.33.2")]
    [InlineData("v0.33", "0.33")]
    [InlineData("garbage", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseVersionOrNull_HandlesUmmVersionStyles(string? input, string? expected)
    {
        Assert.Equal(expected, UmmReleaseFeedService.ParseVersionOrNull(input)?.ToString());
    }

    private static string Feed(string version, string url = "https://example.invalid/umm.zip") =>
        $$"""{ "Releases": [ { "Id": "UnityModManager", "Version": "{{version}}", "DownloadUrl": "{{url}}" } ] }""";

    private static UmmReleaseFeedService CreateService(StubHttpMessageHandler handler) =>
        new(new StubHttpClientFactory(handler), NullLogger<UmmReleaseFeedService>.Instance);

    [Fact]
    public void ParseRepoListing_KeepsOnlyFeedFiles()
    {
        var json = """
        [
          { "name": "Repository.json", "type": "file" },
          { "name": "Repository_beta_13.json", "type": "file" },
          { "name": "Repository_beta_34.json", "type": "file" },
          { "name": "Repository_beta_99.json", "type": "dir" },
          { "name": "README.md", "type": "file" },
          { "name": "Repository_beta_13.json.bak", "type": "file" }
        ]
        """;

        Assert.Equal(["Repository.json", "Repository_beta_13.json", "Repository_beta_34.json"],
            UmmReleaseFeedService.ParseRepoListing(json));
    }

    [Fact]
    public void ParseRepoListing_NotAListing_ReturnsEmpty()
    {
        Assert.Empty(UmmReleaseFeedService.ParseRepoListing("""{ "message": "API rate limit exceeded" }"""));
        Assert.Empty(UmmReleaseFeedService.ParseRepoListing("not json"));
    }

    [Fact]
    public async Task GetCandidatesAsync_ReadsEveryListedFeed_NewestFirst_AndDropsTooOldVersions()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(UmmReleaseFeedService.ContentsApiUrl, """
            [
              { "name": "Repository.json", "type": "file" },
              { "name": "Repository_beta_13.json", "type": "file" },
              { "name": "Repository_beta_34.json", "type": "file" },
              { "name": "Repository_beta_40.json", "type": "file" }
            ]
            """);
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository.json"), Feed("0.12.7"));
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_13.json"), Feed("0.33.3"));
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_34.json"), Feed("0.34.0"));
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_40.json"), Feed("0.40.1"));

        var candidates = await CreateService(handler).GetCandidatesAsync();

        Assert.Equal(["0.40.1", "0.34.0", "0.33.3"], candidates.Select(c => c.Version));
    }

    [Fact]
    public async Task GetCandidatesAsync_ApiUnreachable_UsesBuiltInFeedFiles()
    {
        var handler = new StubHttpMessageHandler(); // the contents API → 404
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_13.json"), Feed("0.33.3"));
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_34.json"), Feed("0.34.0"));

        var candidates = await CreateService(handler).GetCandidatesAsync();

        Assert.Equal(["0.34.0", "0.33.3"], candidates.Select(c => c.Version));
    }

    [Fact]
    public async Task GetCandidatesAsync_ReadsEachSourceOncePerAppStart()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(UmmReleaseFeedService.ContentsApiUrl, """[ { "name": "Repository_beta_50.json", "type": "file" } ]""");
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_50.json"), Feed("0.50.0"));
        var service = CreateService(handler);
        await service.GetCandidatesAsync();

        handler.MapNotFound(UmmReleaseFeedService.ContentsApiUrl);
        handler.MapNotFound(UmmReleaseFeedService.FeedUrl("Repository_beta_50.json"));
        var candidates = await service.GetCandidatesAsync();

        Assert.Equal("0.50.0", Assert.Single(candidates).Version);
    }

    [Fact]
    public async Task GetCandidatesAsync_NothingFound_IsReadAgainNextTime()
    {
        var handler = new StubHttpMessageHandler(); // every URL → 404
        var service = CreateService(handler);
        Assert.Empty(await service.GetCandidatesAsync());

        handler.Map(UmmReleaseFeedService.ContentsApiUrl, """[ { "name": "Repository_beta_50.json", "type": "file" } ]""");
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_50.json"), Feed("0.50.0"));
        var candidates = await service.GetCandidatesAsync();

        Assert.Equal("0.50.0", Assert.Single(candidates).Version);
    }

    [Fact]
    public async Task GetCandidatesAsync_Alternative_ListsNuGetReleasesFromTheMinimum_NewestFirst()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(UmmReleaseFeedService.NuGetVersionsUrl("unitymodmanager"),
            """{ "versions": [ "0.26.0", "0.27.2", "0.27.3", "0.27.12", "0.33.5", "0.34.0-beta", "0.28.2" ] }""");

        var candidates = await CreateService(handler).GetCandidatesAsync(DVModManager.Models.UmmSource.Alternative);

        Assert.Equal(["0.33.5", "0.28.2", "0.27.12", "0.27.3"], candidates.Select(c => c.Version));
        Assert.All(candidates, c => Assert.Equal(DVModManager.Models.UmmSource.Alternative, c.Source));
    }

    [Fact]
    public async Task GetCandidatesAsync_SameVersionInTwoFeeds_IsListedOnce()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_13.json"), Feed("0.34.0", "https://example.invalid/a.zip"));
        handler.Map(UmmReleaseFeedService.FeedUrl("Repository_beta_34.json"), Feed("0.34.0", "https://example.invalid/b.zip"));

        var candidates = await CreateService(handler).GetCandidatesAsync();

        Assert.Equal("0.34.0", Assert.Single(candidates).Version);
    }

    [Fact]
    public async Task GetCandidatesAsync_SurvivesDeadFeeds()
    {
        var handler = new StubHttpMessageHandler(); // every URL → 404

        var service = new UmmReleaseFeedService(
            new StubHttpClientFactory(handler), NullLogger<UmmReleaseFeedService>.Instance);

        var candidates = await service.GetCandidatesAsync();

        Assert.Empty(candidates);
    }
}
