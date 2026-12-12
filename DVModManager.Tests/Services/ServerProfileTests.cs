using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.Services;

public class ServerProfileTests
{
    private readonly ProfileService _service = new(NullLogger<ProfileService>.Instance);

    private static MultiplayerServer Server(params ServerMod[] mods) => new()
    {
        Name = "Freight Club",
        MultiplayerVersion = "0.1.16.0",
        RequiredMods = [new ServerMod("Multiplayer", "0.1.16.0", null), .. mods]
    };

    private static ModInfo Installed(string id, string version, bool active = true, string? compatibility = null) => new()
    {
        Id = id,
        Version = version,
        IsActive = active,
        State = active ? ModState.Active : ModState.Inactive,
        MultiplayerCompatibility = compatibility
    };

    // Stands in for the list read from the installed Multiplayer.dll
    private static readonly Dictionary<string, MultiplayerCompatibility> MultiplayerList = new()
    {
        ["Multiplayer"] = MultiplayerCompatibility.All,
        ["BookletOrganizer"] = MultiplayerCompatibility.Host,
        ["RuntimeUnityEditor"] = MultiplayerCompatibility.Client,
    };

    private ServerProfile Build(MultiplayerServer server, IReadOnlyList<ModInfo>? installed = null,
        IReadOnlyList<ModProfile>? saved = null,
        IReadOnlyDictionary<string, MultiplayerCompatibility>? list = null, bool withoutList = false) =>
        _service.BuildServerProfile("MP: Freight Club", server, installed ?? [], saved ?? [],
            withoutList ? null : list ?? MultiplayerList);

    private static ProfileModEntry Entry(ServerProfile result, string id) =>
        Assert.Single(result.Profile.Mods, e => e.ModId == id);

    private static ServerModStatus Status(ServerProfile result, string id) =>
        Assert.Single(result.Mods, s => s.ModId == id);

    [Fact]
    public void RequiredMods_AreActive_AndPinnedToTheServersVersion()
    {
        var result = Build(Server(new ServerMod("DoubleTrack", "2.2.0", null), new ServerMod("Legacy", null, null)));

        Assert.Equal("MP: Freight Club", result.Profile.Name);
        var doubleTrack = Entry(result, "DoubleTrack");
        Assert.True(doubleTrack.IsActive);
        Assert.Equal("2.2.0", doubleTrack.Version);
        Assert.Equal("", Entry(result, "Legacy").Version);
        Assert.Equal(["Multiplayer", "DoubleTrack", "Legacy"], result.Mods.Select(m => m.ModId));
    }

    [Fact]
    public void InstalledAtTheServersVersion_IsReady_OtherwiseOtherVersion()
    {
        var result = Build(Server(new ServerMod("ModA", "1.0.0", null), new ServerMod("ModB", "2.0.0", null),
                new ServerMod("ModC", null, null)),
            [Installed("ModA", "v1.0.0"), Installed("ModB", "1.9.0", active: false), Installed("ModC", "5.0")]);

        Assert.Equal(ServerModState.Ready, Status(result, "ModA").State);
        Assert.Equal(ServerModState.OtherVersion, Status(result, "ModB").State);
        Assert.Equal("1.9.0", Status(result, "ModB").InstalledVersion);
        Assert.Equal(ServerModState.Ready, Status(result, "ModC").State);
    }

    [Fact]
    public void Sources_InstalledCopyComesFirst_ThenSavedProfiles_ThenTheServersLink()
    {
        var installed = Installed("ModA", "0.9.0");
        installed.Repository = "https://github.com/installed/moda";
        var saved = new ModProfile
        {
            Mods =
            [
                new ProfileModEntry { ModId = "moda", RepositoryUrl = "https://github.com/saved/moda" },
                new ProfileModEntry { ModId = "ModB", RepositoryUrl = "https://github.com/saved/modb", DisplayName = "Mod B" }
            ]
        };

        var result = Build(Server(
                new ServerMod("ModA", "1.0.0", "https://github.com/server/moda"),
                new ServerMod("ModB", "1.0.0", "https://github.com/server/modb"),
                new ServerMod("ModC", "1.0.0", "https://github.com/server/modc")),
            [installed], [saved]);

        Assert.Equal("https://github.com/installed/moda", Entry(result, "ModA").RepositoryUrl);
        Assert.Equal("https://github.com/saved/modb", Entry(result, "ModB").RepositoryUrl);
        Assert.Equal("Mod B", Entry(result, "ModB").DisplayName);
        Assert.Equal("https://github.com/server/modc", Entry(result, "ModC").RepositoryUrl);
        Assert.Equal(ServerModState.Download, Status(result, "ModC").State);
    }

