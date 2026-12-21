using DVModManager.Helpers;
using DVModManager.Models;

namespace DVModManager.Tests.Helpers;

public class ProfileExportFilterTests
{
    private static readonly Dictionary<string, MultiplayerCompatibility> List = new()
    {
        ["MessageBox"] = MultiplayerCompatibility.Client,
        ["BookletOrganizer"] = MultiplayerCompatibility.Host
    };

    private static ModProfile Profile(params string[] ids) => new()
    {
        Name = "Test",
        Mods = ids.Select(id => new ProfileModEntry { ModId = id, Version = "1.0.0", IsActive = true }).ToList()
    };

    private static List<string> Ids(ModProfile profile) => profile.Mods.Select(m => m.ModId).ToList();

    [Fact]
    public void Apply_BothIncluded_KeepsEveryMod()
    {
        var result = ProfileExportFilter.Apply(Profile("MessageBox", "BookletOrganizer", "DoubleTrack"), [], List,
            includeClient: true, includeHost: true);

        Assert.Equal(["MessageBox", "BookletOrganizer", "DoubleTrack"], Ids(result));
    }

    [Fact]
    public void Apply_ClientExcluded_DropsOnlyClientMods()
    {
        var result = ProfileExportFilter.Apply(Profile("MessageBox", "BookletOrganizer", "DoubleTrack"), [], List,
            includeClient: false, includeHost: true);

        Assert.Equal(["BookletOrganizer", "DoubleTrack"], Ids(result));
    }

    [Fact]
    public void Apply_HostExcluded_DropsOnlyHostMods()
    {
        var result = ProfileExportFilter.Apply(Profile("MessageBox", "BookletOrganizer", "DoubleTrack"), [], List,
            includeClient: true, includeHost: false);

        Assert.Equal(["MessageBox", "DoubleTrack"], Ids(result));
    }

    [Fact]
    public void Apply_InstalledModsInfoJsonValue_WinsOverTheList()
    {
        var installed = new ModInfo { Id = "DoubleTrack", MultiplayerCompatibility = "Client" };

        var result = ProfileExportFilter.Apply(Profile("MessageBox", "DoubleTrack"), [installed], List,
            includeClient: false, includeHost: true);

        Assert.Empty(result.Mods);
    }

    [Fact]
    public void Apply_LeavesTheOriginalProfileUnchanged()
    {
        var profile = Profile("MessageBox", "DoubleTrack");

        var result = ProfileExportFilter.Apply(profile, [], List, includeClient: false, includeHost: false);

        Assert.Equal("Test", result.Name);
        Assert.Equal(["MessageBox", "DoubleTrack"], Ids(profile));
    }
}
