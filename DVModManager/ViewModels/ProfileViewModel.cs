using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DVModManager.Helpers;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.Logging;

namespace DVModManager.ViewModels;

public partial class ProfileViewModel : ViewModelBase
{
    private readonly IProfileService _profileService;
    private readonly IDialogService _dialogService;
    private readonly ISettingsService _settings;
    private readonly ILocalizationService _loc;
    private readonly ILogger<ProfileViewModel> _logger;
    private string _profilesPath = "";

    [ObservableProperty] private ObservableCollection<ModProfile> _profiles = [];
    [ObservableProperty] private ModProfile? _selectedProfile;
    [ObservableProperty] private string _newProfileName = "";

    /// <summary>Name of the modpack being imported, shown as a pending row until it is saved.</summary>
    [ObservableProperty] private string? _importingProfileName;
    [ObservableProperty] private bool _isImporting;

    public bool Applied { get; private set; }
    public string? AppliedProfileName { get; private set; }

    public event EventHandler<string>? ProfileApplyRequested;

    /// <summary>
    /// Imports a profile file and returns its name when the user wants it activated.
    /// Set by the caller before the dialog opens, so every import entry point behaves the same.
    /// The second argument is called with the profile's final name once a long import starts.
    /// </summary>
    public Func<string, Action<string>, Task<string?>>? ImportProfileFile { get; set; }

    /// <summary>
    /// Lets the user pick a game save and stores a profile from it. Returns the new profile's name,
    /// or null when none was created. Set by the caller before the dialog opens.
    /// </summary>
    public Func<Task<string?>>? CreateProfileFromSave { get; set; }

    /// <summary>
    /// Asks for a new name for the named profile and renames it. Returns the new name, or null
    /// when nothing was renamed. Set by the caller before the dialog opens.
    /// </summary>
    public Func<string, Task<string?>>? RenameProfile { get; set; }

    /// <summary>
    /// The installed mods, used to leave client-only or host-only mods out of an export.
    /// Set by the caller before the dialog opens.
    /// </summary>
    public Func<IReadOnlyList<ModInfo>>? InstalledMods { get; set; }

    public ProfileViewModel(IProfileService profileService, IDialogService dialogService,
        ISettingsService settings, ILocalizationService loc, ILogger<ProfileViewModel> logger)
    {
        _logger = logger;
        _profileService = profileService;
        _dialogService = dialogService;
        _settings = settings;
        _loc = loc;
    }

    public async Task LoadProfilesAsync(string profilesPath)
    {
        _profilesPath = profilesPath;
        var list = await _profileService.GetProfilesAsync(profilesPath);
        Profiles.Clear();
        foreach (var p in list) Profiles.Add(p);
    }

    [RelayCommand]
    private void SelectProfile(ModProfile profile) => SelectedProfile = profile;

    [RelayCommand]
    private async Task ApplySelectedAsync(Avalonia.Controls.Window dialog)
    {
        if (SelectedProfile == null) return;
        AppliedProfileName = SelectedProfile.Name;
        Applied = true;
        ProfileApplyRequested?.Invoke(this, SelectedProfile.Name);
        dialog.Close();
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedProfile == null) return;
        var confirmed = await _dialogService.ConfirmAsync(
            _loc.GetString("dialog.delete_profile_title"),
            _loc.GetString("dialog.delete_profile_message", SelectedProfile.Name));
        if (!confirmed)
        {
            _logger.LogInformation("Deleting profile {Name} cancelled", SelectedProfile.Name);
            return;
        }

