using System.Collections.Concurrent;
using DVModManager.Helpers;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class ModDiscoveryServiceTests
{
    private readonly ModDiscoveryService _service;

    public ModDiscoveryServiceTests()
    {
        _service = new ModDiscoveryService(NullLogger<ModDiscoveryService>.Instance);
    }

    [Fact]
    public async Task ScanAllModsAsync_DiscoversActiveAndInactiveMods()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var activeModsDir = Path.Combine(tempGamePath, "Mods");
        var inactiveModsDir = Path.Combine(tempGamePath, "Mods.inactive");

        Directory.CreateDirectory(Path.Combine(activeModsDir, "ModA"));
        File.WriteAllText(Path.Combine(activeModsDir, "ModA", "Info.json"),
            """{"Id": "ModA", "DisplayName": "Mod A", "Version": "1.0.0"}""");

        Directory.CreateDirectory(Path.Combine(inactiveModsDir, "ModB"));
        File.WriteAllText(Path.Combine(inactiveModsDir, "ModB", "Info.json"),
            """{"Id": "ModB", "DisplayName": "Mod B", "Version": "2.0.0"}""");

        // Staging folder that should be ignored
        Directory.CreateDirectory(Path.Combine(activeModsDir, ".staging"));

        try
        {
            var mods = await _service.ScanAllModsAsync(tempGamePath);

            Assert.Equal(2, mods.Count);

            var modA = Assert.Single(mods, m => m.Id == "ModA");
            Assert.True(modA.IsActive);
            Assert.Equal(ModState.Active, modA.State);
            Assert.True(modA.HasMetadata);

            var modB = Assert.Single(mods, m => m.Id == "ModB");
            Assert.False(modB.IsActive);
            Assert.Equal(ModState.Inactive, modB.State);
            Assert.True(modB.HasMetadata);
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task ParseModInfoAsync_ReadsTheMultiplayerCompatibility()
    {
        var tempModDir = Path.Combine(Path.GetTempPath(), "MpMod_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);
        File.WriteAllText(Path.Combine(tempModDir, "Info.json"),
            """{"Id": "DVModProfiles", "Version": "1.2.0", "MultiplayerCompatibility": "Client"}""");

        try
        {
            var modInfo = await _service.ParseModInfoAsync(tempModDir, isActive: true);

            Assert.NotNull(modInfo);
            Assert.Equal("Client", modInfo.MultiplayerCompatibility);
            Assert.Equal(MultiplayerCompatibility.Client, MultiplayerCompatibilityRules.Classify(modInfo, null));
        }
        finally
        {
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    [Fact]
    public async Task ParseModInfoAsync_WhenInfoJsonMissing_SetsNoMetadata()
    {
        var tempModDir = Path.Combine(Path.GetTempPath(), "OrphanMod_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);

        try
        {
            var modInfo = await _service.ParseModInfoAsync(tempModDir, isActive: true);

            Assert.NotNull(modInfo);
            Assert.False(modInfo.HasMetadata);
            Assert.Equal(ModState.NoMetadata, modInfo.State);
            Assert.Equal(Path.GetFileName(tempModDir), modInfo.Id);
        }
        finally
        {
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    [Fact]
    public async Task ScanAllModsAsync_ReadsPlaceholderFromProfileEntry()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        Directory.CreateDirectory(modsDir);

        try
        {
            var created = await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry
            {
                ModId = "C62AK", DisplayName = "CR C62AK", NexusModId = 1638,
                Version = "1.0.2", IsActive = true,
                HomePageUrl = "https://www.nexusmods.com/derailvalley/mods/1638"
            });
            Assert.True(created);

            var mods = await _service.ScanAllModsAsync(tempGamePath);

            var mod = Assert.Single(mods);
            Assert.Equal("C62AK", mod.Id);
            Assert.Equal("1.0.2", mod.Version);
            Assert.True(mod.IsPlaceholder);
            Assert.True(mod.IsActive);
            Assert.Equal(ModState.Placeholder, mod.State);
            Assert.Equal("https://www.nexusmods.com/derailvalley/mods/1638", mod.HomePage);
            Assert.Equal("CR C62AK", mod.DisplayName);
            Assert.Equal(1638, mod.NexusModId);
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task ScanAllModsAsync_RemovesPlaceholderOnceRealModIsInstalled()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        var inactiveDir = Path.Combine(tempGamePath, "Mods.inactive");
        Directory.CreateDirectory(modsDir);

        // Real mod installed under a different folder name than the placeholder.
        Directory.CreateDirectory(Path.Combine(inactiveDir, "OtherFolder"));
        File.WriteAllText(Path.Combine(inactiveDir, "OtherFolder", "Info.json"),
            """{"Id": "ModA", "Version": "1.0.0"}""");

        // Real mod installed over its placeholder folder; the installer carries the file over.
        Directory.CreateDirectory(Path.Combine(modsDir, "ModB"));
        File.WriteAllText(Path.Combine(modsDir, "ModB", "Info.json"), """{"Id": "ModB", "Version": "1.0.0"}""");
        File.WriteAllText(Path.Combine(modsDir, "ModB", ModPlaceholder.FileName), """{"ModId": "ModB"}""");

        try
        {
            await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "ModA", IsActive = true });

            var mods = await _service.ScanAllModsAsync(tempGamePath);

            Assert.Equal(2, mods.Count);
            Assert.All(mods, m => Assert.False(m.IsPlaceholder));
            Assert.False(Directory.Exists(Path.Combine(modsDir, "ModA")));
            Assert.False(File.Exists(Path.Combine(modsDir, "ModB", ModPlaceholder.FileName)));
            Assert.True(File.Exists(Path.Combine(modsDir, "ModB", "Info.json")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task CreatePlaceholder_NeverTouchesExistingFolder()
    {
        var modsDir = Path.Combine(Path.GetTempPath(), "Mods_" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(modsDir, "ModA"));

        try
        {
            var created = await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "ModA" });
            var unsafeCreated = await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "..\\evil" });

            Assert.False(created);
            Assert.False(unsafeCreated);
            Assert.False(File.Exists(Path.Combine(modsDir, "ModA", ModPlaceholder.FileName)));
        }
        finally
        {
            if (Directory.Exists(modsDir)) Directory.Delete(modsDir, true);
        }
    }

    [Fact]
    public async Task ParseModInfoAsync_WhenInfoJsonCorrupt_FallsBackGracefully()
    {
        var tempModDir = Path.Combine(Path.GetTempPath(), "CorruptMod_" + Guid.NewGuid());
        Directory.CreateDirectory(tempModDir);
        File.WriteAllText(Path.Combine(tempModDir, "Info.json"), "{ invalid json ");

        try
        {
            var modInfo = await _service.ParseModInfoAsync(tempModDir, isActive: false);

            Assert.NotNull(modInfo);
            Assert.False(modInfo.HasMetadata);
            Assert.Equal(ModState.NoMetadata, modInfo.State);
        }
        finally
        {
            if (Directory.Exists(tempModDir)) Directory.Delete(tempModDir, true);
        }
    }

    [Fact]
    public async Task OnFileSystemChange_RapidChanges_DebouncesToSingleModsChanged()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Debounce_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        var fires = 0;
        _service.ModsChanged += (_, _) => Interlocked.Increment(ref fires);

        try
        {
            for (var i = 0; i < 20; i++)
            {
                _service.OnFileSystemChange(this,
                    new FileSystemEventArgs(WatcherChangeTypes.Created, tempDir, $"mod{i}"));
                await Task.Delay(10);
            }

            // Debounce window is 500ms after the last change. Shared CI runners can
            // delay the timer well past that, so poll for the first fire instead of
            // relying on a fixed sleep.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref fires) == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            // Then outlast another full debounce window to catch any extra fire.
            await Task.Delay(700);

            Assert.Equal(1, Volatile.Read(ref fires));
        }
        finally
        {
            _service.Dispose();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task OnFileSystemChange_ConcurrentCallbacks_NeverThrow()
    {
        // Regression for the fatal ObjectDisposedException: FileSystemWatcher
        // callbacks run on thread-pool threads and used to dispose the previous
        // debounce CTS while a concurrent callback was still reading its Token.
        var tempDir = Path.Combine(Path.GetTempPath(), "Race_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        var errors = new ConcurrentQueue<Exception>();

        try
        {
            var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < 2000; i++)
                {
                    try
                    {
                        _service.OnFileSystemChange(this,
                            new FileSystemEventArgs(WatcherChangeTypes.Created, tempDir, "mod" + i));
                    }
                    catch (Exception ex)
                    {
                        errors.Enqueue(ex);
                    }
                }
            })).ToArray();

            await Task.WhenAll(workers);
            Assert.Empty(errors);
        }
        finally
        {
            _service.Dispose();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task OnFileSystemChange_RacingDispose_NeverThrows()
    {
        // Shutdown is the other path that used to dispose a CTS another thread
        // was still using (ObjectDisposedException on the watcher's IO thread).
        var tempDir = Path.Combine(Path.GetTempPath(), "DisposeRace_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        var errors = new ConcurrentQueue<Exception>();

        try
        {
            var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < 2000; i++)
                {
                    try
                    {
                        _service.OnFileSystemChange(this,
                            new FileSystemEventArgs(WatcherChangeTypes.Changed, tempDir, "f" + i));
                    }
                    catch (Exception ex)
                    {
                        errors.Enqueue(ex);
                    }
                }
            })).ToArray();

            var disposeTask = Task.Run(() =>
            {
                try { _service.Dispose(); }
                catch (Exception ex) { errors.Enqueue(ex); }
            });

            await Task.WhenAll(workers.Append(disposeTask));
            Assert.Empty(errors);
        }
        finally
        {
            _service.Dispose();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Dispose_CancelsPendingDebounce()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "PendingDebounce_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        var fires = 0;
        _service.ModsChanged += (_, _) => Interlocked.Increment(ref fires);

        try
        {
            _service.OnFileSystemChange(this,
                new FileSystemEventArgs(WatcherChangeTypes.Created, tempDir, "mod"));
            await Task.Delay(50); // well within the 500ms debounce window

            _service.Dispose();
            await Task.Delay(800);

            Assert.Equal(0, Volatile.Read(ref fires));
        }
        finally
        {
            _service.Dispose();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task StartWatching_ExternalFolderChange_RaisesModsChanged()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());

        var fires = 0;
        _service.ModsChanged += (_, _) => Interlocked.Increment(ref fires);

        try
        {
            _service.StartWatching(tempGamePath);
            Directory.CreateDirectory(Path.Combine(tempGamePath, "Mods", "NewMod"));

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (Volatile.Read(ref fires) == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            Assert.True(Volatile.Read(ref fires) >= 1,
                "ModsChanged was not raised for an external folder change");
        }
        finally
        {
            _service.Dispose();
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task ScanAllModsAsync_APlaceholderHoldingSettingsIsStillAPlaceholder()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");

        try
        {
            await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "ModA", IsActive = true });
            // Written the way a modpack import writes settings for a mod that is not installed.
            var result = new ProfileService(NullLogger<ProfileService>.Instance).WriteModSettings(
                new Dictionary<string, byte[]> { ["ModA"] = "<Settings />"u8.ToArray() },
                new Dictionary<string, string> { ["ModA"] = Path.Combine(modsDir, "ModA") },
                new HashSet<string> { "ModA" });

            var mod = Assert.Single(await _service.ScanAllModsAsync(tempGamePath));

            Assert.Equal(["ModA"], result.Written);
            Assert.Equal("<Settings />", File.ReadAllText(Path.Combine(modsDir, "ModA", "Settings.xml")));
            Assert.True(mod.IsPlaceholder);
            Assert.Equal("ModA", mod.Id);
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task ScanAllModsAsync_MovesPlaceholderSettingsToTheModInstalledElsewhere()
    {
        var tempGamePath = Path.Combine(Path.GetTempPath(), "Game_" + Guid.NewGuid());
        var modsDir = Path.Combine(tempGamePath, "Mods");
        var installedDir = Path.Combine(tempGamePath, "Mods.inactive", "OtherFolder");
        Directory.CreateDirectory(installedDir);
        File.WriteAllText(Path.Combine(installedDir, "Info.json"), """{"Id": "ModA", "Version": "1.0.0"}""");

        try
        {
            await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "ModA", IsActive = true });
            File.WriteAllText(Path.Combine(modsDir, "ModA", "Settings.xml"), "<Settings>imported</Settings>");

            var mod = Assert.Single(await _service.ScanAllModsAsync(tempGamePath));

            Assert.False(mod.IsPlaceholder);
            Assert.False(Directory.Exists(Path.Combine(modsDir, "ModA")));
            Assert.Equal("<Settings>imported</Settings>", File.ReadAllText(Path.Combine(installedDir, "Settings.xml")));
        }
        finally
        {
            if (Directory.Exists(tempGamePath)) Directory.Delete(tempGamePath, true);
        }
    }

    [Fact]
    public async Task RemovePlaceholder_DeletesItsImportedSettingsButNotARealModsSettings()
    {
        var modsDir = Path.Combine(Path.GetTempPath(), "Mods_" + Guid.NewGuid());

        try
        {
            await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "Unused" });
            File.WriteAllText(Path.Combine(modsDir, "Unused", "Settings.xml"), "<Settings />");
            File.WriteAllText(Path.Combine(modsDir, "Unused", "Settings.xml.bak-20260101-000000"), "<Settings />");

            await ModPlaceholder.CreateAsync(modsDir, new ProfileModEntry { ModId = "Real" });
            File.WriteAllText(Path.Combine(modsDir, "Real", "Info.json"), """{"Id": "Real"}""");
            File.WriteAllText(Path.Combine(modsDir, "Real", "Settings.xml"), "<Settings />");

            ModPlaceholder.Remove(Path.Combine(modsDir, "Unused"));
            ModPlaceholder.Remove(Path.Combine(modsDir, "Real"));

            Assert.False(Directory.Exists(Path.Combine(modsDir, "Unused")));
            Assert.True(File.Exists(Path.Combine(modsDir, "Real", "Settings.xml")));
            Assert.False(File.Exists(Path.Combine(modsDir, "Real", ModPlaceholder.FileName)));
        }
        finally
        {
            if (Directory.Exists(modsDir)) Directory.Delete(modsDir, true);
        }
    }
}