    [Fact]
    public void EachLink_ComesFromTheFirstSourceThatHasIt()
    {
        var installed = Installed("ModA", "1.0.0");
        installed.HomePage = "https://example.test/moda";

        var result = Build(Server(new ServerMod("ModA", "1.0.0", "https://github.com/server/moda")), [installed]);

        var entry = Entry(result, "ModA");
        Assert.Equal("https://example.test/moda", entry.HomePageUrl);
        Assert.Equal("https://github.com/server/moda", entry.RepositoryUrl);
    }

    [Fact]
    public void PlaceholderLinks_AreUsed_ButThePlaceholderIsNotInstalled()
    {
        var placeholder = Installed("ModA", "0.0.0");
        placeholder.IsPlaceholder = true;
        placeholder.Repository = "https://github.com/placeholder/moda";

        var result = Build(Server(new ServerMod("ModA", "1.0.0", null)), [placeholder]);

        Assert.Equal("https://github.com/placeholder/moda", Entry(result, "ModA").RepositoryUrl);
        Assert.Equal(ServerModState.Download, Status(result, "ModA").State);
        Assert.Null(Status(result, "ModA").InstalledVersion);
    }

    [Fact]
    public void NexusLink_IsKeptAsPage_ButIsNoAutomaticDownload()
    {
        var result = Build(Server(new ServerMod("PassengerJobs", "5.3.1", "https://www.nexusmods.com/derailvalley/mods/203")));

        var entry = Entry(result, "PassengerJobs");
        Assert.Null(entry.RepositoryUrl);
        Assert.Equal("https://www.nexusmods.com/derailvalley/mods/203", entry.HomePageUrl);
        Assert.Equal(203, entry.NexusModId);
        Assert.Equal(ServerModState.NoAutoDownload, Status(result, "PassengerJobs").State);
    }