        await _profileService.DeleteProfileAsync(SelectedProfile.Name, _profilesPath);
        Profiles.Remove(SelectedProfile);
        SelectedProfile = null;
    }

    [RelayCommand]
    private async Task RenameSelectedAsync()
    {
        if (SelectedProfile == null || RenameProfile == null) return;

        var renamed = await RenameProfile(SelectedProfile.Name);
        if (renamed == null) return;

        await LoadProfilesAsync(_profilesPath);
        SelectedProfile = Profiles.FirstOrDefault(p => p.Name == renamed);
    }

    [RelayCommand]
    private async Task ExportSelectedAsync()
    {
        if (SelectedProfile == null) return;

        var installed = InstalledMods?.Invoke() ?? [];
        var multiplayerList = MultiplayerCompatibilityCatalog.ForInstalled(installed);

        var exportTitle = _loc.GetString("export.choose_format.title");
        var (choice, includeSettings, includeClient, includeHost) =
            await _dialogService.ShowExportOptionsAsync(exportTitle, multiplayerList != null);

        if (choice == ExportOption.Cancel)
        {
            LogExportCancelled("format choice");
            return;
        }

        var profile = multiplayerList != null && !(includeClient && includeHost)
            ? ProfileExportFilter.Apply(SelectedProfile, installed, multiplayerList, includeClient, includeHost)
            : SelectedProfile;

        if (choice == ExportOption.Json && !includeSettings)
        {
            var path = await _dialogService.SaveFileAsync(exportTitle,
                _loc.GetString("file.filter.json_profile"), ["json"], profile.Name + ".json");
            if (path == null)
            {
                LogExportCancelled("file selection");
                return;
            }
            await _profileService.ExportProfileAsync(profile, path);
            return;
        }

        var gamePath = _settings.Settings.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return;

        // ZIP: a modpack with the mods the user picks, or a JSON export that carries settings
        // (profile.json + config/ only). profile.json lists every mod either way.
        IReadOnlySet<string> bundled = new HashSet<string>();
        if (choice == ExportOption.Zip && profile.Mods.Count > 0)
        {
            var selected = await _dialogService.ShowZipModSelectionAsync(
                _profileService.GetZipExportCandidates(profile, gamePath));
            if (selected == null)
            {
                LogExportCancelled("mod selection");
                return;
            }
            bundled = selected;
        }

        if (bundled.Count > 0)
        {
            var confirmed = await _dialogService.ConfirmAsync(
                _loc.GetString("export.zip_warning.title"),
                _loc.GetString("export.zip_warning.message"));
            if (!confirmed)
            {
                LogExportCancelled("bundling warning");
                return;
            }
        }

        var filter = bundled.Count == 0 && includeSettings ? "file.filter.zip_profile_settings" : "file.filter.zip_modpack";
        var zipPath = await _dialogService.SaveFileAsync(exportTitle, _loc.GetString(filter),
            ["zip"], profile.Name + ".zip");
        if (zipPath == null)
        {
            LogExportCancelled("file selection");
            return;
        }

        await _profileService.ExportProfileAsZipAsync(profile, gamePath, zipPath,
            includeMods: bundled.Count > 0, includeSettings, bundled);
    }

    private void LogExportCancelled(string step) =>
        _logger.LogInformation("Export of profile {Name} cancelled at the {Step}", SelectedProfile?.Name, step);

    [RelayCommand]
    private async Task ImportAsync(Avalonia.Controls.Window dialog)
    {
        if (ImportProfileFile == null) return;

        var path = await _dialogService.OpenFileAsync(
            _loc.GetString("dialog.import_profile"),
            _loc.GetString("file.filter.profile_or_modpack"), ["json", "zip"]);
        if (path == null)
        {
            _logger.LogInformation("Profile import cancelled at the file selection");
            return;
        }

        string? toActivate;
        IsImporting = true;
        try
        {
            toActivate = await ImportProfileFile(path, name => ImportingProfileName = name);
        }
        finally
        {
            ImportingProfileName = null;
            IsImporting = false;
        }
        await LoadProfilesAsync(_profilesPath);
        if (toActivate == null) return;

        // Same hand-off as the Apply button: the main window applies once the dialog is closed.
        AppliedProfileName = toActivate;
        Applied = true;
        ProfileApplyRequested?.Invoke(this, toActivate);
        dialog.Close();
    }

    [RelayCommand]
    private async Task ImportFromSaveAsync()
    {
        if (CreateProfileFromSave == null) return;

        string? created;
        IsImporting = true;
        try
        {
            created = await CreateProfileFromSave();
        }
        finally
        {
            IsImporting = false;
        }
        if (created == null) return;

        // Selected only: the user applies it when they want to.
        await LoadProfilesAsync(_profilesPath);
        SelectedProfile = Profiles.FirstOrDefault(p =>
            string.Equals(p.Name, created, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private void Cancel(Avalonia.Controls.Window dialog) => dialog.Close();
}