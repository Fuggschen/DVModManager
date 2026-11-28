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
    public void BuildImportPreview_ClassifiesInstallStatusAndDownloadLinks()
    {
        var currentMods = new List<ModInfo>
        {
            new() { Id = "ModActive", IsActive = true, DisplayName = "Active Mod" },
            new() { Id = "ModInactive", IsActive = false, DisplayName = "Inactive Mod" }
        };

        var profile = new ModProfile
        {
            Mods =
            [
                new ProfileModEntry { ModId = "modactive", Version = "1.0.0", IsActive = true, RepositoryUrl = "https://github.com/a/b" },
                new ProfileModEntry { ModId = "ModInactive", Version = "2.0.0", IsActive = true },
                new ProfileModEntry { ModId = "ModMissingWithLink", Version = "3.0.0", IsActive = true, HomePageUrl = "https://nexusmods.com/x" },
                new ProfileModEntry { ModId = "ModMissingNoLink", Version = "4.0.0", IsActive = true }
            ]
        };

        var preview = _service.BuildImportPreview(profile, currentMods);

        Assert.Equal(4, preview.Count);

        // Case-insensitive match; display name comes from the installed mod.
        Assert.Equal(ProfileModStatus.Active, preview[0].Status);
        Assert.Equal("Active Mod", preview[0].DisplayName);
        Assert.True(preview[0].CanAutoDownload);

        Assert.Equal(ProfileModStatus.Inactive, preview[1].Status);
        Assert.Equal("Inactive Mod", preview[1].DisplayName);
        Assert.False(preview[1].CanAutoDownload);

        Assert.Equal(ProfileModStatus.NotInstalled, preview[2].Status);
        Assert.True(preview[2].CanAutoDownload);
        Assert.Equal("ModMissingWithLink", preview[2].DisplayName); // falls back to ModId

        // Missing with no download link, previously skipped silently.
        Assert.Equal(ProfileModStatus.NotInstalled, preview[3].Status);
        Assert.False(preview[3].CanAutoDownload);
    }
}
