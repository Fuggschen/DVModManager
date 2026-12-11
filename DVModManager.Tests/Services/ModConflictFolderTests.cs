using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class ModConflictFolderTests : IDisposable
{
    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "Conflicts_" + Guid.NewGuid().ToString("N"));
    private readonly string _gamePath;
    private readonly string _storagePath;
    private readonly ModInstallService _service;

    public ModConflictFolderTests()
    {
        _gamePath = Path.Combine(_root, "game");
        _storagePath = Path.Combine(_root, "storage");
        var settings = TestData.CreateSettingsService(Path.Combine(_root, "settings"));
        settings.Settings.StoragePath = _storagePath;
        _service = new ModInstallService(new VersionCacheService(), settings,
            new DummyHttpClientFactory(), NullLogger<ModInstallService>.Instance);
    }

    public void Dispose() => TestData.DeleteDirectory(_root);

    private string Mods(params string[] parts) => Path.Combine([_gamePath, "Mods", .. parts]);
    private string Inactive(params string[] parts) => Path.Combine([_gamePath, "Mods.inactive", .. parts]);
    private string ConflictsDir => Path.Combine(_storagePath, ModInstallService.ConflictsFolderName);

    private static void WriteMod(string folder, string id, string version)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Info.json"), $$"""{"Id": "{{id}}", "Version": "{{version}}"}""");
        File.WriteAllText(Path.Combine(folder, id + ".dll"), version);
    }

    [Fact]
    public async Task Repair_RenamesALoneConflictFolderToItsModId()
    {
        WriteMod(Inactive("Multiplayer.conflict-20261207-161552"), "Multiplayer", "0.1.16");

        Assert.True(await _service.RepairLegacyConflictFoldersAsync(_gamePath));

        Assert.Equal("0.1.16", File.ReadAllText(Inactive("Multiplayer", "Multiplayer.dll")));
        Assert.False(Directory.Exists(Inactive("Multiplayer.conflict-20261207-161552")));
        Assert.False(Directory.Exists(ConflictsDir));
    }

    [Fact]
    public async Task Repair_MovesADuplicateToTheConflictsBackupAndKeepsTheRealFolder()
    {
        WriteMod(Mods("Multiplayer"), "Multiplayer", "0.1.16");
        WriteMod(Inactive("Multiplayer.conflict-20261207-161552"), "Multiplayer", "0.1.15");

        Assert.True(await _service.RepairLegacyConflictFoldersAsync(_gamePath));

        Assert.Equal("0.1.16", File.ReadAllText(Mods("Multiplayer", "Multiplayer.dll")));
        Assert.False(Directory.Exists(Inactive("Multiplayer.conflict-20261207-161552")));
        Assert.False(Directory.Exists(Inactive("Multiplayer")));
        var backup = Assert.Single(Directory.GetDirectories(ConflictsDir));
        Assert.StartsWith("Multiplayer-", Path.GetFileName(backup));
        Assert.Equal("0.1.15", File.ReadAllText(Path.Combine(backup, "Multiplayer.dll")));
    }

    [Fact]
    public async Task InstallFromFolder_UpdatesAModWhoseFolderNameDiffersFromItsId()
    {
        WriteMod(Inactive("Multiplayer.conflict-20261207-161552"), "Multiplayer", "0.1.15");
        var source = Path.Combine(_root, "source");
        WriteMod(source, "Multiplayer", "0.1.16");

        var installed = await _service.InstallFromFolderAsync(source, _gamePath, _storagePath);

        Assert.NotNull(installed);
        Assert.Equal(Inactive("Multiplayer.conflict-20261207-161552"), installed.FolderPath);
        Assert.Equal("0.1.16", File.ReadAllText(Inactive("Multiplayer.conflict-20261207-161552", "Multiplayer.dll")));
        Assert.False(Directory.Exists(Inactive("Multiplayer")));
    }

    [Fact]
    public async Task Activate_MovesAnExistingActiveFolderOutOfTheGameFolders()
    {
        WriteMod(Inactive("EU07"), "EU07", "0.2.3");
        WriteMod(Mods("EU07"), "EU07", "0.2.2");
        var mod = new ModInfo { Id = "EU07", FolderPath = Inactive("EU07"), State = ModState.Inactive };

        Assert.True(await _service.ActivateModAsync(mod, _gamePath));

        Assert.Equal("0.2.3", File.ReadAllText(Mods("EU07", "EU07.dll")));
        Assert.False(Directory.Exists(Inactive("EU07")));
        var backup = Assert.Single(Directory.GetDirectories(ConflictsDir));
        Assert.Equal("0.2.2", File.ReadAllText(Path.Combine(backup, "EU07.dll")));
    }

    [Fact]
    public async Task Deactivate_MovesAnExistingInactiveFolderOutOfTheGameFolders()
    {
        WriteMod(Mods("EU07"), "EU07", "0.2.3");
        WriteMod(Inactive("EU07"), "EU07", "0.2.2");
        var mod = new ModInfo { Id = "EU07", FolderPath = Mods("EU07"), IsActive = true, State = ModState.Active };

        Assert.True(await _service.DeactivateModAsync(mod, _gamePath));

        Assert.Equal("0.2.3", File.ReadAllText(Inactive("EU07", "EU07.dll")));
        Assert.Single(Directory.GetDirectories(Inactive()));
        var backup = Assert.Single(Directory.GetDirectories(ConflictsDir));
        Assert.Equal("0.2.2", File.ReadAllText(Path.Combine(backup, "EU07.dll")));
    }
}
