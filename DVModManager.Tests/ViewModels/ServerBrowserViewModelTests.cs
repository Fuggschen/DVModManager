using DVModManager.Models;
using DVModManager.Services;
using DVModManager.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.ViewModels;

public class ServerBrowserViewModelTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "Browser_" + Guid.NewGuid().ToString("N"));
    private readonly StubServerService _lobby = new();
    private readonly LocalizationService _loc = new();
    private DateTimeOffset _now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    public ServerBrowserViewModelTests() => Directory.CreateDirectory(_workDir);

    public void Dispose() => TestData.DeleteDirectory(_workDir);

    private sealed class StubServerService : IMultiplayerServerService
    {
        public List<MultiplayerServer> Servers { get; set; } = [];
        public Exception? Failure { get; set; }
        public int Calls { get; private set; }

        public string ResolveLobbyAddress(string? gamePath) => "https://lobby.example.test";

        public Task<IReadOnlyList<MultiplayerServer>> GetServersAsync(string? gamePath, CancellationToken ct = default)
        {
            Calls++;
            return Failure != null
                ? Task.FromException<IReadOnlyList<MultiplayerServer>>(Failure)
                : Task.FromResult<IReadOnlyList<MultiplayerServer>>(Servers.ToList());
        }
    }

    private static MultiplayerServer Server(string name, int players, string multiplayerVersion = "0.1.16.0",
        params ServerMod[] mods) => new()
    {
        Name = name,
        CurrentPlayers = players,
        MaxPlayers = 8,
        MultiplayerVersion = multiplayerVersion,
        RequiredMods = [new ServerMod("Multiplayer", multiplayerVersion, null), .. mods]
    };

    private static ModInfo Installed(string id, string version, bool active = true, string? compatibility = null) => new()
    {
        Id = id,
        Version = version,
        IsActive = active,
        State = active ? ModState.Active : ModState.Inactive,
        MultiplayerCompatibility = compatibility
    };

    private ServerBrowserViewModel CreateVm(params ModInfo[] installed)
    {
        var settings = TestData.CreateSettingsService(_workDir);
        settings.Settings.StoragePath = _workDir;
        settings.Settings.GamePath = Path.Combine(_workDir, "game");
        return new ServerBrowserViewModel(_lobby, new ProfileService(NullLogger<ProfileService>.Instance),
            settings, _loc, NullLogger<ServerBrowserViewModel>.Instance)
        {
            GetInstalledMods = () => installed,
            Clock = () => _now
        };
    }

    [Fact]
    public async Task Load_ListsServers_BusiestFirst_WithTheirMissingMods()
    {
        _lobby.Servers =
        [
            Server("Quiet", 1, mods: new ServerMod("DoubleTrack", "2.2.0", null)),
            Server("Busy", 5)
        ];
        var vm = CreateVm(Installed("Multiplayer", "0.1.16.0"));

        await vm.LoadAsync();

        Assert.Equal(["Busy", "Quiet"], vm.Servers.Select(s => s.Name));
        Assert.Equal(0, vm.Servers[0].NotReadyCount);
        Assert.Equal(1, vm.Servers[1].NotReadyCount);
        Assert.Equal("https://lobby.example.test", vm.LobbyAddress);
        Assert.False(vm.IsLoading);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Load_NoServers_IsEmpty()
    {
        var vm = CreateVm();

        await vm.LoadAsync();

        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Load_LobbyUnavailable_ShowsTheError_NotTheEmptyState()
    {
        _lobby.Failure = new LobbyUnavailableException("The lobby server answered HTTP 502");
        var vm = CreateVm();

        await vm.LoadAsync();

        Assert.True(vm.HasError);
        Assert.Contains("HTTP 502", vm.ErrorMessage);
        Assert.False(vm.IsEmpty);
        Assert.Empty(vm.Servers);
    }

    [Fact]
    public async Task SelectingAServer_ListsItsMods_AndSummarisesWhatChanges()
    {
        _lobby.Servers =
        [
            Server("Club", 2, "0.1.16.0",
                new ServerMod("DoubleTrack", "2.2.0", null),
                new ServerMod("PassengerJobs", "5.3.1", "https://www.nexusmods.com/derailvalley/mods/203"),
                new ServerMod("DVCarChanger", "1.5.4", "https://github.com/WhistleWiz/dv-car-changer"))
        ];
        var vm = CreateVm(
            Installed("Multiplayer", "0.1.16.0"),
            Installed("DoubleTrack", "2.1.0", active: false),
            Installed("SkinManagerMod", "4.4.1"),
            Installed("DVModProfiles", "1.2.0", compatibility: "Client"));
        await vm.LoadAsync();

        vm.SelectedServer = vm.Servers[0];

        Assert.True(vm.HasSelection);
        Assert.Equal(["Multiplayer", "DoubleTrack", "PassengerJobs", "DVCarChanger"],
            vm.SelectedServerMods.Select(m => m.ModId));
        Assert.Equal(ServerModState.OtherVersion, vm.SelectedServerMods[1].State);
        Assert.Equal(_loc.GetString("server.summary", 1, 2, 1, 1), vm.Summary);
        Assert.Equal(_loc.GetString("server.profile_name", "Club"), vm.SelectedServerProfile!.Profile.Name);
    }

    [Fact]
    public async Task SelectingAServer_WithAnotherMultiplayerVersion_Warns()
    {
        _lobby.Servers = [Server("Old", 1, "0.1.15.0"), Server("Current", 1, "0.1.16.0")];
        var vm = CreateVm(Installed("Multiplayer", "0.1.16.0"));
        await vm.LoadAsync();

        vm.SelectedServer = vm.Servers.Single(s => s.Name == "Old");
        Assert.True(vm.HasVersionWarning);
        Assert.Equal(_loc.GetString("server.multiplayer_version_differs", "0.1.15.0", "0.1.16.0"), vm.VersionWarning);

        vm.SelectedServer = vm.Servers.Single(s => s.Name == "Current");
        Assert.False(vm.HasVersionWarning);
    }

    [Fact]
    public async Task ClearingTheSelection_ClearsTheDetails()
    {
        _lobby.Servers = [Server("Club", 1)];
        var vm = CreateVm();
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers[0];

        vm.SelectedServer = null;

        Assert.Empty(vm.SelectedServerMods);
        Assert.Null(vm.SelectedServerProfile);
        Assert.Equal("", vm.Summary);
        Assert.False(vm.PrepareJoinCommand.CanExecute(null));
    }

    [Fact]
    public async Task PrepareJoin_HandsTheServerToTheCaller()
    {
        _lobby.Servers = [Server("Club", 1)];
        var vm = CreateVm();
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers[0];

        vm.PrepareJoinCommand.Execute(null);

        Assert.Equal("Club", vm.JoinServer?.Name);
    }

    [Fact]
    public async Task SelectingAServer_ShowsItsStoredHostSettingsChoice_AndPrepareJoinHandsItOn()
    {
        var companion = Path.Combine(_workDir, "DVModProfiles");
        Directory.CreateDirectory(companion);
        DVModManager.Helpers.HostSettingsPreferences.Write(companion, "Club", "Club", HostSettingsSync.Never);
        _lobby.Servers = [Server("Club", 1)];
        var vm = CreateVm();
        vm.GetCompanionModFolder = () => companion;
        await vm.LoadAsync();

        vm.SelectedServer = vm.Servers[0];

        Assert.True(vm.CanSyncHostSettings);
        Assert.True(vm.SyncHostSettings);
        Assert.Equal(HostSettingsSync.Never, vm.SelectedHostSettingsSync.Value);

        vm.SelectedHostSettingsSync = vm.HostSettingsSyncOptions.Single(o => o.Value == HostSettingsSync.Once);
        vm.PrepareJoinCommand.Execute(null);

        Assert.Equal(HostSettingsSync.Once, vm.JoinHostSettingsSync);
    }

    [Fact]
    public async Task PrepareJoin_WithTheSyncBoxOff_LeavesTheHostSettingsChoiceAlone()
    {
        _lobby.Servers = [Server("Club", 1)];
        var vm = CreateVm();
        vm.GetCompanionModFolder = () => _workDir;
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers[0];

        Assert.False(vm.SyncHostSettings);
        vm.PrepareJoinCommand.Execute(null);

        Assert.Null(vm.JoinHostSettingsSync);
    }

    [Fact]
    public async Task Close_LeavesNoServerToJoin()
    {
        _lobby.Servers = [Server("Club", 1)];
        var vm = CreateVm();
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers[0];

        vm.CloseCommand.Execute(null);

        Assert.Null(vm.JoinServer);
    }

    [Fact]
    public async Task Refresh_WithinTheCooldown_DoesNotAskTheLobbyAgain()
    {
        var vm = CreateVm();
        await vm.LoadAsync();

        _now += TimeSpan.FromSeconds(5);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, _lobby.Calls);

        _now += TimeSpan.FromSeconds(6);
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(2, _lobby.Calls);
    }

    [Fact]
    public async Task Refresh_AfterAnError_RetriesAtOnce()
    {
        _lobby.Failure = new LobbyUnavailableException("timeout");
        var vm = CreateVm();
        await vm.LoadAsync();

        _lobby.Failure = null;
        _lobby.Servers = [Server("Club", 1)];
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, _lobby.Calls);
        Assert.False(vm.HasError);
        Assert.Single(vm.Servers);
    }

    [Fact]
    public async Task Refresh_KeepsTheSelectedServer()
    {
        _lobby.Servers = [Server("Club", 1), Server("Other", 3)];
        var vm = CreateVm();
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers.Single(s => s.Name == "Club");

        _now += ServerBrowserViewModel.RefreshCooldown;
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Club", vm.SelectedServer?.Name);
    }

    [Fact]
    public async Task SaveModlist_SavesTheSelectedServersProfile_AndStaysOpen()
    {
        _lobby.Servers = [Server("Club", 1, mods: new ServerMod("DoubleTrack", "2.2.0", null))];
        var vm = CreateVm();
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers[0];
        ServerProfile? saved = null;
        vm.SaveModlist = profile =>
        {
            saved = profile;
            return Task.FromResult<string?>("Club mods");
        };

        await vm.SaveModlistCommand.ExecuteAsync(null);

        Assert.Same(vm.SelectedServerProfile, saved);
        Assert.Equal(_loc.GetString("server.modlist_saved", "Club mods"), vm.StatusMessage);
        Assert.Null(vm.JoinServer);
    }

    [Fact]
    public async Task SaveModlist_Cancelled_ShowsNothing()
    {
        _lobby.Servers = [Server("Club", 1)];
        var vm = CreateVm();
        await vm.LoadAsync();
        vm.SelectedServer = vm.Servers[0];
        vm.SaveModlist = _ => Task.FromResult<string?>(null);

        await vm.SaveModlistCommand.ExecuteAsync(null);

        Assert.Null(vm.StatusMessage);
        Assert.False(vm.IsSaving);
    }
}
