using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging;

namespace DVModManager.ViewModels;

/// <summary>
/// The multiplayer server browser: the lobby server's servers on the left, the
/// selected server's mods on the right. Save & Activate closes the dialog and leaves
/// the server in <see cref="JoinServer"/> for the caller; Save Modlist keeps it open.
/// </summary>
public partial class ServerBrowserViewModel : ViewModelBase
{
    /// <summary>Same pause the Multiplayer mod keeps between refreshes, to spare the lobby server.</summary>
    public static readonly TimeSpan RefreshCooldown = TimeSpan.FromSeconds(10);

    private readonly IMultiplayerServerService _servers;
    private readonly IProfileService _profiles;
    private readonly ISettingsService _settings;
    private readonly ILocalizationService _loc;
    private readonly ILogger<ServerBrowserViewModel> _logger;

    private IReadOnlyList<ModProfile> _savedProfiles = [];
    private DateTimeOffset? _lastRefresh;
    private CancellationTokenSource? _loadCts;

    public ObservableCollection<ServerItemViewModel> Servers { get; } = [];
    public ObservableCollection<ServerModRowViewModel> SelectedServerMods { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LobbyText))]
    private string _lobbyAddress = "";

    public string LobbyText => _loc.GetString("server.lobby", LobbyAddress);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(PrepareJoinCommand), nameof(SaveModlistCommand))]
    private ServerItemViewModel? _selectedServer;

    /// <summary>The profile Save & Activate and Save Modlist would store for the selected server.</summary>
    [ObservableProperty] private ServerProfile? _selectedServerProfile;

    /// <summary>"12 ready, 3 to download, ..." for the selected server.</summary>
    [ObservableProperty] private string _summary = "";

    /// <summary>Shown when the server runs another Multiplayer mod version than the installed one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVersionWarning))]
    private string? _versionWarning;

    /// <summary>Result of the last Save Modlist, shown under the buttons.</summary>
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveModlistCommand))]
    private bool _isSaving;

    public bool HasError => ErrorMessage != null;
    public bool IsEmpty => !IsLoading && ErrorMessage == null && Servers.Count == 0;
    public bool HasSelection => SelectedServer != null;
    public bool HasVersionWarning => VersionWarning != null;

    /// <summary>The server to prepare once the dialog closes; null when the user closed it otherwise.</summary>
    public MultiplayerServer? JoinServer { get; private set; }

    /// <summary>
    /// The host settings choice to store for <see cref="JoinServer"/>; null leaves DVModProfiles'
    /// entry for it as it is.
    /// </summary>
    public HostSettingsSync? JoinHostSettingsSync { get; private set; }

    public IReadOnlyList<HostSettingsSyncOption> HostSettingsSyncOptions { get; }

    /// <summary>Whether DVModProfiles is installed, which is what syncs the host's settings in game.</summary>
    [ObservableProperty] private bool _canSyncHostSettings;

    [ObservableProperty] private bool _syncHostSettings;

    [ObservableProperty] private HostSettingsSyncOption _selectedHostSettingsSync;

    /// <summary>
    /// DVModProfiles' folder, or null when it is not installed. Set by the caller before the dialog opens.
    /// </summary>
    public Func<string?> GetCompanionModFolder { get; set; } = () => null;

    /// <summary>The installed mods, placeholders included. Set by the caller before the dialog opens.</summary>
    public Func<IReadOnlyList<ModInfo>> GetInstalledMods { get; set; } = () => [];

    /// <summary>
    /// Asks for a name and saves the profile. Returns the saved name, or null when the
    /// user cancelled or saving is not possible right now. Set by the caller before the dialog opens.
    /// </summary>
    public Func<ServerProfile, Task<string?>>? SaveModlist { get; set; }

    /// <summary>Replaceable so tests can step over <see cref="RefreshCooldown"/>.</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    public ServerBrowserViewModel(IMultiplayerServerService servers, IProfileService profiles,
        ISettingsService settings, ILocalizationService loc, ILogger<ServerBrowserViewModel> logger)
    {
        _servers = servers;
        _profiles = profiles;
        _settings = settings;
        _loc = loc;
        _logger = logger;
        HostSettingsSyncOptions = Enum.GetValues<HostSettingsSync>()
            .Select(v => new HostSettingsSyncOption(v, loc.GetString("server.sync." + v.ToString().ToLowerInvariant())))
            .ToList();
        _selectedHostSettingsSync = HostSettingsSyncOptions.Single(o => o.Value == HostSettingsSync.Always);
    }

    /// <summary>Reads the saved profiles (for download links) and the server list.</summary>
    public async Task LoadAsync()
    {
        try
        {
            _savedProfiles = await _profiles.GetProfilesAsync(_settings.Settings.ProfilesPath);
        }
        catch (Exception ex)
        {
            // Saved profiles only add download links; the browser works without them.
            _logger.LogWarning(ex, "Could not read the saved profiles for the server browser");
            _savedProfiles = [];
        }
        await LoadServersAsync();
    }

    private bool CanRefresh() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        // After an error a retry is always allowed; otherwise wait out the cooldown.
        if (ErrorMessage == null && _lastRefresh is { } last && Clock() - last < RefreshCooldown)
        {
            _logger.LogInformation("Server list refresh skipped, the last one was under {Seconds} s ago",
                RefreshCooldown.TotalSeconds);
            return;
        }
        await LoadServersAsync();
    }

    private async Task LoadServersAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        var selectedName = SelectedServer?.Name;
        var gamePath = _settings.Settings.GamePath;
        LobbyAddress = _servers.ResolveLobbyAddress(gamePath);
        IsLoading = true;
        ErrorMessage = null;
        _lastRefresh = Clock();
        try
        {
            var servers = await _servers.GetServersAsync(gamePath, ct);
            if (ct.IsCancellationRequested) return;

            var installed = GetInstalledMods();
            Servers.Clear();
            foreach (var server in servers
                         .OrderByDescending(s => s.CurrentPlayers)
                         .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var notReady = BuildProfile(server, installed).Mods.Count(m => m.State != ServerModState.Ready);
                Servers.Add(new ServerItemViewModel(server, notReady, _loc));
            }
            // Keep the selection across a refresh when the server is still listed.
            SelectedServer = Servers.FirstOrDefault(s => s.Name == selectedName);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (LobbyUnavailableException ex)
        {
            Servers.Clear();
            SelectedServer = null;
            ErrorMessage = _loc.GetString("server.error", ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    private ServerProfile BuildProfile(MultiplayerServer server, IReadOnlyList<ModInfo> installed) =>
        _profiles.BuildServerProfile(_loc.GetString("server.profile_name", server.Name), server, installed, _savedProfiles);

    partial void OnSelectedServerChanged(ServerItemViewModel? value)
    {
        StatusMessage = null;
        SelectedServerMods.Clear();
        ShowHostSettingsSync(value?.Server.Name);
        if (value == null)
        {
            SelectedServerProfile = null;
            Summary = "";
            VersionWarning = null;
            return;
        }

        var installed = GetInstalledMods();
        var result = BuildProfile(value.Server, installed);
        SelectedServerProfile = result;
        foreach (var status in result.Mods)
            SelectedServerMods.Add(new ServerModRowViewModel(status, _loc));

        var deactivated = _profiles.ComputeDiff(result.Profile, installed).ToDeactivate.Count;
        Summary = _loc.GetString("server.summary",
            result.Mods.Count(m => m.State == ServerModState.Ready),
            result.Mods.Count(m => m.State is ServerModState.OtherVersion or ServerModState.Download),
            result.Mods.Count(m => m.State == ServerModState.NoAutoDownload),
            deactivated);

        var installedMultiplayer = installed.FirstOrDefault(m =>
            !m.IsPlaceholder && m.Id.Equals(ProfileService.MultiplayerModId, StringComparison.OrdinalIgnoreCase));
        var serverVersion = value.Server.MultiplayerVersion;
        VersionWarning = installedMultiplayer != null && serverVersion.Length > 0
                         && !Helpers.VersionMatcher.Matches(serverVersion, installedMultiplayer.Version)
            ? _loc.GetString("server.multiplayer_version_differs", serverVersion, installedMultiplayer.Version)
            : null;
    }

    /// <summary>Shows the choice DVModProfiles already has for the server, if any.</summary>
    private void ShowHostSettingsSync(string? server)
    {
        var folder = GetCompanionModFolder();
        CanSyncHostSettings = folder != null;
        HostSettingsSync? stored = null;
        if (folder != null && server != null)
        {
            try
            {
                stored = Helpers.HostSettingsPreferences.Read(folder, server);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                _logger.LogWarning(ex, "Could not read the DVModProfiles host settings choice for {Server}", server);
            }
        }
        SyncHostSettings = stored != null;
        SelectedHostSettingsSync = HostSettingsSyncOptions.Single(o => o.Value == (stored ?? HostSettingsSync.Always));
    }

    private bool HasServer() => SelectedServer != null;

    [RelayCommand(CanExecute = nameof(HasServer))]
    private void PrepareJoin(Avalonia.Controls.Window? dialog)
    {
        if (SelectedServer == null) return;
        JoinServer = SelectedServer.Server;
        JoinHostSettingsSync = CanSyncHostSettings && SyncHostSettings ? SelectedHostSettingsSync.Value : null;
        _logger.LogInformation("Preparing to join server {Name}", JoinServer.Name);
        Close(dialog);
    }

    private bool CanSaveModlist() => SelectedServer != null && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSaveModlist))]
    private async Task SaveModlistAsync()
    {
        if (SelectedServerProfile == null || SaveModlist == null) return;

        IsSaving = true;
        try
        {
            var name = await SaveModlist(SelectedServerProfile);
            if (name != null)
            {
                StatusMessage = _loc.GetString("server.modlist_saved", name);
                // The new profile is a download source for the other servers too.
                _savedProfiles = await _profiles.GetProfilesAsync(_settings.Settings.ProfilesPath);
            }
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Close(Avalonia.Controls.Window? dialog)
    {
        _loadCts?.Cancel();
        dialog?.Close();
    }
}

/// <summary>One entry of the host settings dropdown.</summary>
public sealed record HostSettingsSyncOption(HostSettingsSync Value, string Label)
{
    public override string ToString() => Label;
}
