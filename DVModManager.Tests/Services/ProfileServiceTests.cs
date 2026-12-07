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
}