    [Fact]
    public void OtherWebLink_IsKeptAsPage_WithoutANexusId()
    {
        var result = Build(Server(new ServerMod("FEF-3", "1.0.54", "https://www.nexusmods.com/profile/CypressX2/mods")));

        var entry = Entry(result, "FEF-3");
        Assert.Equal("https://www.nexusmods.com/profile/CypressX2/mods", entry.HomePageUrl);
        Assert.Null(entry.NexusModId);
        Assert.Equal(ServerModState.NoAutoDownload, Status(result, "FEF-3").State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a link")]
    [InlineData("file:///C:/mods/x.zip")]
    public void NoUsableSource_IsNoAutomaticDownload(string? url)
    {
        var result = Build(Server(new ServerMod("DE6-850", "1.0.3", url)));

        var entry = Entry(result, "DE6-850");
        Assert.Null(entry.RepositoryUrl);
        Assert.Null(entry.HomePageUrl);
        Assert.Equal(ServerModState.NoAutoDownload, Status(result, "DE6-850").State);
    }

    [Fact]
    public void Multiplayer_MissingFromTheList_IsAddedAtTheServersVersion()
    {
        var server = new MultiplayerServer
        {
            Name = "Old host",
            MultiplayerVersion = "0.1.15.0",
            RequiredMods = [new ServerMod("DoubleTrack", null, null)]
        };

        var result = Build(server);

        var entry = Entry(result, "Multiplayer");
        Assert.True(entry.IsActive);
        Assert.Equal("0.1.15.0", entry.Version);
        Assert.Equal(ProfileService.MultiplayerReleasesUrl, entry.RepositoryUrl);
        Assert.Equal("Multiplayer", result.Mods[0].ModId);
    }

    [Fact]
    public void Multiplayer_InstalledCopysRepository_WinsOverTheBuiltInFeed()
    {
        var installed = Installed("Multiplayer", "0.1.16.0");
        installed.Repository = "https://example.test/fork/releases.json";

        var result = Build(Server(), [installed]);

        Assert.Equal("https://example.test/fork/releases.json", Entry(result, "Multiplayer").RepositoryUrl);
    }

    [Fact]
    public void ActiveClientMods_StayActive_Unpinned_HostModsTurnOff()
    {
        var result = Build(Server(),
        [
            Installed("DVModProfiles", "1.2.0", compatibility: "Client"),
            Installed("BookletOrganizer", "1.0.0"),
            Installed("RuntimeUnityEditor", "5.0.0", active: false)
        ]);

        var companion = Entry(result, "DVModProfiles");
        Assert.True(companion.IsActive);
        Assert.Equal("", companion.Version);
        Assert.DoesNotContain(result.Profile.Mods, e => e.ModId == "BookletOrganizer");
        Assert.DoesNotContain(result.Profile.Mods, e => e.ModId == "RuntimeUnityEditor");

        // Listed after the server's mods, marked with their side
        var kept = Status(result, "DVModProfiles");
        Assert.Equal(ServerModState.Kept, kept.State);
        Assert.Equal("1.2.0", kept.InstalledVersion);
        Assert.Equal(MultiplayerCompatibility.Client, kept.Compatibility);
        Assert.DoesNotContain(result.Mods, s => s.ModId == "BookletOrganizer");
        Assert.DoesNotContain(result.Mods, s => s.ModId == "RuntimeUnityEditor");
    }

    [Fact]
    public void WithoutTheMultiplayerList_OnlyInfoJsonValuesCount_AndNoSideIsShown()
    {
        var result = Build(Server(),
        [
            Installed("DVModProfiles", "1.2.0", compatibility: "Client"),
            Installed("BookletOrganizer", "1.0.0")
        ], withoutList: true);

        Assert.True(Entry(result, "DVModProfiles").IsActive);
        Assert.Equal(MultiplayerCompatibility.Undefined, Status(result, "DVModProfiles").Compatibility);
        Assert.DoesNotContain(result.Profile.Mods, e => e.ModId == "BookletOrganizer");
    }

    [Fact]
    public void Applying_TurnsOffOtherMods_ButNotClientMods()
    {
        var installed = new List<ModInfo>
        {
            Installed("Multiplayer", "0.1.16.0"),
            Installed("DoubleTrack", "2.2.0", active: false),
            Installed("SkinManagerMod", "4.4.1"),
            Installed("DVModProfiles", "1.2.0", compatibility: "Client")
        };

        var result = Build(Server(new ServerMod("DoubleTrack", "2.2.0", null)), installed);
        var diff = _service.ComputeDiff(result.Profile, installed);

        Assert.Equal(["DoubleTrack"], diff.ToActivate);
        Assert.Equal(["SkinManagerMod"], diff.ToDeactivate);
        Assert.Empty(diff.ToRollback);
        Assert.Empty(diff.ToRedownload);
    }

    [Fact]
    public void DuplicateIdsInTheServersList_AreListedOnce()
    {
        var result = Build(Server(new ServerMod("DoubleTrack", "2.2.0", null), new ServerMod("doubletrack", "2.2.0", null)));

        Assert.Single(result.Profile.Mods, e => e.ModId.Equals("DoubleTrack", StringComparison.OrdinalIgnoreCase));
        Assert.Single(result.Mods, s => s.ModId.Equals("DoubleTrack", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DisplayName_ComesFromTheInstalledCopy()
    {
        var installed = Installed("DoubleTrack", "2.2.0");
        installed.DisplayName = "Double Track";

        var result = Build(Server(new ServerMod("DoubleTrack", "2.2.0", null), new ServerMod("Unknown", null, null)),
            [installed]);

        Assert.Equal("Double Track", Status(result, "DoubleTrack").DisplayName);
        Assert.Equal("Unknown", Status(result, "Unknown").DisplayName);
    }
}
