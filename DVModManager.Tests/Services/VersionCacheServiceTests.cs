using DVModManager.Models;
using DVModManager.Services;
using Xunit;

namespace DVModManager.Tests.Services;

public class VersionCacheServiceTests
{
    private readonly VersionCacheService _service;

    public VersionCacheServiceTests()
    {
        _service = new VersionCacheService();
    }

    [Fact]
    public async Task ArchiveCurrentVersionAsync_CreatesZipAndUpdatesManifest()
    {
        var tempStorage = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempModDir = Path.Combine(Path.GetTempPath(), "ModDir_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);
        File.WriteAllText(Path.Combine(tempModDir, "Info.json"), "{}");
        File.WriteAllText(Path.Combine(tempModDir, "mod.dll"), "fake binary content");

        var mod = new ModInfo
        {
            Id = "TestMod",
            Version = "1.0.0",
            FolderPath = tempModDir
        };

        try
        {
            await _service.ArchiveCurrentVersionAsync(mod, tempStorage);

            var history = await _service.GetVersionHistoryAsync("TestMod", tempStorage);
            Assert.Single(history);
            Assert.Equal("1.0.0", history[0].Version);

            var archivePath = await _service.GetVersionArchivePathAsync("TestMod", "1.0.0", tempStorage);
            Assert.NotNull(archivePath);
            Assert.True(File.Exists(archivePath));
        }
        finally
        {
            if (Directory.Exists(tempStorage)) Directory.Delete(tempStorage, true);
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    [Fact]
    public async Task ArchiveLookupAndDelete_AfterStorageFolderMoved_UseTheNewLocation()
    {
        // Manifests store absolute archive paths; after the storage folder moves
        // they point at the old location and must not be trusted
        var oldStorage = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var newStorage = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempModDir = Path.Combine(Path.GetTempPath(), "ModDir_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);
        File.WriteAllText(Path.Combine(tempModDir, "Info.json"), "{}");

        try
        {
            await _service.ArchiveCurrentVersionAsync(
                new ModInfo { Id = "TestMod", Version = "1.0.0", FolderPath = tempModDir }, oldStorage);
            Directory.Move(oldStorage, newStorage);

            var archivePath = await _service.GetVersionArchivePathAsync("TestMod", "1.0.0", newStorage);
            Assert.NotNull(archivePath);
            Assert.StartsWith(newStorage, archivePath);

            await _service.DeleteVersionAsync("TestMod", "1.0.0", newStorage);
            Assert.False(File.Exists(archivePath));
            Assert.Empty(await _service.GetVersionHistoryAsync("TestMod", newStorage));
        }
        finally
        {
            if (Directory.Exists(oldStorage)) Directory.Delete(oldStorage, true);
            if (Directory.Exists(newStorage)) Directory.Delete(newStorage, true);
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    [Fact]
    public async Task DeleteVersionAsync_RemovesZipAndManifestEntry()
    {
        var tempStorage = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempModDir = Path.Combine(Path.GetTempPath(), "ModDir_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);
        File.WriteAllText(Path.Combine(tempModDir, "Info.json"), "{}");

        var mod1 = new ModInfo { Id = "TestMod", Version = "1.0.0", FolderPath = tempModDir };
        var mod2 = new ModInfo { Id = "TestMod", Version = "2.0.0", FolderPath = tempModDir };

        try
        {
            await _service.ArchiveCurrentVersionAsync(mod1, tempStorage);
            await _service.ArchiveCurrentVersionAsync(mod2, tempStorage);

            var historyBefore = await _service.GetVersionHistoryAsync("TestMod", tempStorage);
            Assert.Equal(2, historyBefore.Count);

            await _service.DeleteVersionAsync("TestMod", "1.0.0", tempStorage);

            var historyAfter = await _service.GetVersionHistoryAsync("TestMod", tempStorage);
            Assert.Single(historyAfter);
            Assert.Equal("2.0.0", historyAfter[0].Version);

            var deletedPath = await _service.GetVersionArchivePathAsync("TestMod", "1.0.0", tempStorage);
            Assert.Null(deletedPath);
        }
        finally
        {
            if (Directory.Exists(tempStorage)) Directory.Delete(tempStorage, true);
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    [Fact]
    public async Task GetCacheSizeAsync_And_FindOverflowAsync_WorkCorrectly()
    {
        var tempStorage = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var tempModDir = Path.Combine(Path.GetTempPath(), "ModDir_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);
        File.WriteAllText(Path.Combine(tempModDir, "data.bin"), new string('A', 10000));

        var mod1 = new ModInfo { Id = "ModA", Version = "1.0.0", FolderPath = tempModDir };
        var mod2 = new ModInfo { Id = "ModA", Version = "2.0.0", FolderPath = tempModDir };

        try
        {
            await _service.ArchiveCurrentVersionAsync(mod1, tempStorage);
            await _service.ArchiveCurrentVersionAsync(mod2, tempStorage);

            var size = await _service.GetCacheSizeAsync(tempStorage);
            Assert.True(size > 0);

            var overflow = await _service.FindOverflowAsync(tempStorage, 0, _ => false);
            Assert.Equal(size, overflow.UnusedBytes);
            Assert.Equal(2, overflow.ToDelete.Count);
            foreach (var version in overflow.ToDelete)
                await _service.DeleteVersionAsync(version.ModId, version.Version, tempStorage);

            var sizeAfter = await _service.GetCacheSizeAsync(tempStorage);
            Assert.Equal(0, sizeAfter);
        }
        finally
        {
            if (Directory.Exists(tempStorage)) Directory.Delete(tempStorage, true);
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    private async Task ArchiveAsync(string root, string id, params string[] versions)
    {
        var folder = Path.Combine(root, "mod");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "data.bin"), new byte[1000]);
        foreach (var version in versions)
        {
            await _service.ArchiveCurrentVersionAsync(
                new ModInfo { Id = id, Version = version, FolderPath = folder }, root);
            await Task.Delay(20); // Distinct archive dates
        }
    }

    private async Task<string[]> VersionsAsync(string root, string id) =>
        (await _service.GetVersionHistoryAsync(id, root)).Select(v => v.Version).ToArray();

    [Fact]
    public async Task FindOverflowAsync_LeavesOutUsedVersions_AndCountsOnlyUnusedOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        try
        {
            await ArchiveAsync(root, "Mod A", "1.0", "2.0", "3.0");
            var one = await _service.GetCacheSizeAsync(root) / 3;

            // Two unused versions fit, although all three together are over the limit
            Assert.Empty((await _service.FindOverflowAsync(root, one * 2, v => v.Version == "1.0")).ToDelete);

            var overflow = await _service.FindOverflowAsync(root, one, v => v.Version == "1.0");
            Assert.Equal("2.0", Assert.Single(overflow.ToDelete).Version);
            Assert.Equal(["3.0", "2.0", "1.0"], await VersionsAsync(root, "Mod A"));
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ArchivingAVersionAgain_MakesItTheNewest()
    {
        var root = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        try
        {
            await ArchiveAsync(root, "ModA", "1.0", "2.0", "1.0");
            Assert.Equal(["1.0", "2.0"], await VersionsAsync(root, "ModA"));

            var one = await _service.GetCacheSizeAsync(root) / 2;
            var overflow = await _service.FindOverflowAsync(root, one, _ => false);
            Assert.Equal("2.0", Assert.Single(overflow.ToDelete).Version);
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task DeletePlaceholderVersionsAsync_DeletesOnlyArchivesWithoutModFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "Storage_" + Guid.NewGuid());
        var stub = Path.Combine(root, "stub");
        var mod = Path.Combine(root, "real");
        Directory.CreateDirectory(stub);
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(stub, "placeholder.json"), "{}");
        File.WriteAllText(Path.Combine(mod, "placeholder.json"), "{}");
        File.WriteAllText(Path.Combine(mod, "Info.json"), "{}");
        try
        {
            await _service.ArchiveCurrentVersionAsync(new ModInfo { Id = "Mod A", Version = "0.0.0", FolderPath = stub }, root);
            await _service.ArchiveCurrentVersionAsync(new ModInfo { Id = "Mod A", Version = "1.0", FolderPath = mod }, root);

            Assert.Equal(1, await _service.DeletePlaceholderVersionsAsync(root));

            Assert.Equal(["1.0"], await VersionsAsync(root, "Mod A"));
            Assert.NotNull(await _service.GetVersionArchivePathAsync("Mod A", "1.0", root));
            Assert.Single(Directory.GetFiles(Path.Combine(root, "versions"), "*.zip", SearchOption.AllDirectories));
        }
        finally
        {
            TestData.DeleteDirectory(root);
        }
    }
}
