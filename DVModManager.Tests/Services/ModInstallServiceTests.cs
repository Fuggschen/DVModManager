using System.IO.Compression;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class ModInstallServiceTests : IDisposable
{
    private class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;

        public StubHttpMessageHandler(byte[] payload) => _payload = payload;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_payload)
            };
            return Task.FromResult(response);
        }
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private static byte[] CreateZipFromDirectory(string sourceDir)
    {
        using var stream = new MemoryStream();
        ZipFile.CreateFromDirectory(sourceDir, stream);
        return stream.ToArray();
    }

    private readonly VersionCacheService _versionCache;
    private readonly SettingsService _settingsService;
    private readonly ModInstallService _service;

    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), "Settings_" + Guid.NewGuid().ToString("N"));

    public ModInstallServiceTests()
    {
        _versionCache = new VersionCacheService();
        _settingsService = TestData.CreateSettingsService(_settingsDir);
        _service = new ModInstallService(
            _versionCache,
            _settingsService,
            new DummyHttpClientFactory(),
            NullLogger<ModInstallService>.Instance);
    }

    public void Dispose() => TestData.DeleteDirectory(_settingsDir);

    [Fact]
    public async Task ActivateModAsync_MovesFolderToModsDirectoryAndUpdatesModInfo()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        var inactiveModsDir = Path.Combine(tempGamePath, "Mods.inactive");

        Directory.CreateDirectory(Path.Combine(inactiveModsDir, "TestMod"));
        File.WriteAllText(Path.Combine(inactiveModsDir, "TestMod", "Info.json"), "{}");

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            IsActive = false,
            FolderPath = Path.Combine(inactiveModsDir, "TestMod"),
            State = ModState.Inactive
        };

        try
        {
            await _service.ActivateModAsync(modInfo, tempGamePath);

            Assert.True(modInfo.IsActive);
            Assert.Equal(ModState.Active, modInfo.State);
            Assert.Equal(Path.Combine(modsDir, "TestMod"), modInfo.FolderPath);
            Assert.True(Directory.Exists(Path.Combine(modsDir, "TestMod")));
            Assert.False(Directory.Exists(Path.Combine(inactiveModsDir, "TestMod")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task DeactivateModAsync_MovesFolderToInactiveDirectoryAndUpdatesModInfo()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        var inactiveModsDir = Path.Combine(tempGamePath, "Mods.inactive");

        Directory.CreateDirectory(Path.Combine(modsDir, "TestMod"));
        File.WriteAllText(Path.Combine(modsDir, "TestMod", "Info.json"), "{}");

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            IsActive = true,
            FolderPath = Path.Combine(modsDir, "TestMod"),
            State = ModState.Active
        };

        try
        {
            await _service.DeactivateModAsync(modInfo, tempGamePath);

            Assert.False(modInfo.IsActive);
            Assert.Equal(ModState.Inactive, modInfo.State);
            Assert.Equal(Path.Combine(inactiveModsDir, "TestMod"), modInfo.FolderPath);
            Assert.True(Directory.Exists(Path.Combine(inactiveModsDir, "TestMod")));
            Assert.False(Directory.Exists(Path.Combine(modsDir, "TestMod")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task InstallFromArchiveAsync_InstallsZipCorrectly()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "TestMod_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());

        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "InstalledMod", "DisplayName": "Installed Mod", "Version": "1.0.0"}""");
        ZipFile.CreateFromDirectory(tempSourceDir, tempZip);

        try
        {
            var installedMod = Assert.Single(await _service.InstallFromArchiveAsync(tempZip, tempGamePath, tempStoragePath));

            Assert.NotNull(installedMod);
            Assert.Equal("InstalledMod", installedMod.Id);
            Assert.True(installedMod.IsActive);
            Assert.True(Directory.Exists(Path.Combine(tempGamePath, "Mods", "InstalledMod")));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Fact]
    public async Task UninstallModAsync_DeletesModFolder()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var modDir = Path.Combine(tempGamePath, "Mods", "TestMod");
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, "Info.json"), "{}");

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            IsActive = true,
            FolderPath = modDir
        };

        try
        {
            await _service.UninstallModAsync(modInfo, tempGamePath, tempStoragePath, hardDelete: true);

            Assert.False(Directory.Exists(modDir));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Fact]
    public async Task UpdateModAsync_PreservesSettingsAndModGeneratedFiles()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var liveDir = Path.Combine(tempGamePath, "Mods", "TestMod");

        // Existing install with UMM-style runtime-generated files
        Directory.CreateDirectory(Path.Combine(liveDir, "Cache"));
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "TestMod.dll"), "old-dll");
        File.WriteAllText(Path.Combine(liveDir, "Settings.xml"), "<Settings>user</Settings>");
        File.WriteAllText(Path.Combine(liveDir, "Cache", "generated.bin"), "runtime-data");

        // The new version ships only its own files
        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "2.0.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "TestMod.dll"), "new-dll");
        var zipBytes = CreateZipFromDirectory(tempSourceDir);

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            Version = "1.0.0",
            IsActive = true,
            FolderPath = liveDir,
            State = ModState.Active
        };
        var update = new ModUpdateInfo
        {
            ModId = "TestMod",
            CurrentVersion = "1.0.0",
            LatestVersion = "2.0.0",
            DownloadUrl = "https://example.invalid/TestMod.zip"
        };

        var service = new ModInstallService(
            _versionCache,
            _settingsService,
            new StubHttpClientFactory(new StubHttpMessageHandler(zipBytes)),
            NullLogger<ModInstallService>.Instance);

        try
        {
            var ok = await service.UpdateModAsync(modInfo, update, tempGamePath, tempStoragePath);

            Assert.True(ok);
            Assert.Equal("<Settings>user</Settings>", File.ReadAllText(Path.Combine(liveDir, "Settings.xml")));
            Assert.Equal("runtime-data", File.ReadAllText(Path.Combine(liveDir, "Cache", "generated.bin")));
            Assert.Contains("2.0.0", File.ReadAllText(Path.Combine(liveDir, "Info.json")));
            Assert.False(Directory.Exists(liveDir + ".update_staging"));
            Assert.False(Directory.Exists(liveDir + ".update_backup"));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
        }
    }

    [Fact]
    public async Task UpdateModAsync_FilesFromNewVersionReplaceExistingFiles()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var liveDir = Path.Combine(tempGamePath, "Mods", "TestMod");

        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "TestMod.dll"), "old-dll");
        File.WriteAllText(Path.Combine(liveDir, "shared.cfg"), "old-config");

        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "2.0.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "TestMod.dll"), "new-dll");
        File.WriteAllText(Path.Combine(tempSourceDir, "shared.cfg"), "new-config");
        var zipBytes = CreateZipFromDirectory(tempSourceDir);

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            Version = "1.0.0",
            IsActive = true,
            FolderPath = liveDir,
            State = ModState.Active
        };
        var update = new ModUpdateInfo
        {
            ModId = "TestMod",
            CurrentVersion = "1.0.0",
            LatestVersion = "2.0.0",
            DownloadUrl = "https://example.invalid/TestMod.zip"
        };

        var service = new ModInstallService(
            _versionCache,
            _settingsService,
            new StubHttpClientFactory(new StubHttpMessageHandler(zipBytes)),
            NullLogger<ModInstallService>.Instance);

        try
        {
            var ok = await service.UpdateModAsync(modInfo, update, tempGamePath, tempStoragePath);

            Assert.True(ok);
            Assert.Equal("new-dll", File.ReadAllText(Path.Combine(liveDir, "TestMod.dll")));
            Assert.Equal("new-config", File.ReadAllText(Path.Combine(liveDir, "shared.cfg")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
        }
    }

    [Fact]
    public async Task UpdateModAsync_RequiredVersionMismatch_KeepsCurrentInstall()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var liveDir = Path.Combine(tempGamePath, "Mods", "TestMod");

        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "TestMod.dll"), "old-dll");

        // The feed promised 2.1.0, but the zip it points to is 1.5.0
        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "1.5.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "TestMod.dll"), "new-dll");
        var zipBytes = CreateZipFromDirectory(tempSourceDir);

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            Version = "1.0.0",
            IsActive = true,
            FolderPath = liveDir,
            State = ModState.Active
        };
        var update = new ModUpdateInfo
        {
            ModId = "TestMod",
            CurrentVersion = "1.0.0",
            LatestVersion = "2.1.0",
            DownloadUrl = "https://example.invalid/TestMod.zip"
        };

        var service = new ModInstallService(
            _versionCache,
            _settingsService,
            new StubHttpClientFactory(new StubHttpMessageHandler(zipBytes)),
            NullLogger<ModInstallService>.Instance);

        try
        {
            var ok = await service.UpdateModAsync(modInfo, update, tempGamePath, tempStoragePath,
                requiredVersion: "2.1.0");

            Assert.False(ok);
            Assert.Equal("old-dll", File.ReadAllText(Path.Combine(liveDir, "TestMod.dll")));
            Assert.Contains("1.0.0", File.ReadAllText(Path.Combine(liveDir, "Info.json")));
            Assert.False(Directory.Exists(liveDir + ".update_staging"));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
        }
    }

    [Theory]
    [InlineData("2.1.0", true)]
    [InlineData("1.0.0", false)]
    public async Task DownloadAndInstallFromUrlAsync_InstallsOnlyRequiredVersion(string zipVersion, bool expectInstall)
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());

        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            $$"""{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "{{zipVersion}}"}""");
        var zipBytes = CreateZipFromDirectory(tempSourceDir);

        var service = new ModInstallService(
            _versionCache,
            _settingsService,
            new StubHttpClientFactory(new StubHttpMessageHandler(zipBytes)),
            NullLogger<ModInstallService>.Instance);

        try
        {
            var installed = await service.DownloadAndInstallFromUrlAsync(
                "https://example.invalid/TestMod.zip", tempGamePath, tempStoragePath,
                expectedModId: "TestMod", requiredVersion: "2.1.0");

            Assert.Equal(expectInstall, installed.Count == 1);
            Assert.Equal(expectInstall, Directory.Exists(Path.Combine(tempGamePath, "Mods.inactive", "TestMod")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
        }
    }

    [Fact]
    public async Task InstallFromArchiveAsync_PreservesModGeneratedFilesOnReinstall()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "TestMod_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var liveDir = Path.Combine(tempGamePath, "Mods", "InstalledMod");

        // Existing install with a runtime-generated settings file
        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "InstalledMod", "DisplayName": "Installed Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "Settings.xml"), "<Settings>user</Settings>");

        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "InstalledMod", "DisplayName": "Installed Mod", "Version": "2.0.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "InstalledMod.dll"), "new-dll");
        ZipFile.CreateFromDirectory(tempSourceDir, tempZip);

        try
        {
            var installedMod = Assert.Single(await _service.InstallFromArchiveAsync(tempZip, tempGamePath, tempStoragePath));

            Assert.NotNull(installedMod);
            Assert.Equal("<Settings>user</Settings>", File.ReadAllText(Path.Combine(liveDir, "Settings.xml")));
            Assert.Equal("new-dll", File.ReadAllText(Path.Combine(liveDir, "InstalledMod.dll")));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task InstallFromArchiveAsync_UpdatesExistingModInPlaceRegardlessOfRequestedSide(
        bool existingActive, bool requestActivate)
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "TestMod_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        var inactiveDir = Path.Combine(tempGamePath, "Mods.inactive");
        // Folder name differs from the Id to cover lookup via Info.json
        var liveDir = Path.Combine(existingActive ? modsDir : inactiveDir, "Installed Mod Folder");

        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "InstalledMod", "DisplayName": "Installed Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "InstalledMod.dll"), "old-dll");

        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "InstalledMod", "DisplayName": "Installed Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "InstalledMod.dll"), "new-dll");
        ZipFile.CreateFromDirectory(tempSourceDir, tempZip);

        try
        {
            var installedMod = Assert.Single(await _service.InstallFromArchiveAsync(
                tempZip, tempGamePath, tempStoragePath, activate: requestActivate));

            Assert.NotNull(installedMod);
            Assert.Equal(liveDir, installedMod.FolderPath);
            Assert.Equal(existingActive, installedMod.IsActive);
            Assert.Equal("new-dll", File.ReadAllText(Path.Combine(liveDir, "InstalledMod.dll")));
            Assert.False(Directory.Exists(Path.Combine(modsDir, "InstalledMod")));
            Assert.False(Directory.Exists(Path.Combine(inactiveDir, "InstalledMod")));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Fact]
    public async Task InstallFromArchiveAsync_NewModRespectsRequestedSide()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "TestMod_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());

        Directory.CreateDirectory(tempSourceDir);
        File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
            """{"Id": "NewMod", "DisplayName": "New Mod", "Version": "1.0.0"}""");
        ZipFile.CreateFromDirectory(tempSourceDir, tempZip);

        try
        {
            var installedMod = Assert.Single(await _service.InstallFromArchiveAsync(
                tempZip, tempGamePath, tempStoragePath, activate: false));

            Assert.NotNull(installedMod);
            Assert.False(installedMod.IsActive);
            Assert.True(Directory.Exists(Path.Combine(tempGamePath, "Mods.inactive", "NewMod")));
            Assert.False(Directory.Exists(Path.Combine(tempGamePath, "Mods", "NewMod")));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Fact]
    public async Task InstallFromArchiveAsync_InstallsEveryModInMultiModArchive()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "Bundle_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());

        // Bundle layout: one folder per mod at the archive root
        Directory.CreateDirectory(Path.Combine(tempSourceDir, "ModA"));
        Directory.CreateDirectory(Path.Combine(tempSourceDir, "ModB"));
        File.WriteAllText(Path.Combine(tempSourceDir, "ModA", "Info.json"),
            """{"Id": "ModA", "DisplayName": "Mod A", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "ModB", "Info.json"),
            """{"Id": "ModB", "DisplayName": "Mod B", "Version": "1.0.0"}""");
        ZipFile.CreateFromDirectory(tempSourceDir, tempZip);

        IReadOnlyList<ModInfo>? confirmed = null;
        try
        {
            var installed = await _service.InstallFromArchiveAsync(
                tempZip, tempGamePath, tempStoragePath, activate: false,
                confirmMultiple: mods => { confirmed = mods; return Task.FromResult(true); });

            Assert.Equal(["ModA", "ModB"], installed.Select(m => m.Id).ToArray());
            Assert.NotNull(confirmed);
            Assert.Equal(2, confirmed.Count);
            Assert.True(Directory.Exists(Path.Combine(tempGamePath, "Mods.inactive", "ModA")));
            Assert.True(Directory.Exists(Path.Combine(tempGamePath, "Mods.inactive", "ModB")));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Fact]
    public async Task InstallFromArchiveAsync_DeclinedMultiModArchiveInstallsNothing()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "Bundle_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());

        Directory.CreateDirectory(Path.Combine(tempSourceDir, "ModA"));
        Directory.CreateDirectory(Path.Combine(tempSourceDir, "ModB"));
        File.WriteAllText(Path.Combine(tempSourceDir, "ModA", "Info.json"), """{"Id": "ModA"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "ModB", "Info.json"), """{"Id": "ModB"}""");
        ZipFile.CreateFromDirectory(tempSourceDir, tempZip);

        try
        {
            var installed = await _service.InstallFromArchiveAsync(
                tempZip, tempGamePath, tempStoragePath,
                confirmMultiple: _ => Task.FromResult(false));

            Assert.Empty(installed);
            Assert.False(Directory.Exists(Path.Combine(tempGamePath, "Mods", "ModA")));
            Assert.False(Directory.Exists(Path.Combine(tempGamePath, "Mods", "ModB")));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateModAsync_InstallsOtherModsBundledInZipWhenConfirmed(bool confirm)
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var liveDir = Path.Combine(tempGamePath, "Mods", "TestMod");

        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "1.0.0"}""");

        // Release zip bundles the updated mod with a second mod
        Directory.CreateDirectory(Path.Combine(tempSourceDir, "ExtraMod"));
        Directory.CreateDirectory(Path.Combine(tempSourceDir, "TestMod"));
        File.WriteAllText(Path.Combine(tempSourceDir, "ExtraMod", "Info.json"),
            """{"Id": "ExtraMod", "DisplayName": "Extra Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(tempSourceDir, "TestMod", "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "2.0.0"}""");
        var zipBytes = CreateZipFromDirectory(tempSourceDir);

        var modInfo = new ModInfo
        {
            Id = "TestMod",
            Version = "1.0.0",
            IsActive = true,
            FolderPath = liveDir,
            State = ModState.Active
        };
        var update = new ModUpdateInfo
        {
            ModId = "TestMod",
            CurrentVersion = "1.0.0",
            LatestVersion = "2.0.0",
            DownloadUrl = "https://example.invalid/Bundle.zip"
        };

        var service = new ModInstallService(
            _versionCache,
            _settingsService,
            new StubHttpClientFactory(new StubHttpMessageHandler(zipBytes)),
            NullLogger<ModInstallService>.Instance);

        IReadOnlyList<ModInfo>? asked = null;
        try
        {
            var ok = await service.UpdateModAsync(modInfo, update, tempGamePath, tempStoragePath,
                confirmExtraMods: mods => { asked = mods; return Task.FromResult(confirm); });

            Assert.True(ok);
            Assert.Contains("2.0.0", File.ReadAllText(Path.Combine(liveDir, "Info.json")));
            Assert.Equal("ExtraMod", Assert.Single(asked!).Id);
            Assert.Equal(confirm, Directory.Exists(Path.Combine(tempGamePath, "Mods.inactive", "ExtraMod")));
            Assert.False(Directory.Exists(liveDir + ".update_staging"));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
        }
    }

    [Fact]
    public async Task RollbackToVersionAsync_PreservesModGeneratedFiles()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var liveDir = Path.Combine(tempGamePath, "Mods", "TestMod");

        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "TestMod.dll"), "v1-dll");
        var v1 = new ModInfo { Id = "TestMod", Version = "1.0.0", FolderPath = liveDir };
        await _versionCache.ArchiveCurrentVersionAsync(v1, tempStoragePath);

        File.WriteAllText(Path.Combine(liveDir, "Info.json"),
            """{"Id": "TestMod", "DisplayName": "Test Mod", "Version": "2.0.0"}""");
        File.WriteAllText(Path.Combine(liveDir, "TestMod.dll"), "v2-dll");
        File.WriteAllText(Path.Combine(liveDir, "Settings.xml"), "<Settings>user</Settings>");

        try
        {
            var ok = await _service.RollbackToVersionAsync("TestMod", "1.0.0", tempGamePath, tempStoragePath);

            Assert.True(ok);
            Assert.Equal("v1-dll", File.ReadAllText(Path.Combine(liveDir, "TestMod.dll")));
            Assert.Equal("<Settings>user</Settings>", File.ReadAllText(Path.Combine(liveDir, "Settings.xml")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Install_IntoAPlaceholderKeepsTheImportedSettings(bool fromArchive)
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var tempStoragePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempZip = Path.Combine(Path.GetTempPath(), "TestMod_" + Guid.NewGuid() + ".zip");
        var tempSourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        var placeholderDir = Path.Combine(modsDir, "PlacedMod");

        try
        {
            Assert.True(await DVModManager.Helpers.ModPlaceholder.CreateAsync(modsDir,
                new ProfileModEntry { ModId = "PlacedMod", IsActive = true }));
            File.WriteAllText(Path.Combine(placeholderDir, "Settings.xml"), "<Settings>imported</Settings>");

            Directory.CreateDirectory(tempSourceDir);
            File.WriteAllText(Path.Combine(tempSourceDir, "Info.json"),
                """{"Id": "PlacedMod", "Version": "1.0.0"}""");
            File.WriteAllText(Path.Combine(tempSourceDir, "PlacedMod.dll"), "dll");

            if (fromArchive)
            {
                ZipFile.CreateFromDirectory(tempSourceDir, tempZip);
                Assert.Single(await _service.InstallFromArchiveAsync(tempZip, tempGamePath, tempStoragePath));
            }
            else
            {
                Assert.NotNull(await _service.InstallFromFolderAsync(tempSourceDir, tempGamePath, tempStoragePath));
            }

            // The next scan drops the placeholder file; the settings stay with the real mod.
            var discovery = new ModDiscoveryService(NullLogger<ModDiscoveryService>.Instance);
            var mod = Assert.Single(await discovery.ScanAllModsAsync(tempGamePath));
            Assert.False(mod.IsPlaceholder);
            Assert.Equal(placeholderDir, mod.FolderPath);
            Assert.Equal("<Settings>imported</Settings>", File.ReadAllText(Path.Combine(placeholderDir, "Settings.xml")));
            Assert.False(File.Exists(Path.Combine(placeholderDir, DVModManager.Helpers.ModPlaceholder.FileName)));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
            if (Directory.Exists(tempSourceDir)) Directory.Delete(tempSourceDir, true);
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
            if (Directory.Exists(tempStoragePath)) Directory.Delete(tempStoragePath, true);
        }
    }

    // Opened the way the version cache zips a folder: readable, but not deletable.
    private static FileStream LockForDelete(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private static void WriteMod(string folder, string id, string version)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Info.json"), $$"""{"Id": "{{id}}", "Version": "{{version}}"}""");
        File.WriteAllText(Path.Combine(folder, id + ".dll"), version);
    }

    [Fact]
    public void MoveDirectoryByCopy_WhenTheSourceCannotBeDeleted_KeepsTheSourceCompleteAndRemovesTheCopy()
    {
        // Only Windows refuses to delete an open file.
        if (!OperatingSystem.IsWindows()) return;

        var root = Path.Combine(Path.GetTempPath(), "Move_" + Guid.NewGuid());
        var source = Path.Combine(root, "Multiplayer");
        var destination = Path.Combine(root, "dest", "Multiplayer");
        Directory.CreateDirectory(Path.Combine(source, "assets"));
        File.WriteAllText(Path.Combine(source, "a.dll"), "a");
        File.WriteAllText(Path.Combine(source, "Info.json"), "{}");
        File.WriteAllText(Path.Combine(source, "assets", "multiplayer.assetbundle"), "bundle");
        File.WriteAllText(Path.Combine(source, "z.dll"), "z");

        try
        {
            using (LockForDelete(Path.Combine(source, "assets", "multiplayer.assetbundle")))
            {
                Assert.ThrowsAny<IOException>(() => ModInstallService.MoveDirectoryByCopy(source, destination));
            }

            Assert.False(Directory.Exists(destination));
            Assert.Equal("a", File.ReadAllText(Path.Combine(source, "a.dll")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(source, "Info.json")));
            Assert.Equal("bundle", File.ReadAllText(Path.Combine(source, "assets", "multiplayer.assetbundle")));
            Assert.Equal("z", File.ReadAllText(Path.Combine(source, "z.dll")));
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ActivateModAsync_WhenAFileIsInUse_LeavesTheModOnlyInModsInactive()
    {
        if (!OperatingSystem.IsWindows()) return;

        var gamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var inactive = Path.Combine(gamePath, "Mods.inactive", "Multiplayer");
        WriteMod(inactive, "Multiplayer", "1.0.0");
        var mod = new ModInfo { Id = "Multiplayer", FolderPath = inactive, State = ModState.Inactive };

        try
        {
            using (LockForDelete(Path.Combine(inactive, "Multiplayer.dll")))
            {
                Assert.False(await _service.ActivateModAsync(mod, gamePath));
            }

            Assert.False(Directory.Exists(Path.Combine(gamePath, "Mods", "Multiplayer")));
            Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(inactive, "Multiplayer.dll")));
            Assert.False(mod.IsActive);
        }
        finally
        {
            TestData.DeleteDirectory(gamePath);
        }
    }

    private sealed class BlockingVersionCache : IVersionCacheService
    {
        public TaskCompletionSource ArchiveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ArchiveCurrentVersionAsync(ModInfo mod, string storagePath)
        {
            ArchiveStarted.TrySetResult();
            await Release.Task;
        }

        public Task<IReadOnlyList<ModVersion>> GetVersionHistoryAsync(string modId, string storagePath) =>
            Task.FromResult<IReadOnlyList<ModVersion>>([]);
        public Task<string?> GetVersionArchivePathAsync(string modId, string version, string storagePath) =>
            Task.FromResult<string?>(null);
        public Task DeleteVersionAsync(string modId, string version, string storagePath) => Task.CompletedTask;
        public Task<int> DeletePlaceholderVersionsAsync(string storagePath) => Task.FromResult(0);
        public Task<long> GetCacheSizeAsync(string storagePath) => Task.FromResult(0L);
        public Task<VersionCacheOverflow> FindOverflowAsync(string storagePath, long maxSizeBytes, Func<ModVersion, bool> isUsed) =>
            Task.FromResult(new VersionCacheOverflow(0, []));
    }

    [Fact]
    public async Task ActivateModAsync_WaitsUntilARunningInstallHasFinished()
    {
        var versionCache = new BlockingVersionCache();
        var service = new ModInstallService(versionCache, _settingsService,
            new DummyHttpClientFactory(), NullLogger<ModInstallService>.Instance);

        var gamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var sourceDir = Path.Combine(Path.GetTempPath(), "Source_" + Guid.NewGuid());
        var storagePath = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        // An installed copy makes the install archive it first, where the fake cache holds it.
        WriteMod(Path.Combine(gamePath, "Mods.inactive", "Multiplayer"), "Multiplayer", "1.0.0");
        WriteMod(sourceDir, "Multiplayer", "2.0.0");
        var other = Path.Combine(gamePath, "Mods.inactive", "EU07");
        WriteMod(other, "EU07", "1.0.0");
        var otherMod = new ModInfo { Id = "EU07", FolderPath = other, State = ModState.Inactive };

        try
        {
            var install = service.InstallFromFolderAsync(sourceDir, gamePath, storagePath);
            await versionCache.ArchiveStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var activate = service.ActivateModAsync(otherMod, gamePath);
            await Task.Delay(200);
            Assert.False(activate.IsCompleted);
            Assert.True(Directory.Exists(other));

            versionCache.Release.SetResult();
            Assert.NotNull(await install);
            Assert.True(await activate);
            Assert.True(Directory.Exists(Path.Combine(gamePath, "Mods", "EU07")));
            Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(gamePath, "Mods.inactive", "Multiplayer", "Multiplayer.dll")));
        }
        finally
        {
            versionCache.Release.TrySetResult();
            TestData.DeleteDirectory(gamePath);
            TestData.DeleteDirectory(sourceDir);
            TestData.DeleteDirectory(storagePath);
        }
    }

    private static void WriteModZip(string zipPath, params string[] modIds)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var id in modIds)
        {
            using var writer = new StreamWriter(archive.CreateEntry($"{id}/Info.json").Open());
            writer.Write($$"""{"Id":"{{id}}","Version":"1.0.0"}""");
        }
    }

    private static string[] FilesIn(string storagePath)
    {
        var downloads = Path.Combine(storagePath, "downloads");
        return Directory.Exists(downloads)
            ? Directory.GetFiles(downloads, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(downloads, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
            : [];
    }

    [Fact]
    public async Task InstallFromArchiveAsync_ModpackZip_IsNotCopiedIntoDownloads()
    {
        var root = Path.Combine(Path.GetTempPath(), "Pack_" + Guid.NewGuid());
        var zip = Path.Combine(root, "pack.zip");
        var storage = Path.Combine(root, "storage");
        WriteModZip(zip, "ModA", "ModB", "ModC");

        try
        {
            var installed = await _service.InstallFromArchiveAsync(zip, Path.Combine(root, "game"), storage);

            Assert.Equal(3, installed.Count);
            Assert.True(File.Exists(zip));
            Assert.Empty(FilesIn(storage));
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Downloads_AreDeleted_WhetherOrNotTheInstallWorks(bool validZip)
    {
        var root = Path.Combine(Path.GetTempPath(), "Download_" + Guid.NewGuid());
        var storage = Path.Combine(root, "storage");
        var game = Path.Combine(root, "game");
        var zip = Path.Combine(root, "mod.zip");
        WriteModZip(zip, "ModA");
        var service = new ModInstallService(_versionCache, _settingsService,
            new StubHttpClientFactory(new StubHttpMessageHandler(validZip ? File.ReadAllBytes(zip) : [1, 2, 3])),
            NullLogger<ModInstallService>.Instance);

        try
        {
            var installed = await service.DownloadAndInstallFromUrlAsync("https://example.test/mod.zip", game, storage);
            Assert.Equal(validZip ? 1 : 0, installed.Count);

            var folder = Path.Combine(game, "Mods.inactive", "ModA");
            Directory.CreateDirectory(folder);
            var updated = await service.UpdateModAsync(new ModInfo { Id = "ModA", Version = "0.9.0", FolderPath = folder },
                new ModUpdateInfo { ModId = "ModA", LatestVersion = "1.0.0", DownloadUrl = "https://example.test/mod.zip" },
                game, storage);
            Assert.Equal(validZip, updated);

            Assert.Empty(FilesIn(storage));
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task CleanUpLeftoversAsync_DeletesOnlyLeftoverModArchives()
    {
        var storage = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var downloads = Path.Combine(storage, "downloads");
        WriteModZip(Path.Combine(downloads, "ModA", "pack.zip"), "ModA", "ModB");
        WriteModZip(Path.Combine(downloads, "ModB", "pack.zip"), "ModA", "ModB");
        WriteModZip(Path.Combine(downloads, "umm", "umm.zip"), "umm");
        WriteModZip(Path.Combine(downloads, "mono", "mono.zip"), "mono");
        // What a user's own Downloads folder could hold
        WriteModZip(Path.Combine(downloads, "ModA.zip"), "ModA");
        WriteModZip(Path.Combine(downloads, "My mods", "ModA.zip"), "ModA");
        File.WriteAllText(Path.Combine(downloads, "My mods", "notes.zip"), "not a zip");

        var stale = Path.Combine(downloads, "profile_imports", $"{Guid.NewGuid()}.zip");
        var running = Path.Combine(downloads, "profile_imports", $"{Guid.NewGuid()}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllText(stale, "half a download");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-1));
        File.WriteAllText(running, "half a download");

        try
        {
            await _service.CleanUpLeftoversAsync(storage);

            Assert.Equal(new[]
            {
                "ModA.zip", "My mods/ModA.zip", "My mods/notes.zip", "mono/mono.zip",
                $"profile_imports/{Path.GetFileName(running)}", "umm/umm.zip"
            }, FilesIn(storage));
            Assert.False(Directory.Exists(Path.Combine(downloads, "ModA")));
        }
        finally
        {
            TestData.DeleteDirectory(storage);
        }
    }

    [Fact]
    public async Task VersionCacheOverflow_LeavesOutPinnedVersions_AndDeletesOnlyOnRequest()
    {
        var root = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var folder = Path.Combine(root, "mod");
        WriteMod(folder, "ModA", "1.0");
        try
        {
            foreach (var version in new[] { "1.0", "2.0" })
                await _versionCache.ArchiveCurrentVersionAsync(
                    new ModInfo { Id = "ModA", Version = version, FolderPath = folder }, root);

            var overflow = await _service.FindVersionCacheOverflowAsync(root, 0,
                [new ProfileModEntry { ModId = "moda", Version = "v1.0" }]);
            Assert.Equal("2.0", Assert.Single(overflow.ToDelete).Version);
            Assert.NotNull(await _versionCache.GetVersionArchivePathAsync("ModA", "2.0", root));

            Assert.Single(await _service.DeleteCachedVersionsAsync(root, overflow.ToDelete));
            Assert.Null(await _versionCache.GetVersionArchivePathAsync("ModA", "2.0", root));
            Assert.NotNull(await _versionCache.GetVersionArchivePathAsync("ModA", "1.0", root));
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }
}
