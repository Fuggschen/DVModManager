using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class ProfileServiceTests
{
    private readonly ProfileService _service;

    public ProfileServiceTests()
    {
        _service = new ProfileService(NullLogger<ProfileService>.Instance);
    }

    [Fact]
    public async Task Save_Get_And_DeleteProfileAsync_WorkCorrectly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var profile = new ModProfile
            {
                Name = "MyTestProfile",
                Mods =
                [
                    new ProfileModEntry { ModId = "Mod1", IsActive = true, Version = "1.0.0" },
                    new ProfileModEntry { ModId = "Mod2", IsActive = false, Version = "2.1.0" }
                ]
            };

            await _service.SaveProfileAsync(profile, tempDir);

            var retrieved = await _service.GetProfileAsync("MyTestProfile", tempDir);
            Assert.NotNull(retrieved);
            Assert.Equal("MyTestProfile", retrieved.Name);
            Assert.Equal(2, retrieved.Mods.Count);

            var allProfiles = await _service.GetProfilesAsync(tempDir);
            Assert.Single(allProfiles);

            await _service.DeleteProfileAsync("MyTestProfile", tempDir);
            var afterDelete = await _service.GetProfileAsync("MyTestProfile", tempDir);
            Assert.Null(afterDelete);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task GetUniqueProfileNameAsync_GeneratesIndexedNamesWhenDuplicatesExist()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var unique1 = await _service.GetUniqueProfileNameAsync("Default", tempDir);
            Assert.Equal("Default", unique1);

            await _service.SaveProfileAsync(new ModProfile { Name = "Default" }, tempDir);

            var unique2 = await _service.GetUniqueProfileNameAsync("Default", tempDir);
            Assert.Equal("Default (2)", unique2);

            await _service.SaveProfileAsync(new ModProfile { Name = "Default (2)" }, tempDir);

            var unique3 = await _service.GetUniqueProfileNameAsync("Default", tempDir);
            Assert.Equal("Default (3)", unique3);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task RenameProfileAsync_MovesTheFileAndKeepsTheMods()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var created = new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc);
            await _service.SaveProfileAsync(new ModProfile
            {
                Name = "Old",
                CreatedAt = created,
                Mods = [new ProfileModEntry { ModId = "Mod1", IsActive = true, Version = "1.0.0" }]
            }, tempDir);

            await _service.RenameProfileAsync("Old", "New", tempDir);

            Assert.Equal("New.json", Path.GetFileName(Directory.GetFiles(tempDir).Single()));
            var renamed = await _service.GetProfileAsync("New", tempDir);
            Assert.NotNull(renamed);
            Assert.Equal("New", renamed.Name);
            Assert.Equal(created, renamed.CreatedAt);
            Assert.Equal("Mod1", Assert.Single(renamed.Mods).ModId);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task RenameProfileAsync_ToANameThatOnlyDiffersInCase_Refuses()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            await _service.SaveProfileAsync(new ModProfile { Name = "Freight" }, tempDir);

            await Assert.ThrowsAsync<IOException>(() => _service.RenameProfileAsync("Freight", "freight", tempDir));

            // File.Exists ignores case on Windows, so the stored file name is compared directly.
            var file = Directory.GetFiles(tempDir).Single();
            Assert.Equal("Freight.json", Path.GetFileName(file));
            Assert.Equal("Freight", (await _service.GetProfileAsync("Freight", tempDir))!.Name);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("Target")]
    [InlineData("target")]
    public async Task RenameProfileAsync_ToATakenName_RefusesAndKeepsBothProfiles(string newName)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            await _service.SaveProfileAsync(new ModProfile
            {
                Name = "Source",
                Mods = [new ProfileModEntry { ModId = "FromSource" }]
            }, tempDir);
            await _service.SaveProfileAsync(new ModProfile
            {
                Name = "Target",
                Mods = [new ProfileModEntry { ModId = "FromTarget" }]
            }, tempDir);

            await Assert.ThrowsAsync<IOException>(() => _service.RenameProfileAsync("Source", newName, tempDir));

            Assert.Equal(["Source.json", "Target.json"],
                Directory.GetFiles(tempDir).Select(Path.GetFileName).Order());
            var profiles = await _service.GetProfilesAsync(tempDir);
            Assert.Equal("FromSource", Assert.Single(profiles.Single(p => p.Name == "Source").Mods).ModId);
            Assert.Equal("FromTarget", Assert.Single(profiles.Single(p => p.Name == "Target").Mods).ModId);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RenameProfileAsync_WithAnEmptyName_LeavesTheProfileAlone(string newName)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            await _service.SaveProfileAsync(new ModProfile { Name = "Kept" }, tempDir);

            await Assert.ThrowsAsync<ArgumentException>(() => _service.RenameProfileAsync("Kept", newName, tempDir));

            Assert.Equal("Kept.json", Path.GetFileName(Directory.GetFiles(tempDir).Single()));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task RenameProfileAsync_OfAMissingProfile_Throws()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => _service.RenameProfileAsync("Gone", "New", tempDir));
            Assert.Empty(Directory.GetFiles(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ProfileExistsAsync_MatchesStoredProfileByName()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            Assert.False(await _service.ProfileExistsAsync("Default", tempDir));

            await _service.SaveProfileAsync(new ModProfile { Name = "Default" }, tempDir);

            Assert.True(await _service.ProfileExistsAsync("Default", tempDir));
            Assert.False(await _service.ProfileExistsAsync("Other", tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ComputeDiff_TreatsPlaceholderAsNotInstalled()
    {
        var profile = new ModProfile
        {
            Mods =
            [
                new ProfileModEntry { ModId = "ModWithLink", IsActive = true, Version = "1.0.0", HomePageUrl = "https://nexusmods.com/x" }
            ]
        };
        var currentMods = new List<ModInfo>
        {
            new() { Id = "ModWithLink", IsActive = true, Version = "1.0.0", IsPlaceholder = true },
            new() { Id = "LeftoverPlaceholder", IsActive = true, Version = "1.0.0", IsPlaceholder = true }
        };

        var diff = _service.ComputeDiff(profile, currentMods);

        Assert.Equal("ModWithLink", Assert.Single(diff.ToDownload).ModId);
        Assert.Empty(diff.ToActivate);
        Assert.Empty(diff.ToDeactivate);
        Assert.Empty(diff.ToRollback);
    }

    [Fact]
    public void ComputeDiff_ComputesActivationsDeactivationsRollbacksAndDownloads()
    {
        var profile = new ModProfile
        {
            Name = "TargetProfile",
            Mods =
            [
                new ProfileModEntry { ModId = "ModToActivate", IsActive = true, Version = "1.0.0" },
                new ProfileModEntry { ModId = "ModToDeactivate", IsActive = false, Version = "1.0.0" },
                new ProfileModEntry { ModId = "ModToRollback", IsActive = true, Version = "1.0.0" },
                new ProfileModEntry { ModId = "ModToRedownload", IsActive = true, Version = "1.0.0", RepositoryUrl = "https://example.com/repo" },
                new ProfileModEntry { ModId = "ModToDownload", IsActive = true, Version = "1.0.0", RepositoryUrl = "https://example.com/repo" }
            ]
        };

        var currentMods = new List<ModInfo>
        {
            new() { Id = "ModToActivate", IsActive = false, Version = "1.0.0" },
            new() { Id = "ModToDeactivate", IsActive = true, Version = "1.0.0" },
            new() { Id = "ModNotInProfile", IsActive = true, Version = "1.0.0" },
            new() { Id = "ModToRollback", IsActive = true, Version = "2.0.0" },
            new() { Id = "ModToRedownload", IsActive = true, Version = "2.0.0" }
        };

        var diff = _service.ComputeDiff(profile, currentMods);

        // ToActivate: ModToActivate
        Assert.Contains(diff.ToActivate, m => m == "ModToActivate");

        // ToDeactivate: ModToDeactivate AND ModNotInProfile
        Assert.Contains(diff.ToDeactivate, m => m == "ModToDeactivate");
        Assert.Contains(diff.ToDeactivate, m => m == "ModNotInProfile");

        // ToRollback: ModToRollback
        Assert.Contains(diff.ToRollback, r => r.ModId == "ModToRollback" && r.ToVersion == "1.0.0");

        // ToRedownload: ModToRedownload
        Assert.Contains(diff.ToRedownload, r => r.ModId == "ModToRedownload" && r.Version == "1.0.0");

        // ToDownload: ModToDownload
        Assert.Contains(diff.ToDownload, d => d.ModId == "ModToDownload");
    }

    [Fact]
    public void ComputeDiff_TreatsVPrefixAndCaseAsSameVersion()
    {
        var profile = new ModProfile
        {
            Name = "TargetProfile",
            Mods =
            [
                new ProfileModEntry { ModId = "PrefixedMod", IsActive = true, Version = "v1.4.0", RepositoryUrl = "https://example.com/repo" },
                new ProfileModEntry { ModId = "BetaMod", IsActive = true, Version = "0.93.0-BETA.4", RepositoryUrl = "https://example.com/repo" }
            ]
        };
        var currentMods = new List<ModInfo>
        {
            new() { Id = "PrefixedMod", IsActive = true, Version = "1.4.0" },
            new() { Id = "BetaMod", IsActive = true, Version = "0.93.0-beta.4" }
        };

        var diff = _service.ComputeDiff(profile, currentMods);

        Assert.Empty(diff.ToRedownload);
        Assert.Empty(diff.ToRollback);
    }

    [Fact]
    public void BuildApplyOverview_GroupsChangesAndListsModsThatCannotBeDownloaded()
    {
        var profile = new ModProfile
        {
            Mods =
            [
                new ProfileModEntry { ModId = "ToActivate", Version = "1.0.0", IsActive = true },
                new ProfileModEntry { ModId = "FromGitHub", DisplayName = "GitHub Mod", Version = "2.0.0", IsActive = true, RepositoryUrl = "https://github.com/a/b" },
                new ProfileModEntry { ModId = "WrongVersion", Version = "1.0.0", IsActive = true, RepositoryUrl = "https://github.com/a/c" },
                new ProfileModEntry { ModId = "NexusOnly", DisplayName = "Nexus Mod", Version = "3.0.0", IsActive = true, HomePageUrl = "https://www.nexusmods.com/derailvalley/mods/42" },
                new ProfileModEntry { ModId = "StoredNexusId", IsActive = true, NexusModId = 7, HomePageUrl = "https://example.com/mod" },
                new ProfileModEntry { ModId = "NoLink", IsActive = true },
                new ProfileModEntry { ModId = "InactiveMissing", IsActive = false }
            ]
        };
        var currentMods = new List<ModInfo>
        {
            new() { Id = "ToActivate", DisplayName = "Activate Me", IsActive = false, Version = "1.0.0" },
            new() { Id = "WrongVersion", IsActive = true, Version = "1.2.0" },
            new() { Id = "NotInProfile", IsActive = true, Version = "1.0.0" },
            new() { Id = "NoLink", IsActive = true, IsPlaceholder = true }
        };

        var diff = _service.ComputeDiff(profile, currentMods);
        var overview = _service.BuildApplyOverview(profile, diff, currentMods);

        Assert.Equal("Activate Me", Assert.Single(overview.Activate).DisplayName);
        Assert.Equal("NotInProfile", Assert.Single(overview.Deactivate).ModId);
        Assert.Equal("GitHub Mod", Assert.Single(overview.Download).DisplayName);

        var change = Assert.Single(overview.VersionSwitches);
        Assert.Equal(("WrongVersion", "1.2.0", "1.0.0"), (change.ModId, change.FromVersion, change.ToVersion));

        Assert.Equal(["NexusOnly", "StoredNexusId", "NoLink"], overview.NotFound.Select(m => m.ModId));
        var nexus = overview.NotFound[0];
        Assert.Equal("Nexus Mod", nexus.DisplayName);
        Assert.Equal("https://www.nexusmods.com/derailvalley/mods/42", nexus.PageUrl);
        Assert.True(nexus.IsNexusPage);
        // A stored Nexus id wins over a non-Nexus homepage.
        Assert.Equal("https://www.nexusmods.com/derailvalley/mods/7", overview.NotFound[1].PageUrl);
        Assert.Null(overview.NotFound[2].PageUrl);
        Assert.True(overview.NotFound[2].HasPlaceholder);
        Assert.True(overview.HasWork);
    }

    [Fact]
    public void BuildApplyOverview_MissingModWithPlaceholderAloneIsNoWork()
    {
        var profile = new ModProfile
        {
            Mods = [new ProfileModEntry { ModId = "NoLink", IsActive = true }]
        };
        var currentMods = new List<ModInfo>
        {
            new() { Id = "NoLink", IsActive = true, IsPlaceholder = true }
        };

        var overview = _service.BuildApplyOverview(profile, _service.ComputeDiff(profile, currentMods), currentMods);

        Assert.Single(overview.NotFound);
        Assert.False(overview.HasWork);
    }

    [Fact]
    public async Task ReadModpackProfile_ReadsTheProfileOfAnExportedZip()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "Modpack_" + Guid.NewGuid());
        var modDir = Path.Combine(tempDir, "Game", "Mods", "Mod1");
        Directory.CreateDirectory(modDir);
        File.WriteAllText(Path.Combine(modDir, "Info.json"), """{ "Id": "Mod1", "Version": "1.0.0" }""");

        try
        {
            var profile = new ModProfile
            {
                Name = "Exported",
                Mods = [new ProfileModEntry { ModId = "Mod1", IsActive = true, Version = "1.0.0" }]
            };
            var zipPath = Path.Combine(tempDir, "Exported.zip");
            await _service.ExportProfileAsZipAsync(profile, Path.Combine(tempDir, "Game"), zipPath);

            var read = _service.ReadModpackProfile(zipPath);

            Assert.NotNull(read);
            Assert.Equal("Exported", read.Name);
            Assert.Equal("Mod1", Assert.Single(read.Mods).ModId);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("Mod1/Info.json", """{ "Id": "Mod1", "Version": "1.0.0" }""")]
    [InlineData("profile.json", """{ "Theme": "dark" }""")]
    [InlineData("profile.json", "not json")]
    public void ReadModpackProfile_ReturnsNullForOtherZips(string entryName, string content)
    {
        var zipPath = Path.Combine(Path.GetTempPath(), "NotModpack_" + Guid.NewGuid() + ".zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry(entryName).Open()))
            writer.Write(content);

        try
        {
            Assert.Null(_service.ReadModpackProfile(zipPath));
        }
        finally
        {
            File.Delete(zipPath);
        }
    }

    [Fact]
    public void ReadModpackProfile_ReturnsNullForAFileThatIsNotAZip()
    {
        var path = Path.Combine(Path.GetTempPath(), "NotAZip_" + Guid.NewGuid() + ".zip");
        File.WriteAllText(path, "plain text");

        try
        {
            Assert.Null(_service.ReadModpackProfile(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ExportProfileAsZipAsync_WithBundledSubset_WritesOnlyThoseModsButListsAll()
    {
        var tempDir = NewTempDir("PartialPack_");
        var gamePath = Path.Combine(tempDir, "Game");
        CreateMod(Path.Combine(gamePath, "Mods"), "Custom");
        CreateMod(Path.Combine(gamePath, "Mods"), "FromGitHub");
        try
        {
            var profile = new ModProfile
            {
                Name = "Partial",
                Mods =
                [
                    new ProfileModEntry { ModId = "Custom", IsActive = true },
                    new ProfileModEntry { ModId = "FromGitHub", IsActive = true, RepositoryUrl = "https://github.com/o/r" }
                ]
            };
            var zipPath = Path.Combine(tempDir, "Partial.zip");

            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath,
                bundledModIds: new HashSet<string>(["custom"], StringComparer.OrdinalIgnoreCase));

            var modEntries = ReadZip(zipPath).Keys.Where(k => k.StartsWith("mods/")).ToList();
            Assert.Equal(["mods/Custom/Info.json"], modEntries);
            Assert.True(_service.ModpackBundlesMods(zipPath));
            Assert.Equal(["Custom", "FromGitHub"], _service.ReadModpackProfile(zipPath)!.Mods.Select(m => m.ModId));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ExportProfileAsZipAsync_WithEmptySelection_BundlesNoMods()
    {
        var tempDir = NewTempDir("EmptyPack_");
        var gamePath = Path.Combine(tempDir, "Game");
        CreateMod(Path.Combine(gamePath, "Mods"), "Custom");
        try
        {
            var profile = new ModProfile { Name = "Empty", Mods = [new ProfileModEntry { ModId = "Custom" }] };
            var zipPath = Path.Combine(tempDir, "Empty.zip");

            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath, includeMods: false,
                bundledModIds: new HashSet<string>());

            Assert.False(_service.ModpackBundlesMods(zipPath));
            Assert.Single(_service.ReadModpackProfile(zipPath)!.Mods);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetZipExportCandidates_SelectsInstalledModsWithoutAGitHubLink()
    {
        var tempDir = NewTempDir("Candidates_");
        var gamePath = Path.Combine(tempDir, "Game");
        CreateMod(Path.Combine(gamePath, "Mods"), "Custom");
        CreateMod(Path.Combine(gamePath, "Mods"), "NexusOnly");
        CreateMod(Path.Combine(gamePath, "Mods.inactive"), "FromGitHub");
        try
        {
            var profile = new ModProfile
            {
                Mods =
                [
                    new ProfileModEntry { ModId = "Custom", DisplayName = "Custom Mod", Version = "1.0.0", IsActive = true },
                    new ProfileModEntry { ModId = "NexusOnly", IsActive = true, HomePageUrl = "https://www.nexusmods.com/derailvalley/mods/1" },
                    new ProfileModEntry { ModId = "FromGitHub", RepositoryUrl = "https://github.com/o/r" },
                    new ProfileModEntry { ModId = "Missing", IsActive = true }
                ]
            };

            var candidates = _service.GetZipExportCandidates(profile, gamePath).ToDictionary(c => c.ModId);

            Assert.True(candidates["Custom"].SelectedByDefault);
            Assert.Equal("Custom Mod", candidates["Custom"].DisplayName);
            // A Nexus page needs a manual download, so it counts as no download link.
            Assert.True(candidates["NexusOnly"].SelectedByDefault);
            Assert.Equal("NexusOnly", candidates["NexusOnly"].DisplayName);
            Assert.True(candidates["FromGitHub"].IsBundleable);
            Assert.False(candidates["FromGitHub"].SelectedByDefault);
            Assert.False(candidates["Missing"].IsBundleable);
            Assert.False(candidates["Missing"].SelectedByDefault);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ExportProfileAsZipAsync_FindsAModWhoseFolderNameDiffersFromItsId()
    {
        var tempDir = NewTempDir("FolderName_");
        var gamePath = Path.Combine(tempDir, "Game");
        var folder = Path.Combine(gamePath, "Mods", "Multiplayer-renamed");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Info.json"), """{ "Id": "Multiplayer", "Version": "0.1.16.0" }""");
        File.WriteAllText(Path.Combine(folder, "Multiplayer.dll"), "dll");
        try
        {
            var profile = new ModProfile
            {
                Name = "MP",
                Mods = [new ProfileModEntry { ModId = "Multiplayer", Version = "0.1.16.0", IsActive = true }]
            };

            Assert.True(_service.GetZipExportCandidates(profile, gamePath).Single().IsBundleable);

            var zipPath = Path.Combine(tempDir, "mp.zip");
            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath);

            Assert.Contains("mods/Multiplayer/Multiplayer.dll", ReadZip(zipPath).Keys);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ListBundledModFolders_OfAPartialPack_ReturnsOnlyTheBundledMods()
    {
        var tempDir = NewTempDir("PartialImport_");
        var gamePath = Path.Combine(tempDir, "Game");
        CreateMod(Path.Combine(gamePath, "Mods"), "Custom");
        CreateMod(Path.Combine(gamePath, "Mods"), "FromGitHub");
        try
        {
            var profile = new ModProfile
            {
                Name = "Partial",
                Mods =
                [
                    new ProfileModEntry { ModId = "Custom", IsActive = true },
                    new ProfileModEntry { ModId = "FromGitHub", IsActive = true, RepositoryUrl = "https://github.com/o/r" }
                ]
            };
            var zipPath = Path.Combine(tempDir, "Partial.zip");
            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath,
                bundledModIds: new HashSet<string>(["Custom"]));
            var extracted = Path.Combine(tempDir, "Extracted");
            System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, extracted);
            // A folder the profile does not list is never installed.
            Directory.CreateDirectory(Path.Combine(extracted, "mods", "Unlisted"));

            var folders = _service.ListBundledModFolders(extracted, _service.ReadModpackProfile(zipPath)!);

            Assert.Equal(["Custom"], folders.Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ListBundledModFolders_WithoutModsFolder_ReturnsNothing()
    {
        var tempDir = NewTempDir("NoMods_");
        try
        {
            var profile = new ModProfile { Mods = [new ProfileModEntry { ModId = "Custom" }] };
            Assert.Empty(_service.ListBundledModFolders(tempDir, profile));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CreateMod(string modsDir, string modId, string? settings = null)
    {
        var dir = Path.Combine(modsDir, modId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Info.json"), $$"""{ "Id": "{{modId}}", "Version": "1.0.0" }""");
        if (settings != null) File.WriteAllText(Path.Combine(dir, "Settings.xml"), settings);
    }

    private static Dictionary<string, string> ReadZip(string zipPath)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    [Fact]
    public async Task ExportProfileAsZipAsync_WithSettings_PrefersTheCompanionSnapshotOverTheModFolder()
    {
        var tempDir = NewTempDir("ExportSettings_");
        var gamePath = Path.Combine(tempDir, "Game");
        var modsDir = Path.Combine(gamePath, "Mods");
        CreateMod(modsDir, "Mod1", "live1");
        File.WriteAllText(Path.Combine(modsDir, "Mod1", "Settings.xml.bak-20260101-000000"), "old backup");
        CreateMod(Path.Combine(gamePath, "Mods.inactive"), "Mod2", "live2");
        CreateMod(modsDir, "Mod3");
        var snapshotDir = Path.Combine(modsDir, "DVModProfiles", "profiles");
        Directory.CreateDirectory(snapshotDir);
        File.WriteAllText(Path.Combine(snapshotDir, "My_Profile.json"),
            """{ "Name": "My:Profile", "Settings": { "Mod1": "snapshot1" } }""");
        CreateMod(modsDir, "DVModProfiles");
        File.WriteAllText(Path.Combine(modsDir, "DVModProfiles", "associations.json"), "{}");

        try
        {
            var profile = new ModProfile
            {
                Name = "My:Profile",
                Mods =
                [
                    new ProfileModEntry { ModId = "Mod1", IsActive = true },
                    new ProfileModEntry { ModId = "Mod2", IsActive = false },
                    new ProfileModEntry { ModId = "Mod3", IsActive = true },
                    new ProfileModEntry { ModId = "DVModProfiles", IsActive = true }
                ]
            };
            var zipPath = Path.Combine(tempDir, "out.zip");
            File.WriteAllText(zipPath, "an earlier export the save dialog agreed to replace");
            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath, includeMods: true, includeSettings: true);

            var entries = ReadZip(zipPath);
            Assert.Equal("snapshot1", entries["config/Mod1/Settings.xml"]);
            Assert.Equal("live2", entries["config/Mod2/Settings.xml"]);
            Assert.DoesNotContain("config/Mod3/Settings.xml", entries.Keys);
            Assert.Contains("mods/Mod1/Info.json", entries.Keys);
            Assert.DoesNotContain(entries.Keys, k => k.StartsWith("mods/") && k.Contains("Settings.xml"));
            // The companion's snapshots and save associations stay with this install.
            Assert.Contains("mods/DVModProfiles/Info.json", entries.Keys);
            Assert.DoesNotContain(entries.Keys, k => k.StartsWith("mods/DVModProfiles/profiles/"));
            Assert.DoesNotContain("mods/DVModProfiles/associations.json", entries.Keys);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ExportProfileAsZipAsync_WithoutSettings_LeavesEverySettingsFileOut()
    {
        var tempDir = NewTempDir("ExportNoSettings_");
        var gamePath = Path.Combine(tempDir, "Game");
        CreateMod(Path.Combine(gamePath, "Mods"), "Mod1", "live1");

        try
        {
            var profile = new ModProfile { Name = "P", Mods = [new ProfileModEntry { ModId = "Mod1", IsActive = true }] };
            var zipPath = Path.Combine(tempDir, "out.zip");
            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath);

            var entries = ReadZip(zipPath);
            Assert.Contains("mods/Mod1/Info.json", entries.Keys);
            Assert.DoesNotContain(entries.Keys, k => k.Contains("Settings.xml"));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ExportProfileAsZipAsync_SettingsOnly_StillImportsAsAProfile()
    {
        var tempDir = NewTempDir("ExportSettingsOnly_");
        var gamePath = Path.Combine(tempDir, "Game");
        CreateMod(Path.Combine(gamePath, "Mods"), "Mod1", "live1");

        try
        {
            var profile = new ModProfile { Name = "P", Mods = [new ProfileModEntry { ModId = "Mod1", IsActive = true }] };
            var zipPath = Path.Combine(tempDir, "out.zip");
            await _service.ExportProfileAsZipAsync(profile, gamePath, zipPath, includeMods: false, includeSettings: true);

            Assert.Equal(["config/Mod1/Settings.xml", "profile.json"], ReadZip(zipPath).Keys.Order());
            Assert.NotNull(_service.ReadModpackProfile(zipPath));
            Assert.False(_service.ModpackBundlesMods(zipPath));
            Assert.Equal("live1", System.Text.Encoding.UTF8.GetString(
                _service.ReadModpackSettings(zipPath, profile)["Mod1"]));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ReadModpackSettings_PrefersConfigAndDropsUnlistedUnsafeOrNestedEntries()
    {
        var zipPath = Path.Combine(Path.GetTempPath(), "PackSettings_" + Guid.NewGuid() + ".zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (name, content) in new[]
                     {
                         ("config/Mod1/Settings.xml", "config1"),
                         ("mods/Mod1/Settings.xml", "bundled1"),
                         ("mods/mod2/Settings.xml", "bundled2"),
                         ("mods/Mod3/Sub/Settings.xml", "nested3"),
                         ("config/Unlisted/Settings.xml", "unlisted"),
                         ("config/../Settings.xml", "escape")
                     })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        try
        {
            var profile = new ModProfile
            {
                Name = "P",
                Mods =
                [
                    new ProfileModEntry { ModId = "Mod1" },
                    new ProfileModEntry { ModId = "Mod2" },
                    new ProfileModEntry { ModId = "Mod3" },
                    new ProfileModEntry { ModId = ".." }
                ]
            };

            var settings = _service.ReadModpackSettings(zipPath, profile);

            Assert.Equal(["Mod1", "Mod2"], settings.Keys.Order());
            Assert.Equal("config1", System.Text.Encoding.UTF8.GetString(settings["Mod1"]));
            Assert.Equal("bundled2", System.Text.Encoding.UTF8.GetString(settings["Mod2"]));
        }
        finally
        {
            File.Delete(zipPath);
        }
    }

    [Fact]
    public void WriteModSettings_ReplacesOnlyTickedFilesAndBacksThemUp()
    {
        var tempDir = NewTempDir("WriteSettings_");
        var ticked = Path.Combine(tempDir, "Ticked");
        var unticked = Path.Combine(tempDir, "Unticked");
        var fresh = Path.Combine(tempDir, "Fresh");
        CreateMod(tempDir, "Ticked", "mine-ticked");
        CreateMod(tempDir, "Unticked", "mine-unticked");
        CreateMod(tempDir, "Fresh");

        try
        {
            byte[] Pack(string s) => System.Text.Encoding.UTF8.GetBytes(s);
            var settings = new Dictionary<string, byte[]>
            {
                ["Ticked"] = Pack("pack-ticked"),
                ["Unticked"] = Pack("pack-unticked"),
                ["Fresh"] = Pack("pack-fresh"),
                ["Missing"] = Pack("pack-missing")
            };
            var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Ticked"] = ticked, ["Unticked"] = unticked, ["Fresh"] = fresh
            };

            Assert.Equal(["Ticked", "Unticked"], _service.FindExistingSettings(settings.Keys, folders).Order());

            var result = _service.WriteModSettings(settings, folders,
                new HashSet<string>(["ticked"], StringComparer.OrdinalIgnoreCase));

            Assert.Equal(["Fresh", "Ticked"], result.Written.Order());
            Assert.Equal(["Unticked"], result.Kept);
            Assert.Equal(["Missing"], result.NotInstalled);
            Assert.Empty(result.Failed);

            Assert.Equal("pack-ticked", File.ReadAllText(Path.Combine(ticked, "Settings.xml")));
            var backup = Assert.Single(Directory.GetFiles(ticked, "Settings.xml.bak-*"));
            Assert.Matches(@"Settings\.xml\.bak-\d{8}-\d{6}$", backup);
            Assert.Equal("mine-ticked", File.ReadAllText(backup));

            Assert.Equal("mine-unticked", File.ReadAllText(Path.Combine(unticked, "Settings.xml")));
            Assert.Empty(Directory.GetFiles(unticked, "Settings.xml.bak-*"));
            Assert.Equal("pack-fresh", File.ReadAllText(Path.Combine(fresh, "Settings.xml")));
            Assert.Empty(Directory.GetFiles(fresh, "Settings.xml.bak-*"));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    /// <summary>A game folder with DVModProfiles installed; returns its snapshot folder.</summary>
    private static string CreateSnapshotDir(string gamePath)
    {
        var modsDir = Path.Combine(gamePath, "Mods");
        CreateMod(modsDir, "DVModProfiles");
        var snapshotDir = Path.Combine(modsDir, "DVModProfiles", "profiles");
        Directory.CreateDirectory(snapshotDir);
        return snapshotDir;
    }

    private static System.Text.Json.Nodes.JsonNode ReadJson(string path) =>
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;

    [Fact]
    public void RenameCompanionSnapshot_MovesTheFileAndSetsTheNameInside()
    {
        var tempDir = NewTempDir("SnapshotRename_");
        try
        {
            var snapshotDir = CreateSnapshotDir(tempDir);
            File.WriteAllText(Path.Combine(snapshotDir, "My_Profile.json"),
                """{ "Name": "My:Profile", "Settings": { "Mod1": "<xml/>" } }""");

            Assert.True(_service.RenameCompanionSnapshot(tempDir, "My:Profile", "Renamed"));

            var file = Directory.GetFiles(snapshotDir).Single();
            Assert.Equal("Renamed.json", Path.GetFileName(file));
            var json = ReadJson(file);
            Assert.Equal("Renamed", (string?)json["Name"]);
            Assert.Equal("<xml/>", (string?)json["Settings"]!["Mod1"]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void RenameCompanionSnapshot_ToANameThatOnlyDiffersInCase_Refuses()
    {
        var tempDir = NewTempDir("SnapshotCase_");
        try
        {
            var snapshotDir = CreateSnapshotDir(tempDir);
            File.WriteAllText(Path.Combine(snapshotDir, "Freight.json"), """{ "Name": "Freight", "Settings": {} }""");

            Assert.False(_service.RenameCompanionSnapshot(tempDir, "Freight", "freight"));

            var file = Directory.GetFiles(snapshotDir).Single();
            Assert.Equal("Freight.json", Path.GetFileName(file));
            Assert.Equal("Freight", (string?)ReadJson(file)["Name"]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("Target")]
    [InlineData("target")]
    public void RenameCompanionSnapshot_ToATakenName_RefusesAndKeepsBothSnapshots(string newName)
    {
        var tempDir = NewTempDir("SnapshotTaken_");
        try
        {
            var snapshotDir = CreateSnapshotDir(tempDir);
            File.WriteAllText(Path.Combine(snapshotDir, "Source.json"),
                """{ "Name": "Source", "Settings": { "Mod1": "from source" } }""");
            File.WriteAllText(Path.Combine(snapshotDir, "Target.json"),
                """{ "Name": "Target", "Settings": { "Mod1": "from target" } }""");

            Assert.False(_service.RenameCompanionSnapshot(tempDir, "Source", newName));

            Assert.Equal(["Source.json", "Target.json"],
                Directory.GetFiles(snapshotDir).Select(Path.GetFileName).Order());
            Assert.Equal("from source", (string?)ReadJson(Path.Combine(snapshotDir, "Source.json"))["Settings"]!["Mod1"]);
            Assert.Equal("from target", (string?)ReadJson(Path.Combine(snapshotDir, "Target.json"))["Settings"]!["Mod1"]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void RenameCompanionSnapshot_WithoutASnapshot_ChangesNothing()
    {
        var tempDir = NewTempDir("SnapshotMissing_");
        try
        {
            var snapshotDir = CreateSnapshotDir(tempDir);
            File.WriteAllText(Path.Combine(snapshotDir, "Target.json"), """{ "Name": "Target", "Settings": {} }""");

            Assert.False(_service.RenameCompanionSnapshot(tempDir, "Source", "Target"));

            Assert.Equal("Target.json", Path.GetFileName(Directory.GetFiles(snapshotDir).Single()));
            Assert.Equal("Target", (string?)ReadJson(Path.Combine(snapshotDir, "Target.json"))["Name"]);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void RenameCompanionSnapshot_WithoutDVModProfiles_ReturnsFalse()
    {
        var tempDir = NewTempDir("SnapshotNoMod_");
        try
        {
            Assert.False(_service.RenameCompanionSnapshot(tempDir, "Source", "Target"));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Theory]
    [InlineData("Default", "Default.json")]
    [InlineData("a:b/c\\d?", "a_b_c_d_.json")]
    public void CompanionSnapshotFileName_ReplacesCharactersWindowsForbids(string profileName, string expected) =>
        Assert.Equal(expected, ProfileService.CompanionSnapshotFileName(profileName));

    [Fact]
    public void BuildProfileFromSave_ListsInstalledMods_ActiveWhenTheSaveLoadedThem()
    {
        IReadOnlyList<ModInfo> installed =
        [
            new() { Id = "ModA", DisplayName = "Mod A", Version = "1.0.0", Repository = "https://github.com/o/a", IsActive = false },
            new() { Id = "ModB", DisplayName = "Mod B", Version = "2.0.0", HomePage = "https://www.nexusmods.com/derailvalley/mods/42", IsActive = true },
            new() { Id = "Placeholder", Version = "0.0.0", IsPlaceholder = true },
            new() { Id = "NoInfo", HasMetadata = false },
            // The same mod in Mods.inactive as well: the first scan hit wins.
            new() { Id = "moda", DisplayName = "Old copy", Version = "0.9.0" }
        ];
        IReadOnlyList<SaveGameMod> saved =
        [
            new("modA", "1.1.0"),
            new("Missing", "3.0.0"),
            new("Placeholder", "1.0.0"),
            new("MISSING", "3.0.0")
        ];

        var result = _service.BuildProfileFromSave("Career 1", installed, saved);

        Assert.Equal("Career 1", result.Profile.Name);
        Assert.Equal(["ModA", "ModB"], result.Profile.Mods.Select(m => m.ModId));
        var a = result.Profile.Mods[0];
        Assert.True(a.IsActive);
        Assert.Equal("Mod A", a.DisplayName);
        Assert.Equal("1.0.0", a.Version);
        Assert.Equal("https://github.com/o/a", a.RepositoryUrl);
        var b = result.Profile.Mods[1];
        Assert.False(b.IsActive);
        Assert.Equal(42, b.NexusModId);
        Assert.Equal([new SaveGameMod("Missing", "3.0.0"), new SaveGameMod("Placeholder", "1.0.0")], result.NotInstalled);
    }

    [Theory]
    [InlineData("Default", "default", true)]
    [InlineData("a:b", "a_b", true)]
    [InlineData("Racing", "Racing 2", false)]
    public void IsSameProfileFile_ComparesSavedFileNamesIgnoringCase(string a, string b, bool expected)
    {
        Assert.Equal(expected, ProfileService.IsSameProfileFile(a, b));
    }

    [Fact]
    public void FindByFileName_ReturnsTheProfileWithTheStoredSpelling()
    {
        ModProfile[] profiles = [new() { Name = "Racing" }, new() { Name = "Default" }];

        Assert.Equal("Default", ProfileService.FindByFileName(profiles, "default")?.Name);
        Assert.Null(ProfileService.FindByFileName(profiles, "Freight"));
    }

    [Fact]
    public async Task GetPinnedVersionsAsync_IsNull_WhenAProfileCannotBeRead()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Profiles_" + Guid.NewGuid());
        try
        {
            await _service.SaveProfileAsync(new ModProfile
            {
                Name = "A",
                Mods = [new ProfileModEntry { ModId = "Mod1", Version = "1.0" }, new ProfileModEntry { ModId = "Mod2" }]
            }, dir);
            Assert.Equal("Mod1", Assert.Single((await _service.GetPinnedVersionsAsync(dir))!).ModId);

            File.WriteAllText(Path.Combine(dir, "Broken.json"), "{");
            Assert.Null(await _service.GetPinnedVersionsAsync(dir));
        }
        finally
        {
            TestData.DeleteDirectory(dir);
        }
    }
}
