using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class UmmPayloadServiceTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "Payload_" + Guid.NewGuid().ToString("N"));

    public UmmPayloadServiceTests() => Directory.CreateDirectory(_workDir);

    public void Dispose() => TestData.DeleteDirectory(_workDir);

    private UmmPayloadService CreateService(StubHttpMessageHandler? handler = null)
    {
        var settings = TestData.CreateSettingsService(_workDir);
        settings.Settings.StoragePath = Path.Combine(_workDir, "storage");
        return new UmmPayloadService(
            new UmmReleaseFeedService(new StubHttpClientFactory(handler ?? new StubHttpMessageHandler()),
                NullLogger<UmmReleaseFeedService>.Instance),
            settings,
            new StubHttpClientFactory(handler ?? new StubHttpMessageHandler()),
            NullLogger<UmmPayloadService>.Instance);
    }

    [Fact]
    public void ImportFromZip_FullPackage_ExtractsAllRequiredFiles()
    {
        var zip = TestData.CreateUmmZip(_workDir);
        var service = CreateService();

        var payload = service.ImportFromZip(zip);

        Assert.NotNull(payload);
        Assert.Equal("0.33.2", payload!.Version);
        Assert.True(payload.HasDoorstopProxies);
        foreach (var rel in UmmPayloadService.RequiredFiles)
        {
            var path = Path.Combine(payload.Directory, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"missing extracted file: {rel}");
        }
        // The two 0Harmony.dll locations must not collide.
        Assert.Equal("harmony-root", File.ReadAllText(Path.Combine(payload.Directory, "0Harmony.dll")));
        Assert.Equal("harmony-2.2",
            File.ReadAllText(Path.Combine(payload.Directory, "Harmony", "2.2", "0Harmony.dll")));
    }

    [Fact]
    public void ImportFromZip_NestedRootFolder_StillResolves()
    {
        var zip = TestData.CreateUmmZip(_workDir, rootPrefix: "UnityModManager");
        var service = CreateService();

        var payload = service.ImportFromZip(zip);

        Assert.NotNull(payload);
        Assert.True(File.Exists(Path.Combine(payload!.Directory, "UnityModManager.dll")));
        Assert.True(File.Exists(Path.Combine(payload.Directory, "Harmony", "1.2", "0Harmony12.dll")));
    }

    [Fact]
    public void ImportFromZip_PatchOnlyPackage_IsRejected()
    {
        // UMM's legacy feed serves a 3-file patch zip — it must never pass
        // validation for a fresh install.
        var zipPath = Path.Combine(_workDir, "patch.zip");
        using (var stream = File.Create(zipPath))
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "0Harmony12.dll", "UnityModManager.exe", "UnityModManagerConfig.xml" })
            {
                var entry = zip.CreateEntry(name);
                using var es = entry.Open();
                es.Write("x"u8.ToArray());
            }
        }

        Assert.Null(CreateService().ImportFromZip(zipPath));
    }

    [Fact]
    public void ImportFromZip_ForeignLoaderAssembly_IsRejected()
    {
        var zip = TestData.CreateUmmZip(_workDir, includeLoaderAssembly: false);

        Assert.Null(CreateService().ImportFromZip(zip));
    }

    [Fact]
    public void ImportFromZip_ParsesDerailValleyGameInfo()
    {
        var zip = TestData.CreateUmmZip(_workDir);
        var payload = CreateService().ImportFromZip(zip);

        Assert.NotNull(payload);
        Assert.Equal("[UnityEngine.CoreModule.dll]UnityEngine.Display.cctor:After",
            payload!.GameInfo.EntryPoint);
        Assert.Equal("0.27.0", payload.GameInfo.MinimalManagerVersion);
    }

    // The stub answers the GitHub contents API with 404, so the built-in feed files are read.
    private static readonly string Beta34 = UmmReleaseFeedService.FeedUrl("Repository_beta_34.json");
    private static readonly string Beta13 = UmmReleaseFeedService.FeedUrl("Repository_beta_13.json");

    private static string Feed(string version, string url) =>
        $$"""{ "Releases": [ { "Id": "UnityModManager", "Version": "{{version}}", "DownloadUrl": "{{url}}" } ] }""";

    [Fact]
    public async Task GetPayloadAsync_DownloadsFromFeed_AndReusesCache()
    {
        var zipBytes = File.ReadAllBytes(TestData.CreateUmmZip(_workDir, version: "0.33.2"));
        var handler = new StubHttpMessageHandler();
        handler.Map(Beta34, Feed("0.33.2", "https://example.invalid/umm_update.zip"));
        handler.MapBytes("https://example.invalid/umm_update.zip", zipBytes);

        var service = CreateService(handler);

        var payload = await service.GetPayloadAsync();
        Assert.NotNull(payload);
        Assert.Equal("0.33.2", payload!.Version);

        // Second call must hit the cache even with the feed dead.
        handler.MapNotFound(Beta34);
        var cached = await service.GetPayloadAsync();
        Assert.NotNull(cached);
        Assert.Equal(payload.Directory, cached!.Directory);
    }

    [Fact]
    public async Task GetPayloadAsync_FeedLabelDiffersFromPackage_CachesUnderThePackageVersion()
    {
        var zipBytes = File.ReadAllBytes(TestData.CreateUmmZip(_workDir, version: "0.33.5"));
        var handler = new StubHttpMessageHandler();
        handler.Map(Beta13, Feed("0.33.3", "https://example.invalid/umm_update.zip"));
        handler.MapBytes("https://example.invalid/umm_update.zip", zipBytes);

        var payload = await CreateService(handler).GetPayloadAsync();

        Assert.NotNull(payload);
        Assert.Equal("0.33.5", payload!.Version);
        Assert.Equal("0.33.5", Path.GetFileName(payload.Directory));
    }

    [Fact]
    public async Task GetPayloadAsync_ChosenVersion_IsTakenFromTheFeedsAndNeverSwapped()
    {
        var handler = new StubHttpMessageHandler();
        handler.Map(Beta34, Feed("0.34.0", "https://example.invalid/new.zip"));
        handler.Map(Beta13, Feed("0.33.3", "https://example.invalid/old.zip"));
        handler.MapBytes("https://example.invalid/new.zip",
            File.ReadAllBytes(TestData.CreateUmmZip(_workDir, version: "0.34.0")));
        handler.MapBytes("https://example.invalid/old.zip",
            File.ReadAllBytes(TestData.CreateUmmZip(_workDir, version: "0.33.3")));
        var service = CreateService(handler);

        Assert.Equal("0.33.3", (await service.GetPayloadAsync("0.33.3"))?.Version);
        Assert.Null(await service.GetPayloadAsync("0.30.0"));
    }

    [Fact]
    public async Task GetPayloadAsync_ChosenVersionCached_WorksOffline()
    {
        var service = CreateService(new StubHttpMessageHandler());
        Assert.NotNull(service.ImportFromZip(TestData.CreateUmmZip(_workDir, version: "0.33.4")));

        Assert.Equal("0.33.4", (await service.GetPayloadAsync("0.33.4"))?.Version);
    }

    private static byte[] NuPkg(params (string Path, byte[] Bytes)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, bytes) in files)
            {
                using var es = zip.CreateEntry(path).Open();
                es.Write(bytes);
            }
        return ms.ToArray();
    }

    /// <summary>Maps NuGet and GitHub URLs for UMM <paramref name="version"/> built against Harmony 2.4.3.</summary>
    private static void MapNuGetUmm(StubHttpMessageHandler handler, string version, bool withDoc)
    {
        handler.Map(UmmReleaseFeedService.NuGetVersionsUrl("unitymodmanager"),
            $$"""{ "versions": [ "0.26.0", "{{version}}", "0.40.0-beta" ] }""");
        handler.Map(UmmPayloadService.NuGetFileUrl("unitymodmanager", version, "unitymodmanager.nuspec"), $$"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata>
              <dependencies><group targetFramework=".NETFramework3.5">
                <dependency id="Lib.Harmony" version="[2.4.3, )" />
                <dependency id="dnlib" version="3.1.0" />
              </group></dependencies>
            </metadata></package>
            """);
        var umm = new List<(string, byte[])>
            { ("lib/net35/UnityModManager.dll", TestData.BuildAssembly("UnityModManager", Version.Parse(version + ".0"))) };
        if (withDoc) umm.Add(("lib/net35/UnityModManager.xml", "<doc />"u8.ToArray()));
        handler.MapBytes(UmmPayloadService.NuGetPackageUrl("UnityModManager", version), NuPkg([.. umm]));
        handler.MapBytes(UmmPayloadService.NuGetPackageUrl("Lib.Harmony", "2.4.3"), NuPkg(
            ("lib/net35/0Harmony.dll", "harmony-net35"u8.ToArray()),
            ("lib/net48/0Harmony.dll", "harmony-net48"u8.ToArray())));
        handler.MapBytes(UmmPayloadService.NuGetPackageUrl("dnlib", "3.1.0"), NuPkg(
            ("lib/net35/dnlib.dll", "dnlib-net35"u8.ToArray())));
        foreach (var (_, repoPath) in UmmPayloadService.RepositoryLibFiles)
            handler.MapBytes(UmmReleaseFeedService.RawBase + repoPath, System.Text.Encoding.UTF8.GetBytes(repoPath));
    }

    [Fact]
    public async Task GetPayloadAsync_Alternative_AssemblesThePackageFromNuGetAndGitHub()
    {
        var handler = new StubHttpMessageHandler();
        MapNuGetUmm(handler, "0.33.2", withDoc: false);

        var payload = await CreateService(handler).GetPayloadAsync(source: UmmSource.Alternative);

        Assert.NotNull(payload);
        Assert.Equal("0.33.2", payload!.Version);
        Assert.Equal("payload-nuget", Path.GetFileName(Path.GetDirectoryName(payload.Directory)));
        Assert.Equal("harmony-net48", File.ReadAllText(Path.Combine(payload.Directory, "0Harmony.dll")));
        Assert.Equal("dnlib-net35", File.ReadAllText(Path.Combine(payload.Directory, "dnlib.dll")));
        Assert.Equal("lib/Harmony/2.2/0Harmony.dll",
            File.ReadAllText(Path.Combine(payload.Directory, "Harmony", "2.2", "0Harmony.dll")));
        Assert.False(File.Exists(Path.Combine(payload.Directory, UmmPayloadService.LoaderDocFile)));
        Assert.True(payload.HasDoorstopProxies);
    }

    [Fact]
    public async Task GetPayloadAsync_Alternative_KeepsTheDocFileWhenNuGetHasIt()
    {
        var handler = new StubHttpMessageHandler();
        MapNuGetUmm(handler, "0.33.5", withDoc: true);

        var payload = await CreateService(handler).GetPayloadAsync("0.33.5", UmmSource.Alternative);

        Assert.NotNull(payload);
        Assert.True(File.Exists(Path.Combine(payload!.Directory, UmmPayloadService.LoaderDocFile)));
    }

    [Fact]
    public async Task GetPayloadAsync_Alternative_NeverUsesAnOfficialPackage()
    {
        var service = CreateService(new StubHttpMessageHandler());
        Assert.NotNull(service.ImportFromZip(TestData.CreateUmmZip(_workDir, version: "0.33.4")));

        Assert.Null(await service.GetPayloadAsync("0.33.4", UmmSource.Alternative));
        Assert.Null(await service.GetPayloadAsync(source: UmmSource.Alternative));
    }

    [Theory]
    [InlineData("[2.4.3, )", "2.4.3")]
    [InlineData("2.3.1.1", "2.3.1.1")]
    [InlineData("[3.1.0]", "3.1.0")]
    public void ParseNuSpecDependencies_TakesTheLowestAllowedVersion(string range, string expected)
    {
        var nuspec = $$"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><dependencies>
              <group targetFramework="net8.0"><dependency id="Lib.Harmony" version="9.9.9" /></group>
              <group targetFramework=".NETFramework3.5"><dependency id="Lib.Harmony" version="{{range}}" /></group>
            </dependencies></metadata></package>
            """;

        Assert.Equal(expected, UmmPayloadService.ParseNuSpecDependencies(nuspec)["Lib.Harmony"]);
    }

    [Fact]
    public void CheckPackage_WithoutDocFile_IsValid()
    {
        var zipPath = TestData.CreateUmmZip(_workDir);
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Update))
            zip.GetEntry(UmmPayloadService.LoaderDocFile)!.Delete();

        Assert.True(CreateService().CheckPackage(zipPath).IsValid);
    }

    [Fact]
    public void CheckPackage_FullPackageInAnySubfolder_IsValid()
    {
        var check = CreateService().CheckPackage(
            TestData.CreateUmmZip(_workDir, rootPrefix: "UnityModManager-0.34/UnityModManager"));

        Assert.True(check.IsValid);
        Assert.Equal("0.33.2", check.Version);
    }

    [Fact]
    public void CheckPackage_MissingFile_NamesIt()
    {
        var zipPath = TestData.CreateUmmZip(_workDir);
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Update))
            zip.GetEntry("Harmony/2.2/0Harmony.dll")!.Delete();

        var check = CreateService().CheckPackage(zipPath);

        Assert.Equal(UmmPackageProblem.MissingFiles, check.Problem);
        Assert.Equal(Path.Combine("Harmony", "2.2", "0Harmony.dll"), Assert.Single(check.MissingFiles));
    }

    [Fact]
    public void CheckPackage_FilesSpreadOverTwoFolders_IsNotAFullPackage()
    {
        // The loader folder lacks dnlib.dll; one elsewhere in the zip must not count.
        var zipPath = TestData.CreateUmmZip(_workDir, rootPrefix: "a");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Update))
        {
            zip.GetEntry("a/dnlib.dll")!.Delete();
            using var es = zip.CreateEntry("b/dnlib.dll").Open();
            es.Write("dnlib"u8.ToArray());
        }

        var check = CreateService().CheckPackage(zipPath);

        Assert.Equal(UmmPackageProblem.MissingFiles, check.Problem);
        Assert.Equal("dnlib.dll", Assert.Single(check.MissingFiles));
    }

    [Fact]
    public void CheckPackage_TooOldForDerailValley_IsRejected()
    {
        var check = CreateService().CheckPackage(TestData.CreateUmmZip(_workDir, version: "0.27.2"));

        Assert.Equal(UmmPackageProblem.TooOld, check.Problem);
        Assert.Equal("0.27.2", check.Version);
    }

    [Fact]
    public void CheckPackage_NotAZip_IsUnreadable()
    {
        var path = Path.Combine(_workDir, "fake.zip");
        File.WriteAllText(path, "not a zip");

        Assert.Equal(UmmPackageProblem.Unreadable, CreateService().CheckPackage(path).Problem);
    }

    [Fact]
    public void CheckPackage_ForeignLoaderAssembly_HasNoLoader()
    {
        var check = CreateService().CheckPackage(TestData.CreateUmmZip(_workDir, includeLoaderAssembly: false));

        Assert.Equal(UmmPackageProblem.NoLoaderAssembly, check.Problem);
    }

    [Fact]
    public async Task GetPayloadAsync_OfflineWithoutCache_ReturnsNull()
    {
        var service = CreateService(new StubHttpMessageHandler()); // everything 404s

        Assert.Null(await service.GetPayloadAsync());
    }
}
