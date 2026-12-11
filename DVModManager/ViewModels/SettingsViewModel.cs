using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging;

namespace DVModManager.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly IDialogService _dialogService;
    private readonly IGameDetectionService _gameDetection;
    private readonly ISettingsService _settings;
    private readonly IUmmLoaderService _loaderService;
    private readonly IUmmReleaseFeedService _ummFeed;
    private readonly IStorageMoveService _storageMove;
    private readonly IMonoRuntimeService _runtimeService;
    private readonly ILocalizationService? _localization;
    private readonly ILogger<SettingsViewModel> _logger;

    public bool Saved { get; private set; }

    // Storage path when the dialog opened; a change means the data has to move
    private string _originalStoragePath = "";

    [ObservableProperty] private string _gamePath = "";
    [ObservableProperty] private string _storagePath = "";
    [ObservableProperty] private bool _autoCheckUpdates = true;
    [ObservableProperty] private bool _enableVersionArchiving = true;
    [ObservableProperty] private int _maxCacheGb = 5;
    [ObservableProperty] private string _themeVariant = "Dark";
    [ObservableProperty] private string _language = "en";
    [ObservableProperty] private string _loaderMethod = AppSettings.DefaultUmmLoaderMethod;
    [ObservableProperty] private string _runtimeChannel = nameof(MonoRuntimeChannel.Standard);

    // Available language options for the UI
    public List<string> AvailableLanguages { get; } = ["en", "de", "fr", "zh"];

    // UMM loader options (feature #21): injection method
    public List<string> AvailableLoaderMethods { get; } = ["Doorstop", "Assembly"];

    // Patched Mono runtime build
    public List<string> AvailableRuntimeChannels { get; } = Enum.GetNames<MonoRuntimeChannel>().ToList();

    // Display names for languages (for the dropdown)
    public Dictionary<string, string> LanguageDisplayNames => new()
    {
        { "en", "English" },
        { "de", "Deutsch" },
        { "fr", "Français" },
        { "zh", "中文" }
    };

    public SettingsViewModel(IDialogService dialogService, IGameDetectionService gameDetection,
        ISettingsService settings, IUmmLoaderService loaderService, IUmmReleaseFeedService ummFeed,
        IStorageMoveService storageMove, IMonoRuntimeService runtimeService, ILogger<SettingsViewModel> logger)
    {
        _logger = logger;
        _dialogService = dialogService;
        _gameDetection = gameDetection;
        _settings = settings;
        _loaderService = loaderService;
        _ummFeed = ummFeed;
        _storageMove = storageMove;
        _runtimeService = runtimeService;
        
        // Try to get localization service if available
        try
        {
            _localization = App.Services.GetService(typeof(ILocalizationService)) as ILocalizationService;
        }
        catch { }
    }

    public void Load(AppSettings settings)
    {
        GamePath = settings.GamePath ?? "";
        StoragePath = settings.StoragePath;
        _originalStoragePath = settings.StoragePath;
        AutoCheckUpdates = settings.AutoCheckUpdatesOnStartup;
        EnableVersionArchiving = settings.EnableVersionArchiving;
        MaxCacheGb = (int)(settings.MaxCacheSizeBytes / (1024 * 1024 * 1024));
        ThemeVariant = settings.ThemeVariant;
        Language = settings.Language;
        LoaderMethod = AvailableLoaderMethods.Contains(settings.UmmLoaderMethod)
            ? settings.UmmLoaderMethod
            : AppSettings.DefaultUmmLoaderMethod;
        RuntimeChannel = AvailableRuntimeChannels.Contains(settings.MonoRuntimeChannel)
            ? settings.MonoRuntimeChannel
            : nameof(MonoRuntimeChannel.Standard);
        _loadingLoaderSource = true;
        SelectedLoaderSourceIndex = (int)AppSettings.ParseUmmSource(settings.UmmSource);
        _loadingLoaderSource = false;
        Saved = false;
        RefreshLoaderState();
        RefreshRuntimeState();
    }

    public void Apply(AppSettings settings)
    {
        settings.GamePath = string.IsNullOrWhiteSpace(GamePath) ? null : GamePath;
        settings.StoragePath = StoragePath;
        settings.AutoCheckUpdatesOnStartup = AutoCheckUpdates;
        settings.EnableVersionArchiving = EnableVersionArchiving;
        settings.MaxCacheSizeBytes = (long)MaxCacheGb * 1024 * 1024 * 1024;
        settings.ThemeVariant = ThemeVariant;
        settings.Language = Language;
        settings.UmmLoaderMethod = LoaderMethod;
        settings.UmmSource = LoaderSource.ToString();
        settings.MonoRuntimeChannel = RuntimeChannel;
    }

    [RelayCommand]
    private async Task BrowseGamePathAsync()
    {
        var path = await _dialogService.PickFolderAsync(_localization!.GetString("dialog.select_game_folder_short"));
        if (path == null) return;

        if (_gameDetection.ValidateGamePath(path))
            GamePath = path;
        else
            await _dialogService.ShowMessageAsync(
                _localization.GetString("dialog.invalid_path_title"),
                _localization.GetString("dialog.invalid_path_message"));
    }

    [RelayCommand]
    private async Task DetectGamePathAsync()
    {
        var path = _gameDetection.DetectGamePath();
        if (path != null)
            GamePath = path;
        else
            await _dialogService.ShowMessageAsync(
                _localization!.GetString("dialog.game_not_found_title"),
                _localization.GetString("dialog.game_not_found_message"));
    }

    [RelayCommand]
    private async Task BrowseStoragePathAsync()
    {
        var path = await _dialogService.PickFolderAsync(_localization!.GetString("dialog.select_storage_folder"));
        if (path != null) StoragePath = path;
    }

    // ── UMM loader ─────────────────────────────────────────────

    private UmmLoaderStatus? _loaderStatus;

    /// <summary>Plain-text indicator shown above the loader buttons.</summary>
    [ObservableProperty] private string _loaderIndicatorInstalled = "";
    [ObservableProperty] private string _loaderIndicatorInstalledVersion = "";
    [ObservableProperty] private string _loaderIndicatorLatestVersion = "";
    [ObservableProperty] private string _loaderIndicatorMethod = "";
    [ObservableProperty] private string _loaderButtonContent = "";
    [ObservableProperty] private bool _isLoaderInstalled;

    /// <summary>Labels of the <see cref="UmmSource"/> values, in enum order.</summary>
    public List<string> AvailableLoaderSources =>
        [L("settings.loader.source.official"), L("settings.loader.source.alternative")];

    /// <summary>Where the versions come from. Saved as soon as it changes.</summary>
    [ObservableProperty] private int _selectedLoaderSourceIndex;

    // True while Load() sets the stored source, which must not be saved back.
    private bool _loadingLoaderSource;

    private UmmSource LoaderSource =>
        Enum.IsDefined((UmmSource)SelectedLoaderSourceIndex) ? (UmmSource)SelectedLoaderSourceIndex : UmmSource.Official;

    partial void OnSelectedLoaderSourceIndexChanged(int value)
    {
        if (_loadingLoaderSource) return;
        _logger.LogInformation("UMM source set to {Source}", LoaderSource);
        _settings.Settings.UmmSource = LoaderSource.ToString();
        _ = _settings.SaveAsync();
        _ = CheckLoaderUpdateAsync();
    }

    /// <summary>UMM versions offered by the selected source, newest first.</summary>
    public ObservableCollection<string> AvailableLoaderVersions { get; } = [];

    /// <summary>Version the install button installs. Set to the newest whenever the list loads.</summary>
    [ObservableProperty] private string? _selectedLoaderVersion;

    partial void OnSelectedLoaderVersionChanged(string? value) => UpdateLoaderButtonContent();

    /// <summary>Re-reads loader state from disk and refreshes the indicator.</summary>
    public void RefreshLoaderState()
    {
        var status = string.IsNullOrWhiteSpace(GamePath) ? null : _loaderService.GetStatus(GamePath);
        _loaderStatus = status;

        var yes = _localization?.GetString("dialog.button.yes") ?? "Yes";
        var no = _localization?.GetString("dialog.button.no") ?? "No";
        LoaderIndicatorInstalled = _localization?.GetString("loader.indicator.installed",
            status?.IsInstalled == true ? yes : no) ?? "";
        LoaderIndicatorInstalledVersion = _localization?.GetString("loader.indicator.installed_version",
            status?.InstalledVersion ?? "—") ?? "";
        LoaderIndicatorLatestVersion = _localization?.GetString("loader.indicator.latest_version", "—") ?? "";
        LoaderIndicatorMethod = _localization?.GetString("loader.indicator.method",
            MethodLabel(status)) ?? "";

        IsLoaderInstalled = status?.IsInstalled == true;
        UpdateLoaderButtonContent();
        _ = CheckLoaderUpdateAsync();   // silent feed check → fills Latest Version and the version list
    }

    /// <summary>Plain (untranslated) method names, as UMM itself labels them.</summary>
    private static string MethodLabel(UmmLoaderStatus? status) => status?.ActiveMethod switch
    {
        UmmLoaderMethod.Doorstop => "Doorstop",
        UmmLoaderMethod.Assembly => "Assembly",
        _ => "—"
    };

    /// <summary>How the selected version compares to the installed one; null when either is unknown.</summary>
    private int? CompareSelectedToInstalled()
    {
        var installed = UmmReleaseFeedService.ParseVersionOrNull(_loaderStatus?.InstalledVersion);
        var selected = UmmReleaseFeedService.ParseVersionOrNull(SelectedLoaderVersion);
        return installed == null || selected == null ? null : selected.CompareTo(installed);
    }

    private void UpdateLoaderButtonContent()
    {
        var installed = _loaderStatus?.InstalledVersion;
        LoaderButtonContent = CompareSelectedToInstalled() switch
        {
            > 0 => L("loader.button.update"),
            < 0 => L("loader.button.install_version", SelectedLoaderVersion),
            _ when installed != null => L("loader.button.installed", installed),
            _ when SelectedLoaderVersion != null => L("loader.button.install_version", SelectedLoaderVersion),
            _ => L("loader.button.install")
        };
    }

    /// <summary>
    /// Silently reads the selected source and fills the "Latest Version" line
    /// and the version list, selecting the newest. Never pops up anything.
    /// </summary>
    private async Task CheckLoaderUpdateAsync()
    {
        var source = LoaderSource;
        try
        {
            var versions = (await _ummFeed.GetCandidatesAsync(source)).Select(r => r.Version).ToList();
            // The source may have changed while the list was loading.
            if (source != LoaderSource) return;

            LoaderIndicatorLatestVersion = L("loader.indicator.latest_version",
                versions.Count > 0 ? versions[0] : "—");
            AvailableLoaderVersions.Clear();
            foreach (var version in versions)
                AvailableLoaderVersions.Add(version);
            SelectedLoaderVersion = versions.FirstOrDefault();
        }
        catch { /* offline — indicator stays as-is */ }
    }

    /// <summary>Null-safe localized lookup (the localization service is optional outside the app).</summary>
    private string L(string key, params object?[] args) =>
        _localization == null ? key : _localization.GetString(key, args);

    [RelayCommand]
    private async Task InstallLoaderAsync()
    {
        if (string.IsNullOrWhiteSpace(GamePath)) return;
        if (_gameDetection.IsGameRunning())
        {
            _logger.LogInformation("UMM loader install blocked, the game is running");
            await _dialogService.ShowMessageAsync(
                L("settings.section.loader"), L("status.game_running_locked"));
            return;
        }

        var version = SelectedLoaderVersion;
        if (CompareSelectedToInstalled() < 0 && !await ConfirmLoaderRollbackAsync(version!))
            return;

        var source = LoaderSource;
        _logger.LogInformation("Installing UMM {Version} from the {Source} source with method {Method}",
            version ?? "latest", source, LoaderMethod);
        await SaveLoaderMethodAsync();
        await ShowLoaderResultAsync(await _loaderService.InstallAsync(GamePath, version, source));
    }

    [RelayCommand]
    private async Task InstallLoaderFromZipAsync()
    {
        if (string.IsNullOrWhiteSpace(GamePath)) return;
        if (_gameDetection.IsGameRunning())
        {
            _logger.LogInformation("UMM loader install blocked, the game is running");
            await _dialogService.ShowMessageAsync(
                L("settings.section.loader"), L("status.game_running_locked"));
            return;
        }

        var picked = await PickLoaderZipAsync();
        if (picked is not var (zip, version)) return;

        var installed = UmmReleaseFeedService.ParseVersionOrNull(_loaderStatus?.InstalledVersion);
        if (UmmReleaseFeedService.ParseVersionOrNull(version) < installed && !await ConfirmLoaderRollbackAsync(version))
            return;

        _logger.LogInformation("Installing UMM from {Path} with method {Method}", zip, LoaderMethod);
        await SaveLoaderMethodAsync();
        await ShowLoaderResultAsync(await _loaderService.InstallFromZipAsync(zip, GamePath));
    }

    /// <summary>
    /// Asks for a UMM package zip and checks it. Returns the zip and the loader
    /// version it holds; explains what is wrong and returns null when the zip is
    /// not a full package, or nothing was picked.
    /// </summary>
    private async Task<(string Zip, string Version)?> PickLoaderZipAsync()
    {
        var zip = await _dialogService.OpenFileAsync(
            L("dialog.import_umm_title"), L("file.filter.umm_package"), ["zip"]);
        if (zip == null)
        {
            _logger.LogInformation("Manual UMM package selection cancelled");
            return null;
        }

        var check = _loaderService.CheckPackage(zip);
        if (check.IsValid) return (zip, check.Version!);

        _logger.LogWarning("UMM package {Path} rejected: {Problem} {Missing}",
            zip, check.Problem, string.Join(", ", check.MissingFiles));
        var separator = Environment.NewLine + Environment.NewLine;
        var message = check.Problem switch
        {
            UmmPackageProblem.MissingFiles => L("loader.zip.missing_files",
                string.Join(Environment.NewLine, check.MissingFiles.Select(f => "• " + f.Replace('\\', '/'))), separator),
            UmmPackageProblem.TooOld => L("loader.zip.too_old",
                check.Version, UmmReleaseFeedService.MinimumLoaderVersion),
            UmmPackageProblem.NoLoaderAssembly => L("loader.zip.no_loader"),
            _ => L("loader.zip.unreadable")
        };
        await _dialogService.ShowMessageAsync(L("dialog.import_umm_title"), message);
        return null;
    }

    private async Task<bool> ConfirmLoaderRollbackAsync(string version)
    {
        var installed = _loaderStatus?.InstalledVersion ?? "?";
        var confirmed = await _dialogService.ConfirmAsync(L("loader.rollback_confirm.title"),
            L("loader.rollback_confirm.message", installed, version));
        if (!confirmed)
            _logger.LogInformation("UMM rollback from {Installed} to {Version} cancelled", installed, version);
        return confirmed;
    }

    /// <summary>
    /// The method dropdown must take effect immediately: apply and persist it
    /// before installing, so the install and the stored setting can never
    /// diverge (Apply() only runs when the dialog is saved).
    /// </summary>
    private async Task SaveLoaderMethodAsync()
    {
        _settings.Settings.UmmLoaderMethod = LoaderMethod;
        await _settings.SaveAsync();
    }

    private async Task ShowLoaderResultAsync(bool ok)
    {
        RefreshLoaderState();
        if (ok)
            await _dialogService.ShowMessageAsync(L("settings.section.loader"),
                L("status.loader_installed", _loaderStatus?.InstalledVersion ?? "?", MethodLabel(_loaderStatus)));
        else
            await _dialogService.ShowErrorAsync(L("settings.section.loader"), L("status.loader_install_failed"));
    }

    [RelayCommand]
    private async Task UninstallLoaderAsync()
    {
        if (string.IsNullOrWhiteSpace(GamePath)) return;
        if (_gameDetection.IsGameRunning())
        {
            _logger.LogInformation("UMM loader removal blocked, the game is running");
            await _dialogService.ShowMessageAsync(
                L("settings.section.loader"), L("status.game_running_locked"));
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(
            L("loader.uninstall_confirm.title"), L("loader.uninstall_confirm.message"));
        if (!confirmed)
        {
            _logger.LogInformation("UMM loader removal cancelled");
            return;
        }

        var ok = await _loaderService.UninstallAsync(GamePath);
        RefreshLoaderState();
        if (ok)
            await _dialogService.ShowMessageAsync(L("settings.section.loader"), L("status.loader_uninstalled"));
        else
            await _dialogService.ShowErrorAsync(L("settings.section.loader"), L("status.loader_install_failed"));
    }

    // ── Mono runtime ───────────────────────────────────────────

    private MonoRuntimeStatus? _runtimeStatus;
    private MonoRuntimeRelease? _runtimeRelease;

    [ObservableProperty] private string _runtimeIndicatorLoaded = "";
    [ObservableProperty] private string _runtimeIndicatorUnity = "";
    [ObservableProperty] private string _runtimeIndicatorLatest = "";
    [ObservableProperty] private string _runtimeIndicatorBackup = "";
    [ObservableProperty] private bool _canInstallRuntime;
    [ObservableProperty] private bool _canRestoreRuntime;

    private MonoRuntimeChannel SelectedRuntimeChannel =>
        Enum.TryParse<MonoRuntimeChannel>(RuntimeChannel, out var channel) ? channel : MonoRuntimeChannel.Standard;

    partial void OnRuntimeChannelChanged(string value) => RefreshRuntimeState();

    /// <summary>Re-reads the runtime DLL from disk and refreshes the indicator.</summary>
    public void RefreshRuntimeState()
    {
        _runtimeRelease = null;
        ReadRuntimeStatus();
        RuntimeIndicatorLatest = L("runtime.indicator.latest", "?");

        UpdateRuntimeActions();
        _ = CheckRuntimeReleaseAsync(SelectedRuntimeChannel);   // silent feed check → fills Latest patch
    }

    private void ReadRuntimeStatus()
    {
        var status = string.IsNullOrWhiteSpace(GamePath)
            ? null
            : _runtimeService.GetStatus(GamePath, SelectedRuntimeChannel);
        _runtimeStatus = status;

        var kind = status?.Kind switch
        {
            not MonoRuntimeKind.NotFound when status is { UnityVersionSupported: false, UnityVersion: not null }
                => L("runtime.kind.not_needed", status.UnityVersion),
            MonoRuntimeKind.Stock => L("runtime.kind.stock"),
            MonoRuntimeKind.Modified when status.PatchId != null => L("runtime.kind.patched",
                ChannelLabel(status.PatchId), status.PatchVersion ?? "?"),
            MonoRuntimeKind.Modified => L("runtime.kind.unknown"),
            _ => L("runtime.kind.not_found")
        };
        RuntimeIndicatorLoaded = L("runtime.indicator.loaded", kind);
        RuntimeIndicatorUnity = L("runtime.indicator.unity",
            status?.UnityVersion ?? "?", MonoRuntimeService.SupportedUnityVersion);
        RuntimeIndicatorBackup = L("runtime.indicator.backup",
            L(status?.BackupPresent == true ? "dialog.button.yes" : "dialog.button.no"));
    }

    /// <summary>Dropdown name of the channel a feed Id belongs to; unknown Ids are shown as-is.</summary>
    private static string ChannelLabel(string? feedId) =>
        Enum.GetValues<MonoRuntimeChannel>()
            .Where(c => MonoRuntimeRelease.GetFeedId(c) == feedId)
            .Select(c => c.ToString())
            .FirstOrDefault() ?? feedId ?? "?";

    private void UpdateRuntimeActions()
    {
        var status = _runtimeStatus;
        var release = _runtimeRelease;
        CanInstallRuntime = status is { UnityVersionSupported: true } && release != null && status.Kind switch
        {
            MonoRuntimeKind.Stock => true,
            MonoRuntimeKind.Modified => status.PatchId != release.Id || status.PatchVersion != release.Version,
            _ => false
        };
        CanRestoreRuntime = status is { UnityVersionSupported: true, Kind: MonoRuntimeKind.Modified };
    }

    /// <summary>Looks up the newest feed release of <paramref name="channel"/>.</summary>
    private async Task CheckRuntimeReleaseAsync(MonoRuntimeChannel channel)
    {
        var release = await _runtimeService.GetLatestReleaseAsync(channel);
        // The dropdown may have changed while the feed was loading.
        if (channel != SelectedRuntimeChannel) return;

        _runtimeRelease = release;
        RuntimeIndicatorLatest = L("runtime.indicator.latest", release?.Version ?? L("runtime.latest.none"));
        // The feed's hashes can now name the installed build.
        ReadRuntimeStatus();
        UpdateRuntimeActions();
    }

    [RelayCommand]
    private async Task InstallRuntimeAsync()
    {
        if (string.IsNullOrWhiteSpace(GamePath) || _runtimeStatus == null || _runtimeRelease == null) return;
        if (_gameDetection.IsGameRunning())
        {
            _logger.LogInformation("Mono runtime install blocked, the game is running");
            await _dialogService.ShowMessageAsync(
                L("settings.section.runtime"), L("status.game_running_locked"));
            return;
        }

        var channel = SelectedRuntimeChannel;
        var label = $"{channel} {_runtimeRelease.Version}";
        var confirmed = await _dialogService.ConfirmAsync(L("runtime.install_confirm.title"),
            L("runtime.install_confirm.message", label));
        if (!confirmed)
        {
            _logger.LogInformation("Mono runtime install of {Runtime} cancelled", label);
            return;
        }
        _logger.LogInformation("Installing Mono runtime {Runtime}", label);

        // Like the loader method: the dropdown selection takes effect with the install.
        _settings.Settings.MonoRuntimeChannel = RuntimeChannel;
        await _settings.SaveAsync();

        var ok = await _runtimeService.InstallPatchAsync(GamePath, channel);
        RefreshRuntimeState();
        if (ok)
            await _dialogService.ShowMessageAsync(L("settings.section.runtime"), L("status.runtime_installed", label));
        else
            await _dialogService.ShowErrorAsync(L("settings.section.runtime"), L("status.runtime_install_failed"));
    }

    [RelayCommand]
    private async Task RestoreRuntimeAsync()
    {
        if (string.IsNullOrWhiteSpace(GamePath) || _runtimeStatus == null) return;
        if (_gameDetection.IsGameRunning())
        {
            _logger.LogInformation("Mono runtime restore blocked, the game is running");
            await _dialogService.ShowMessageAsync(
                L("settings.section.runtime"), L("status.game_running_locked"));
            return;
        }

        _logger.LogInformation("Restoring the original Mono runtime");
        if (!_runtimeStatus.BackupPresent)
            _logger.LogWarning("No runtime backup to restore");
        var ok = _runtimeStatus.BackupPresent && await _runtimeService.RestoreOriginalAsync(GamePath);
        RefreshRuntimeState();
        await _dialogService.ShowMessageAsync(
            L("settings.section.runtime"),
            L(ok ? "status.runtime_restored" : "status.runtime_restore_failed"));
    }

    [RelayCommand]
    private async Task SaveAsync(Avalonia.Controls.Window dialog)
    {
        // Check the new storage folder before closing, so the user can still fix it.
        // The move itself runs after the dialog closes (MainWindowViewModel.OpenSettingsAsync).
        var messageKey = _storageMove.Check(_originalStoragePath, StoragePath) switch
        {
            StorageMoveCheck.InvalidPath     => "dialog.storage_invalid_message",
            StorageMoveCheck.NotEmpty        => "dialog.storage_not_empty_message",
            StorageMoveCheck.InsideMovedData => "dialog.storage_inside_data_message",
            _                                => null
        };
        if (messageKey != null)
        {
            _logger.LogInformation("Storage folder {Path} rejected: {Reason}", StoragePath, messageKey);
            await _dialogService.ShowMessageAsync(L("dialog.storage_move_title"), L(messageKey, StoragePath));
            return;
        }

        Saved = true;
        dialog.Close();
    }

    [RelayCommand]
    private void Cancel(Avalonia.Controls.Window dialog)
    {
        Saved = false;
        dialog.Close();
    }
}