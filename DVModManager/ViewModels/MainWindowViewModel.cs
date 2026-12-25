using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DVModManager.Helpers;
using DVModManager.Models;
using DVModManager.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DVModManager.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    // ── Services ──────────────────────────────────────────────────────────────
    private readonly ISettingsService _settings;
    private readonly IGameDetectionService _gameDetection;
    private readonly IModDiscoveryService _modDiscovery;
    private readonly IModInstallService _modInstall;
    private readonly IVersionCacheService _versionCache;
    private readonly IProfileService _profileService;
    private readonly IUpdateService _updateService;
    private readonly IManagerUpdateService _managerUpdate;
    private readonly IDialogService _dialogService;
    private readonly ILocalizationService _localization;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IUmmLoaderService _loaderService;
    private readonly IStorageMoveService _storageMove;
    private readonly IUmmParamsService _ummParams;
    private readonly ISaveGameService _saveGames;
    private readonly Microsoft.Extensions.Logging.ILogger<MainWindowViewModel> _logger;

    // ── Observable state ──────────────────────────────────────────────────────
    [ObservableProperty] private ObservableCollection<ModItemViewModel> _availableMods = [];
    [ObservableProperty] private ObservableCollection<ModItemViewModel> _activeMods = [];
    [ObservableProperty] private ModItemViewModel? _selectedMod;
    [ObservableProperty] private ModGroupHeaderViewModel? _selectedGroup;
    [ObservableProperty] private bool _isGameRunning;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = "";
    [ObservableProperty] private string _selectedProfileName = "";
    [ObservableProperty] private ObservableCollection<string> _profileNames = [];
    // The dropdown's items: the profile names, then NewProfileEntry.Instance.
    [ObservableProperty] private ObservableCollection<object> _profileChoices = [];
    [ObservableProperty] private object? _selectedProfileChoice;
    [ObservableProperty] private string _windowTitle = "DV Mod Manager";
    [ObservableProperty] private string _panelAvailableHeader = "Available Mods";
    [ObservableProperty] private string _panelActiveHeader = "Active Mods";

    // ── App version / update ───────────────────────────────────────────────────
    private const string ManagerUpdateRepository = "https://raw.githubusercontent.com/Fuggschen/DVModManager/main/DVModManager/repository.json";

    public string AppVersion { get; } = StripMetadata(
        Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
        ?? "0.0.0");

    private static string StripMetadata(string version)
    {
        var plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }

    [ObservableProperty] private bool _hasManagerUpdate;
    [ObservableProperty] private string _latestManagerVersion = "";
    [ObservableProperty] private string _managerUpdateUrl = "";
    [ObservableProperty] private string _appVersionLabel = "";

    // ── Companion mod state ───────────────────────────────────────────────────
    private const string CompanionModId = "DVModProfiles";
    private const string CompanionModRepository = "https://raw.githubusercontent.com/Fuggschen/DVModManager/main/DVModProfiles/repository.json";

    [ObservableProperty] private bool _isCompanionModInstalled;
    [ObservableProperty] private bool _isCompanionModInactive;
    [ObservableProperty] private string _companionButtonKey = "button.install_companion";

    /// <summary>Localized text for the companion button (computed from CompanionButtonKey).</summary>
    public string CompanionButtonContent => _localization.GetString(CompanionButtonKey);

    partial void OnCompanionButtonKeyChanged(string value)
    {
        OnPropertyChanged(nameof(CompanionButtonContent));
    }

    /// <summary>Checks whether the companion mod exists in either available or active mods.</summary>
    private void UpdateCompanionModState()
    {
        var companion = AvailableMods.Concat(ActiveMods)
            .FirstOrDefault(m => string.Equals(m.Id, CompanionModId, StringComparison.OrdinalIgnoreCase));
        IsCompanionModInstalled = companion != null;
        IsCompanionModInactive = companion != null && !companion.IsActive;
        CompanionButtonKey = companion switch
        {
            null => "button.install_companion",
            { IsActive: true } => "button.activated_companion",
            _ => "button.activate_companion"
        };
        InstallCompanionModCommand.NotifyCanExecuteChanged();
    }

    //  UMM loader startup check

    /// <summary>
    /// When the game path is set but no UMM loader is installed, prompt the
    /// user to install it (install happens on confirmation).
    /// </summary>
    private async Task PromptLoaderInstallIfMissingAsync()
    {
        var gamePath = _settings.Settings.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return;

        try
        {
            var status = _loaderService.GetStatus(gamePath);
            if (status.IsInstalled) return;

            _logger.LogInformation("UMM loader not installed, asking to install it");
            var confirmed = await _dialogService.ConfirmAsync(
                _localization.GetString("loader.install_confirm.title"),
                _localization.GetString("loader.install_confirm.message"));
            if (!confirmed)
            {
                _logger.LogInformation("UMM loader install declined");
                return;
            }

            SetBusy(_localization.GetString("busy.installing_loader"));
            var ok = await _loaderService.InstallAsync(gamePath,
                source: AppSettings.ParseUmmSource(_settings.Settings.UmmSource));
            ClearBusy();

            var installed = _loaderService.GetStatus(gamePath);
            StatusMessage = ok
                ? _localization.GetString("status.loader_installed",
                    installed.InstalledVersion ?? "?", installed.ActiveMethod?.ToString() ?? "?")
                : _localization.GetString("status.loader_install_failed");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UMM loader startup check failed");
        }
    }

    //  Version history for selected mod 
    [ObservableProperty] private IReadOnlyList<ModVersion> _selectedModVersionHistory = [];
    [ObservableProperty] private ModVersion? _selectedHistoryVersion;

    partial void OnSelectedModChanged(ModItemViewModel? value)
    {
        _ = LoadVersionHistoryForSelectedAsync(value);
        UpdateRequirementState();
    }

    private async Task LoadVersionHistoryForSelectedAsync(ModItemViewModel? mod)
    {
        if (mod == null) { SelectedModVersionHistory = []; return; }
        SelectedModVersionHistory = await _versionCache.GetVersionHistoryAsync(
            mod.Id, _settings.Settings.StoragePath);
    }

    // ── Filter state ──────────────────────────────────────────────────────────────
    [ObservableProperty] private string _availableFilter = "";
    [ObservableProperty] private string _activeFilter = "";
    // Mixed list: ModGroupHeaderViewModel | ModItemViewModel
    [ObservableProperty] private ObservableCollection<object> _filteredAvailableMods = [];
    [ObservableProperty] private ObservableCollection<object> _filteredActiveMods = [];

    public MainWindowViewModel(
        ISettingsService settings,
        IGameDetectionService gameDetection,
        IModDiscoveryService modDiscovery,
        IModInstallService modInstall,
        IVersionCacheService versionCache,
        IProfileService profileService,
        IUpdateService updateService,
        IManagerUpdateService managerUpdate,
        IDialogService dialogService,
        ILocalizationService localization,
        IHttpClientFactory httpFactory,
        IUmmLoaderService loaderService,
        IStorageMoveService storageMove,
        IUmmParamsService ummParams,
        ISaveGameService saveGames,
        Microsoft.Extensions.Logging.ILogger<MainWindowViewModel> logger)
    {
        _logger = logger;
        _httpFactory = httpFactory;
        _settings = settings;
        _gameDetection = gameDetection;
        _modDiscovery = modDiscovery;
        _modInstall = modInstall;
        _versionCache = versionCache;
        _profileService = profileService;
        _updateService = updateService;
        _managerUpdate = managerUpdate;
        _dialogService = dialogService;
        _localization = localization;
        _loaderService = loaderService;
        _storageMove = storageMove;
        _ummParams = ummParams;
        _saveGames = saveGames;

        _gameDetection.GameRunningChanged += OnGameRunningChanged;
        _modDiscovery.ModsChanged += OnModsChangedExternally;
        _localization.LanguageChanged += (_, _) => UpdateLocalizedStrings();

        IsGameRunning = _gameDetection.IsGameRunning();
        UpdateLocalizedStrings();
        _ = CheckManagerUpdateAsync();
    }

    partial void OnAvailableFilterChanged(string value) => ApplyGroupedFilters();
    partial void OnActiveFilterChanged(string value) => ApplyGroupedFilters();

    partial void OnSelectedProfileNameChanged(string value)
    {
        ShowSelectedProfile();

        // Auto-apply when user picks an existing saved profile from the dropdown
        if (!ProfileNames.Contains(value) || value == _settings.Settings.ActiveProfileName) return;

        if (IsBusy || IsGameRunning || _isApplyingProfile || _isImportingModpack)
        {
            // Snap back so the dropdown never shows a profile that was not applied;
            // re-picking it would otherwise be a no-op since the value didn't change.
            _logger.LogInformation("Switch to profile {Name} blocked, {Reason}", value,
                IsGameRunning ? "the game is running" : "another operation is running");
            StatusMessage = _localization.GetString(
                IsGameRunning ? "status.game_running_locked" : "status.profile_switch_blocked");
            var active = _settings.Settings.ActiveProfileName;
            Dispatcher.UIThread.Post(() => SelectedProfileName = active);
            return;
        }

        _ = ApplyProfileAsync(value);
    }

    partial void OnSelectedProfileChoiceChanged(object? value)
    {
        // Null comes from the ComboBox while its items are rebuilt and changes nothing.
        switch (value)
        {
            case string name:
                SelectedProfileName = name;
                break;
            case NewProfileEntry:
                // "New…" is not a profile, so the dropdown goes back to the selected one.
                Dispatcher.UIThread.Post(ShowSelectedProfile);
                _ = CreateProfileFromActiveModsAsync();
                break;
        }
    }

    private void ShowSelectedProfile() =>
        SelectedProfileChoice = ProfileNames.Contains(SelectedProfileName) ? SelectedProfileName : null;

    private void ApplyFilters() => ApplyGroupedFilters(); // kept for call-sites not yet updated

    private void ApplyGroupedFilters()
    {
        var groups = _settings.Settings.ModGroups;
        var availableQuery = ModSearchQuery.Parse(AvailableFilter);
        var activeQuery    = ModSearchQuery.Parse(ActiveFilter);

        // The search also matches the name of the group a mod is saved in
        var groupNameByModId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            foreach (var modId in group.ModIds)
                groupNameByModId.TryAdd(modId, group.Name);

        bool Matches(ModItemViewModel vm, ModSearchQuery query) =>
            query.IsEmpty ||
            query.Matches(vm.DisplayName, vm.Author, groupNameByModId.GetValueOrDefault(vm.Id));

        void AddUpdatesSection(ObservableCollection<object> target, IEnumerable<ModItemViewModel> mods,
            ModSearchQuery query, HashSet<string> collapsed, string panel)
        {
            var items = mods.Where(m => m.HasUpdate && Matches(m, query)).ToList();
            if (items.Count == 0) return;
            var id = ModGroupHeaderViewModel.UpdatesSectionId;
            var isCollapsed = collapsed.Contains(id);
            target.Add(new ModGroupHeaderViewModel(
                id, _localization.GetString("group.updates_available"), items.Count, isCollapsed, panel,
                onRename: (_, _) => Task.CompletedTask,
                onDelete: _ => Task.CompletedTask,
                onToggle: ToggleGroupCollapseAsync));
            foreach (var item in items)
            {
                item.GroupId = id;
                if (!isCollapsed) target.Add(item);
            }
        }

        var collapsedAvailable = _settings.Settings.CollapsedGroupIdsAvailable;
        var collapsedActive    = _settings.Settings.CollapsedGroupIdsActive;

        // Index mods by ID for quick lookup
        var availableById = new Dictionary<string, ModItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in AvailableMods) if (!string.IsNullOrEmpty(m.Id)) availableById[m.Id] = m;
        var activeById = new Dictionary<string, ModItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in ActiveMods) if (!string.IsNullOrEmpty(m.Id)) activeById[m.Id] = m;

        var newAvailable = new ObservableCollection<object>();
        var newActive    = new ObservableCollection<object>();

        // Track which mods have been placed into a group
        var groupedAvailable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groupedActive    = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Mods with a pending update leave their group and sit in a section at the top.
        AddUpdatesSection(newAvailable, AvailableMods, availableQuery, collapsedAvailable, "available");
        AddUpdatesSection(newActive, ActiveMods, activeQuery, collapsedActive, "active");

        foreach (var group in groups)
        {
            bool isCollapsedAvail = collapsedAvailable.Contains(group.Id);

            // ---- Available panel ----
            var availItems = new List<ModItemViewModel>();
            foreach (var modId in group.ModIds)
            {
                if (availableById.TryGetValue(modId, out var vm))
                {
                    if (!vm.HasUpdate && Matches(vm, availableQuery))
                    {
                        vm.GroupId = group.Id;
                        availItems.Add(vm);
                        groupedAvailable.Add(modId);
                    }
                }
                else if (!activeById.ContainsKey(modId))
                {
                    // On disk in neither panel — ghost it in Available
                    var ghost = ModItemViewModel.CreateMissing(modId);
                    ghost.GroupId = group.Id;
                    if (Matches(ghost, availableQuery))
                    {
                        availItems.Add(ghost);
                        groupedAvailable.Add(modId);
                    }
                }
            }
            bool belongsToAvailable = group.Panel == null || group.Panel == "available";
            // Show in available panel if: belongs there with items/empty, OR has mods present
            if ((belongsToAvailable && (availItems.Count > 0 || group.ModIds.Count == 0))
                || availItems.Count > 0)
            {
                newAvailable.Add(BuildHeader(group, availItems.Count, isCollapsedAvail, "available"));
                if (!isCollapsedAvail)
                    foreach (var item in availItems) newAvailable.Add(item);
            }

            // ---- Active panel ----
            bool isCollapsedActive = collapsedActive.Contains(group.Id);
            var activeItems = new List<ModItemViewModel>();
            foreach (var modId in group.ModIds)
            {
                if (activeById.TryGetValue(modId, out var vm))
                {
                    if (!vm.HasUpdate && Matches(vm, activeQuery))
                    {
                        vm.GroupId = group.Id;
                        activeItems.Add(vm);
                        groupedActive.Add(modId);
                    }
                }
            }
            bool belongsToActive = group.Panel == null || group.Panel == "active";
            // Show in active panel if: belongs there with items/empty, OR has mods present
            if ((belongsToActive && (activeItems.Count > 0 || group.ModIds.Count == 0))
                || activeItems.Count > 0)
            {
                newActive.Add(BuildHeader(group, activeItems.Count, isCollapsedActive, "active"));
                if (!isCollapsedActive)
                    foreach (var item in activeItems) newActive.Add(item);
            }
        }

        // Ungrouped mods at the bottom
        foreach (var vm in AvailableMods)
        {
            if (!groupedAvailable.Contains(vm.Id) && !vm.HasUpdate && Matches(vm, availableQuery))
            {
                vm.GroupId = null;
                newAvailable.Add(vm);
            }
        }
        foreach (var vm in ActiveMods)
        {
            if (!groupedActive.Contains(vm.Id) && !vm.HasUpdate && Matches(vm, activeQuery))
            {
                vm.GroupId = null;
                newActive.Add(vm);
            }
        }

        // Dispose stale headers/ghosts before dropping them (H9): both are
        // recreated on every call and would otherwise accumulate event handlers
        // on the singleton localization service.
        foreach (var item in FilteredAvailableMods.Concat(FilteredActiveMods))
        {
            switch (item)
            {
                case ModGroupHeaderViewModel header:
                    header.Dispose();
                    break;
                case ModItemViewModel ghost when ghost.IsMissing:
                    ghost.Dispose();
                    break;
            }
        }

        FilteredAvailableMods = newAvailable;
        FilteredActiveMods    = newActive;
        UpdateRequirementState();
    }

    // ── Requirements between mods ─────────────────────────────────────────────

    /// <summary>Installed mods that require the selected mod, for the detail panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedModRequiredBy))]
    private IReadOnlyList<RequiredByDisplayItem> _selectedModRequiredBy = [];
    public bool HasSelectedModRequiredBy => SelectedModRequiredBy.Count > 0;
    /// <summary>The selected mod's requirements and whether each is met, for the detail panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedModRequires))]
    private IReadOnlyList<RequiresDisplayItem> _selectedModRequires = [];
    public bool HasSelectedModRequires => SelectedModRequires.Count > 0;
    /// <summary>True while an active mod requires a mod that is not installed, inactive or too old.</summary>
    [ObservableProperty] private bool _hasUnmetRequirements;
    [ObservableProperty] private string _startGameTooltip = "";

    private List<ModInfo> ActiveModInfos() => ActiveMods.Select(m => m.ModInfo).ToList();
    private List<ModInfo> InactiveModInfos() => AvailableMods.Select(m => m.ModInfo).ToList();

    /// <summary>Recomputes the Start Game warning and the selected mod's "Required by" list.</summary>
    private void UpdateRequirementState()
    {
        HasUnmetRequirements = ModRequirements.FindUnmet(ActiveModInfos(), InactiveModInfos()).Count > 0;
        StartGameTooltip = _localization.GetString(HasUnmetRequirements
            ? "toolbar.start_game.tooltip_unmet"
            : "toolbar.start_game.tooltip");

        var selected = SelectedMod;
        if (selected == null || selected.IsMissing || string.IsNullOrEmpty(selected.Id))
        {
            SelectedModRequiredBy = [];
            SelectedModRequires = [];
            return;
        }
        SelectedModRequires = ModRequirements
            .Check(selected.ModInfo, ActiveModInfos(), InactiveModInfos())
            .Select(s => new RequiresDisplayItem(DescribeRequirement(s), s.Reason == null))
            .ToList();
        var active = ActiveModInfos().ToHashSet();
        SelectedModRequiredBy = ModRequirements
            .FindDependents(selected.Id, ActiveMods.Concat(AvailableMods).Select(m => m.ModInfo))
            .Select(m => active.Contains(m)
                ? new RequiredByDisplayItem(m.EffectiveDisplayName, true)
                : new RequiredByDisplayItem(_localization.GetString("mod.name_inactive", m.EffectiveDisplayName), false))
            .ToList();
    }

    /// <summary>
    /// Asks before deactivating mods that other active mods require. Returns the mods to
    /// deactivate: <paramref name="targets"/>, plus every active mod that requires them,
    /// directly or through another one, if the user chose that. Returns null if the user
    /// cancelled. Shows nothing when no other active mod requires the targets.
    /// With <paramref name="inGame"/> it asks about disabling the targets in-game instead,
    /// and only active mods that are still enabled in-game count as dependents.
    /// </summary>
    private async Task<List<ModItemViewModel>?> ConfirmDeactivationAsync(
        IReadOnlyList<ModItemViewModel> targets, bool inGame = false)
    {
        var active = inGame
            ? ActiveModInfos().Where(m => m.UmmEnabled).ToList()
            : ActiveModInfos();
        var targetInfos = targets.Select(t => t.ModInfo).ToHashSet();
        var dependents = ModRequirements.FindDependentsRecursive(targetInfos, active);
        if (dependents.Count == 0) return targets.ToList();

        // Mods deactivated in the same action don't count as dependents.
        var direct = new HashSet<ModInfo>();
        var lines = new List<string>();
        var logParts = new List<string>();
        foreach (var target in targets)
        {
            var requiredBy = ModRequirements.FindDependents(target.Id, active)
                .Where(d => !targetInfos.Contains(d))
                .ToList();
            if (requiredBy.Count == 0) continue;
            direct.UnionWith(requiredBy);
            lines.Add("• " + _localization.GetString("dialog.required_by_line",
                target.DisplayName, string.Join(", ", requiredBy.Select(d => d.EffectiveDisplayName))));
            logParts.Add($"{target.Id} required by {string.Join(", ", requiredBy.Select(d => d.Id))}");
        }

        var separator = Environment.NewLine + Environment.NewLine;
        var list = string.Join(Environment.NewLine, lines);
        // The "deactivate all" button also takes mods that require a dependent, so list those too.
        var indirect = dependents.Where(d => !direct.Contains(d)).ToList();
        if (indirect.Count > 0)
            list += separator + _localization.GetString("dialog.required_by_indirect",
                string.Join(", ", indirect.Select(d => d.EffectiveDisplayName)));

        var choice = await _dialogService.ShowRequiredByWarningAsync(
            _localization.GetString(inGame ? "dialog.required_by_message_in_game" : "dialog.required_by_message",
                list, separator),
            inGame);
        var action = inGame ? "Disabling in-game" : "Deactivating";
        var chosenIds = string.Join(", ", targets.Select(t => t.Id));
        var requiredBySummary = string.Join("; ", logParts);
        switch (choice)
        {
            case RequiredByChoice.DeactivateChosen:
                _logger.LogInformation("{Action} {Mods} although other active mods require them: {RequiredBy}",
                    action, chosenIds, requiredBySummary);
                return targets.ToList();
            case RequiredByChoice.DeactivateAll:
                var dependentVms = ActiveMods.Where(m => dependents.Contains(m.ModInfo)).ToList();
                _logger.LogInformation("{Action} {Mods} together with the mods that require them: {Dependents}",
                    action, chosenIds, string.Join(", ", dependentVms.Select(d => d.Id)));
                return targets.Concat(dependentVms).ToList();
            default:
                _logger.LogInformation("{Action} {Mods} cancelled: {RequiredBy}", action, chosenIds, requiredBySummary);
                return null;
        }
    }

    /// <summary>Deactivates each mod and moves it to Available. Returns how many succeeded.</summary>
    private async Task<int> DeactivateEachAsync(IEnumerable<ModItemViewModel> mods)
    {
        int deactivated = 0;
        foreach (var target in mods)
        {
            var success = await _modInstall.DeactivateModAsync(target.ModInfo, _settings.Settings.GamePath!);
            if (success) { target.SyncFromModel(); MoveToInactive(target); deactivated++; }
        }
        return deactivated;
    }

    private ModGroupHeaderViewModel BuildHeader(ModGroup group, int count, bool isCollapsed, string panel) =>
        new(
            group.Id, group.Name, count, isCollapsed, panel,
            onRename: RenameGroupAsync,
            onDelete: DeleteGroupAsync,
            onToggle: ToggleGroupCollapseAsync);

    // ── Group operations ──────────────────────────────────────────────────────

    [RelayCommand]
    private async Task AddGroupAsync(string? panel)
    {
        var group = new ModGroup { Id = Guid.NewGuid().ToString(), Name = _localization.GetString("dialog.new_group"), Panel = panel };
        _settings.Settings.ModGroups.Add(group);
        await _settings.SaveAsync();
        ApplyGroupedFilters();
    }

    private async Task RenameGroupAsync(string groupId, string newName)
    {
        var group = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == groupId);
        if (group == null) return;
        group.Name = newName;
        await _settings.SaveAsync();
        ApplyGroupedFilters();
    }

    private async Task DeleteGroupAsync(string groupId)
    {
        var group = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == groupId);
        if (group == null) return;
        // Clear GroupId on all mods that were in this group
        foreach (var vm in AvailableMods.Concat(ActiveMods))
            if (vm.GroupId == groupId) vm.GroupId = null;
        _settings.Settings.ModGroups.Remove(group);
        _settings.Settings.CollapsedGroupIdsAvailable.Remove(groupId);
        _settings.Settings.CollapsedGroupIdsActive.Remove(groupId);
        await _settings.SaveAsync();
        ApplyGroupedFilters();
    }

    private async Task ToggleGroupCollapseAsync(string groupId, bool isCollapsed, string panel)
    {
        var set = panel == "active"
            ? _settings.Settings.CollapsedGroupIdsActive
            : _settings.Settings.CollapsedGroupIdsAvailable;

        if (isCollapsed) set.Add(groupId);
        else             set.Remove(groupId);

        await _settings.SaveAsync();
        ApplyGroupedFilters();
    }

    public async Task AssignModToGroupAsync(string modId, string? groupId)
    {
        // Remove from any existing group
        foreach (var g in _settings.Settings.ModGroups)
            g.ModIds.Remove(modId);

        // Add to new group if specified
        if (groupId != null)
        {
            var target = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == groupId);
            if (target != null && !target.ModIds.Contains(modId))
                target.ModIds.Add(modId);
        }

        await _settings.SaveAsync();
        ApplyGroupedFilters();
    }

    public async Task AssignModsToGroupAsync(IEnumerable<string> modIds, string? groupId)
    {
        foreach (var modId in modIds)
        {
            foreach (var g in _settings.Settings.ModGroups)
                g.ModIds.Remove(modId);

            if (groupId != null)
            {
                var target = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == groupId);
                if (target != null && !target.ModIds.Contains(modId))
                    target.ModIds.Add(modId);
            }
        }

        await _settings.SaveAsync();
        ApplyGroupedFilters();
        ClearChecks();
    }

    public async Task RemoveMissingModFromGroupAsync(string modId)
    {
        foreach (var g in _settings.Settings.ModGroups)
            g.ModIds.Remove(modId);
        await _settings.SaveAsync();
        ApplyGroupedFilters();
    }

    // ── Startup ───────────────────────────────────────────────────────────────

    public async Task InitializeAsync()
    {
        try
        {
            await _settings.LoadAsync();
            _logger.LogInformation("DV Mod Manager {Version} started on {OS}",
                AppVersion, System.Runtime.InteropServices.RuntimeInformation.OSDescription);
            
            // Apply language from persisted settings
            if (!string.IsNullOrEmpty(_settings.Settings.Language))
                _localization.SetLanguage(_settings.Settings.Language);
            
            SelectedProfileName = _settings.Settings.ActiveProfileName;
            UpdateLocalizedStrings();

            if (string.IsNullOrEmpty(_settings.Settings.GamePath))
            {
                _settings.Settings.GamePath = _gameDetection.DetectGamePath();
                if (_settings.Settings.GamePath != null)
                {
                    _logger.LogInformation("Game detected at {Path}", _settings.Settings.GamePath);
                    StatusMessage = _localization.GetString("status.detected_game", _settings.Settings.GamePath);
                    await _settings.SaveAsync();
                }
                else
                {
                    _logger.LogInformation("Game path not set and the game was not detected, asking for the game folder");
                    StatusMessage = _localization.GetString("status.game_path_not_set");
                    await PromptGamePathAsync();
                    return;
                }
            }
            else
            {
                _logger.LogInformation("Game path {Path}", _settings.Settings.GamePath);
            }

            // Once per start, not per refresh: the renames would trigger the folder watcher.
            if (!IsGameRunning)
                await _modInstall.RepairLegacyConflictFoldersAsync(_settings.Settings.GamePath!);

            await RefreshModsAsync();
            await RefreshProfileListAsync();
            _logger.LogInformation("{Active} active and {Inactive} inactive mod(s), profile {Profile}",
                ActiveMods.Count, AvailableMods.Count, _settings.Settings.ActiveProfileName);

            _ = _modInstall.CleanUpLeftoversAsync(_settings.Settings.StoragePath);

            if (_settings.Settings.AutoCheckUpdatesOnStartup)
                _ = CheckUpdatesAsync();

            // Prompt to install the UMM loader when the game has none
            await PromptLoaderInstallIfMissingAsync();

            _modDiscovery.StartWatching(_settings.Settings.GamePath!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Startup failed");
            StatusMessage = _localization.GetString("status.startup_error", ex.Message);
        }
    }

    // ── Mod operations ────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task ActivateSelectedModAsync()
    {
        if (_settings.Settings.GamePath == null) return;

        // Multiple mods checked — activate all checked available mods
        var checkedTargets = AvailableMods.Where(m => m.IsChecked).ToList();
        if (checkedTargets.Count >= 2)
        {
            _logger.LogInformation("Activating {Count} checked mod(s)", checkedTargets.Count);
            SetBusy(_localization.GetString("status.activating_group", checkedTargets.Count));
            int activated = 0;
            var blocked = new List<(ModItemViewModel Mod, List<string> Missing)>();
            foreach (var target in checkedTargets)
            {
                var missing = await AutoActivateDependenciesAsync(target);
                if (missing.Count > 0)
                {
                    blocked.Add((target, missing));
                    continue;
                }
                var success = await _modInstall.ActivateModAsync(target.ModInfo, _settings.Settings.GamePath);
                if (success)
                {
                    target.SyncFromModel();
                    MoveToActive(target);
                    await EnableRequirementsInGameAsync(target);
                    activated++;
                }
            }
            ClearBusy();
            var activatedAnyway = await HandleMissingDependenciesAsync(blocked);
            activated += activatedAnyway.Count;
            var missingDeps = blocked
                .Where(b => !activatedAnyway.Contains(b.Mod))
                .Select(b => $"{b.Mod.DisplayName} (missing: {string.Join(", ", b.Missing)})")
                .ToList();
            LogActivationResult(activated, checkedTargets.Count, missingDeps);
            StatusMessage = missingDeps.Count > 0
                ? _localization.GetString("status.activated_simple_missing_deps", activated, checkedTargets.Count, string.Join("; ", missingDeps))
                : _localization.GetString("status.activated_simple", activated, checkedTargets.Count);
            ClearChecks();
            return;
        }

        // Group selected — activate all available mods in the group
        if (SelectedGroup != null)
        {
            var group = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == SelectedGroup.GroupId);
            if (group == null) return;
            var targets = AvailableMods.Where(m => group.ModIds.Contains(m.Id)).ToList();
            if (targets.Count == 0) return;
            _logger.LogInformation("Activating {Count} mod(s) of group {Group}", targets.Count, group.Name);
            SetBusy(_localization.GetString("status.activating_group", targets.Count));
            int activated = 0;
            var blocked = new List<(ModItemViewModel Mod, List<string> Missing)>();
            foreach (var target in targets)
            {
                var missing = await AutoActivateDependenciesAsync(target);
                if (missing.Count > 0)
                {
                    blocked.Add((target, missing));
                    continue;
                }
                var success = await _modInstall.ActivateModAsync(target.ModInfo, _settings.Settings.GamePath);
                if (success)
                {
                    target.SyncFromModel();
                    MoveToActive(target);
                    await EnableRequirementsInGameAsync(target);
                    activated++;
                }
            }
            ClearBusy();
            var activatedAnyway = await HandleMissingDependenciesAsync(blocked);
            activated += activatedAnyway.Count;
            var missingDeps = blocked
                .Where(b => !activatedAnyway.Contains(b.Mod))
                .Select(b => $"{b.Mod.DisplayName} (missing: {string.Join(", ", b.Missing)})")
                .ToList();
            LogActivationResult(activated, targets.Count, missingDeps);
            StatusMessage = missingDeps.Count > 0
                ? _localization.GetString("status.activated_simple_missing_deps", activated, targets.Count, string.Join("; ", missingDeps))
                : _localization.GetString("status.activated_count", activated, targets.Count, group.Name);
            ClearChecks();
            return;
        }

        if (SelectedMod == null) return;

        // Capture before any await — ApplyFilters can null SelectedMod
        var mod = SelectedMod;
        var displayName = mod.DisplayName;

        _logger.LogInformation("Activating {ModId}", mod.Id);
        // Try to auto-activate any inactive dependencies first (recursive BFS)
        SetBusy(_localization.GetString("status.resolving_dependencies", displayName));
        var trulyMissing = await AutoActivateDependenciesAsync(mod);
        ClearBusy();
        if (trulyMissing.Count > 0)
        {
            var activatedAnyway = await HandleMissingDependenciesAsync([(mod, trulyMissing)]);
            if (activatedAnyway.Count == 0)
                _logger.LogInformation("{ModId} left inactive, missing dependencies: {Missing}",
                    mod.Id, string.Join(", ", trulyMissing));
            StatusMessage = activatedAnyway.Count > 0
                ? _localization.GetString("status.activated", displayName)
                : _localization.GetString("status.missing_dependencies", displayName, string.Join(", ", trulyMissing));
            ClearChecks();
            return;
        }

        SetBusy(_localization.GetString("status.activating_mod", displayName));
        var ok = await _modInstall.ActivateModAsync(mod.ModInfo, _settings.Settings.GamePath);
        ClearBusy();

        if (ok)
        {
            mod.SyncFromModel();
            MoveToActive(mod);
            await EnableRequirementsInGameAsync(mod);
            StatusMessage = _localization.GetString("status.activated", displayName);
        }
        else
        {
            StatusMessage = _localization.GetString("status.activation_failed", displayName);
        }
        ClearChecks();
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task DeactivateSelectedModAsync()
    {
        if (_settings.Settings.GamePath == null) return;

        // Multiple mods checked — deactivate all checked active mods
        var checkedTargets = ActiveMods.Where(m => m.IsChecked).ToList();
        if (checkedTargets.Count >= 2)
        {
            var toDeactivate = await ConfirmDeactivationAsync(checkedTargets);
            if (toDeactivate == null) return;
            _logger.LogInformation("Deactivating {Count} checked mod(s)", toDeactivate.Count);
            SetBusy(_localization.GetString("status.deactivating_group", toDeactivate.Count));
            var deactivated = await DeactivateEachAsync(toDeactivate);
            ClearBusy();
            _logger.LogInformation("Deactivated {Done} of {Count} mod(s)", deactivated, toDeactivate.Count);
            StatusMessage = _localization.GetString("status.deactivated_simple", deactivated, toDeactivate.Count);
            ClearChecks();
            return;
        }

        // Group selected — deactivate all active mods in the group
        if (SelectedGroup != null)
        {
            var group = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == SelectedGroup.GroupId);
            if (group == null) return;
            var targets = ActiveMods.Where(m => group.ModIds.Contains(m.Id)).ToList();
            if (targets.Count == 0) return;
            var toDeactivate = await ConfirmDeactivationAsync(targets);
            if (toDeactivate == null) return;
            _logger.LogInformation("Deactivating {Count} mod(s) of group {Group}", toDeactivate.Count, group.Name);
            SetBusy(_localization.GetString("status.deactivating_group", toDeactivate.Count));
            var deactivated = await DeactivateEachAsync(toDeactivate);
            ClearBusy();
            _logger.LogInformation("Deactivated {Done} of {Count} mod(s)", deactivated, toDeactivate.Count);
            // Mods that require the group's mods may sit outside the group, so the group name only fits without them.
            StatusMessage = toDeactivate.Count > targets.Count
                ? _localization.GetString("status.deactivated_simple", deactivated, toDeactivate.Count)
                : _localization.GetString("status.deactivated_count", deactivated, toDeactivate.Count, group.Name);
            ClearChecks();
            return;
        }

        if (SelectedMod == null) return;

        // Snapshot before the first await — a refresh during the await can clear SelectedMod (M5)
        var selectedVm = SelectedMod;
        var dn = selectedVm.DisplayName;

        if (ActiveMods.Contains(selectedVm))
        {
            var toDeactivate = await ConfirmDeactivationAsync([selectedVm]);
            if (toDeactivate == null) return;
            if (toDeactivate.Count > 1)
            {
                _logger.LogInformation("Deactivating {ModId} and {Count} mod(s) that require it", selectedVm.Id, toDeactivate.Count - 1);
                SetBusy(_localization.GetString("status.deactivating_group", toDeactivate.Count));
                var deactivated = await DeactivateEachAsync(toDeactivate);
                ClearBusy();
                _logger.LogInformation("Deactivated {Done} of {Count} mod(s)", deactivated, toDeactivate.Count);
                StatusMessage = _localization.GetString("status.deactivated_simple", deactivated, toDeactivate.Count);
                ClearChecks();
                return;
            }
        }

        _logger.LogInformation("Deactivating {ModId}", selectedVm.Id);
        SetBusy(_localization.GetString("status.deactivating_mod", dn));
        var success2 = await _modInstall.DeactivateModAsync(selectedVm.ModInfo, _settings.Settings.GamePath);
        ClearBusy();

        if (success2)
        {
            selectedVm.SyncFromModel();
            MoveToInactive(selectedVm);
            StatusMessage = _localization.GetString("status.deactivated", dn);
        }
        else
        {
            StatusMessage = _localization.GetString("status.deactivation_failed", dn);
        }
        ClearChecks();
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task InstallModFromFileAsync()
    {
        var paths = await _dialogService.OpenFilesAsync(
            _localization.GetString("install.button.tooltip"),
            _localization.GetString("file.filter.mod_archives"), ["zip", "json"]);
        if (paths.Count == 0)
        {
            _logger.LogInformation("Install from file cancelled");
            return;
        }
        if (_settings.Settings.GamePath == null) return;
        _logger.LogInformation("Install from file: {Files}", string.Join(", ", paths.Select(Path.GetFileName)));

        // If a single JSON file was selected, treat as profile import
        if (paths.Count == 1 && Path.GetExtension(paths[0]).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            var toActivate = await ImportProfileFileAsync(paths[0]);
            if (toActivate != null) await ApplyProfileAsync(toActivate);
            return;
        }

        // Filter to only .zip files
        var zipPaths = paths.Where(p => Path.GetExtension(p).Equals(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        if (zipPaths.Count == 0) return;

        var (modArchives, profileToApply) = await ImportModpacksAsync(zipPaths);
        if (modArchives.Count > 0) await InstallPickedArchivesAsync(modArchives, _settings.Settings.GamePath);
        if (profileToApply != null) await ApplyProfileAsync(profileToApply);
    }

    private async Task InstallPickedArchivesAsync(List<string> zipPaths, string gamePath)
    {
        // ── Regular mod archive install (one or multiple) ─────────────────
        var installedNames = new List<string>();
        var failedCount = 0;
        var declinedCount = 0;

        foreach (var zipPath in zipPaths)
        {
            SetBusy(_localization.GetString("busy.installing_mod", Path.GetFileName(zipPath)));
            var declined = false;
            var mods = await _modInstall.InstallFromArchiveAsync(
                zipPath, gamePath, _settings.Settings.StoragePath,
                confirmMultiple: async m =>
                {
                    var ok = await ConfirmMultipleModsAsync(zipPath, m);
                    declined = !ok;
                    return ok;
                });
            if (mods.Count > 0)
                installedNames.AddRange(mods.Select(m => m.EffectiveDisplayName));
            else if (declined)
                declinedCount++;
            else
                failedCount++;
        }

        await RefreshModsAsync();
        ClearBusy();
        _logger.LogInformation(
            "Install finished: {Installed} mod(s) installed, {Failed} archive(s) failed, {Declined} declined",
            installedNames.Count, failedCount, declinedCount);

        // A declined multi-mod archive is not a failure; nothing to report for it.
        if (installedNames.Count == 0 && failedCount == 0) return;

        if (zipPaths.Count - declinedCount == 1)
        {
            StatusMessage = installedNames.Count > 0
                ? _localization.GetString("status.install_success", string.Join(", ", installedNames))
                : _localization.GetString("status.install_failed");
        }
        else
        {
            StatusMessage = _localization.GetString("status.install_multi_result",
                installedNames.Count, installedNames.Count + failedCount, failedCount);
        }
    }

    /// <summary>
    /// Installs one or more dropped archive files. If <paramref name="activate"/> is true,
    /// each mod is also activated after install (with dependency resolution). If a dependency
    /// is missing, the mod is installed but not activated (stays in Available).
    /// Modpacks from the profile ZIP export are imported as profiles instead.
    /// </summary>
    /// <summary>
    /// The saved group a file drop on a list item installs into: the group of a header, or of
    /// a mod inside a group. Null for ungrouped mods, empty space and the updates section.
    /// </summary>
    public static string? DropGroupIdFor(object? item)
    {
        var groupId = item switch
        {
            ModGroupHeaderViewModel header => header.GroupId,
            ModItemViewModel mod           => mod.GroupId,
            _                              => null
        };
        return groupId == ModGroupHeaderViewModel.UpdatesSectionId ? null : groupId;
    }

    /// <summary>The banner text for a file drop into <paramref name="groupId"/>, or null if the group is gone.</summary>
    public string? DropGroupHint(string groupId)
    {
        var group = _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == groupId);
        return group == null ? null : _localization.GetString("drop.hint.install_group", group.Name);
    }

    /// <summary>Highlights the header and mods of <paramref name="groupId"/> in <paramref name="panel"/>; null clears it.</summary>
    public void HighlightDropGroup(string? groupId, string? panel)
    {
        foreach (var (items, itemsPanel) in new[] { (FilteredAvailableMods, "available"), (FilteredActiveMods, "active") })
        {
            var inPanel = groupId != null && itemsPanel == panel;
            foreach (var item in items)
            {
                switch (item)
                {
                    case ModGroupHeaderViewModel header:
                        header.IsDropTarget = inPanel && header.GroupId == groupId;
                        break;
                    case ModItemViewModel mod:
                        mod.IsDropTarget = inPanel && mod.GroupId == groupId;
                        break;
                }
            }
        }
    }

    /// <param name="groupId">Saved group that newly installed mods join, or null to leave them ungrouped.</param>
    public async Task InstallDroppedArchivesAsync(IReadOnlyList<string> archivePaths, bool activate, string? groupId = null)
    {
        if (_settings.Settings.GamePath == null) return;
        // File drops come from outside the app and bypass the commands' CanModify check.
        if (!CanModifyFromDrop()) return;
        _logger.LogInformation("Dropped on the {Panel} panel{Group}: {Files}", activate ? "active" : "available",
            groupId == null ? "" : $" into group {groupId}",
            string.Join(", ", archivePaths.Select(Path.GetFileName)));

        var (modArchives, profileToApply) = await ImportModpacksAsync(archivePaths);
        if (modArchives.Count > 0) await InstallDroppedModArchivesAsync(modArchives, _settings.Settings.GamePath, activate, groupId);
        if (profileToApply != null) await ApplyProfileAsync(profileToApply);
    }

    private async Task InstallDroppedModArchivesAsync(IReadOnlyList<string> archivePaths, string gamePath, bool activate, string? groupId)
    {
        var installedNames = new List<string>();
        var activatedNames = new List<string>();
        var failedCount = 0;
        var declinedCount = 0;

        // Mods already installed are updated in place and keep their side;
        // only new mods follow the panel they were dropped on.
        var knownIds = ActiveMods.Concat(AvailableMods)
            .Where(m => !m.IsMissing)
            .Select(m => m.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newIds = new List<string>();

        // Install all archives first (new mods go to available/inactive)
        foreach (var path in archivePaths)
        {
            SetBusy(_localization.GetString("busy.installing_mod", Path.GetFileName(path)));
            var declined = false;
            var mods = await _modInstall.InstallFromArchiveAsync(
                path, gamePath, _settings.Settings.StoragePath, activate: false,
                confirmMultiple: async m =>
                {
                    var ok = await ConfirmMultipleModsAsync(path, m);
                    declined = !ok;
                    return ok;
                });

            if (mods.Count == 0)
            {
                if (declined) declinedCount++;
                else failedCount++;
                continue;
            }

            foreach (var mod in mods)
            {
                installedNames.Add(mod.EffectiveDisplayName);
                if (!knownIds.Contains(mod.Id))
                    newIds.Add(mod.Id);
            }
        }

        // Refresh so newly installed mods appear in the lists
        await RefreshModsAsync();

        // Updated mods keep their group, the same way they keep their side
        if (groupId != null && newIds.Count > 0
            && _settings.Settings.ModGroups.FirstOrDefault(g => g.Id == groupId) is { } group)
        {
            _logger.LogInformation("Adding {ModIds} to group {Group}", string.Join(", ", newIds), group.Name);
            await AssignModsToGroupAsync(newIds, groupId);
        }

        // If dropping on the active panel, activate each new mod with dependency resolution
        if (activate && newIds.Count > 0)
        {
            var blocked = new List<(ModItemViewModel Mod, List<string> Missing)>();
            foreach (var id in newIds)
            {
                var installed = AvailableMods
                    .FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)
                        && !m.IsActive);
                if (installed == null) continue;

                BusyMessage = _localization.GetString("status.resolving_dependencies", installed.DisplayName);
                var missing = await AutoActivateDependenciesAsync(installed);
                if (missing.Count > 0)
                {
                    blocked.Add((installed, missing));
                    continue;
                }

                var success = await _modInstall.ActivateModAsync(installed.ModInfo, gamePath);
                if (success)
                {
                    installed.SyncFromModel();
                    MoveToActive(installed);
                    await EnableRequirementsInGameAsync(installed);
                    activatedNames.Add(installed.DisplayName);
                }
            }

            ClearBusy();
            // Mods the user keeps inactive stay in Available
            var activatedAnyway = await HandleMissingDependenciesAsync(blocked);
            activatedNames.AddRange(activatedAnyway.Select(m => m.DisplayName));
        }

        ClearBusy();
        _logger.LogInformation(
            "Install finished: {Installed} mod(s) installed, {Activated} activated, {Failed} archive(s) failed, {Declined} declined",
            installedNames.Count, activatedNames.Count, failedCount, declinedCount);

        // A declined multi-mod archive is not a failure; nothing to report for it.
        if (installedNames.Count == 0 && failedCount == 0) return;

        // Build status message
        if (archivePaths.Count - declinedCount == 1)
        {
            if (installedNames.Count > 0)
            {
                if (activate && activatedNames.Count > 0)
                    StatusMessage = _localization.GetString("status.activated", string.Join(", ", activatedNames));
                else if (activate)
                    StatusMessage = _localization.GetString("status.install_success", string.Join(", ", installedNames));
                else
                    StatusMessage = _localization.GetString("status.install_success", string.Join(", ", installedNames));
            }
            else
            {
                StatusMessage = _localization.GetString("status.install_failed");
            }
        }
        else
        {
            var parts = new List<string>();
            if (installedNames.Count > 0)
                parts.Add($"{installedNames.Count} mod(s) installed");
            if (activatedNames.Count > 0)
                parts.Add($"{activatedNames.Count} activated");
            if (failedCount > 0)
                parts.Add($"{failedCount} failed");
            StatusMessage = string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Asks before installing an archive that bundles several mods (#44).
    /// </summary>
    private Task<bool> ConfirmMultipleModsAsync(string archivePath, IReadOnlyList<ModInfo> mods)
    {
        var separator = Environment.NewLine + Environment.NewLine;
        var list = string.Join(Environment.NewLine, mods.Select(m => "• " + m.EffectiveDisplayName));
        return _dialogService.ConfirmAsync(
            _localization.GetString("dialog.multi_mod_title"),
            _localization.GetString("dialog.multi_mod_message",
                Path.GetFileName(archivePath), mods.Count, list, separator));
    }

    /// <summary>
    /// Asks before installing the other mods bundled in an update's zip (#44).
    /// </summary>
    private Task<bool> ConfirmExtraModsAsync(string displayName, IReadOnlyList<ModInfo> mods)
    {
        var separator = Environment.NewLine + Environment.NewLine;
        var list = string.Join(Environment.NewLine, mods.Select(m => "• " + m.EffectiveDisplayName));
        return _dialogService.ConfirmAsync(
            _localization.GetString("dialog.update_extra_mods_title"),
            _localization.GetString("dialog.update_extra_mods_message",
                displayName, mods.Count, list, separator));
    }

    /// <summary>
    /// Activates exactly the given mods (each with dependency resolution).
    /// Used by drag & drop instead of ActivateSelectedModCommand, which would
    /// re-run the whole checked set on every invocation (H11).
    /// </summary>
    public async Task ActivateModsAsync(IReadOnlyList<ModItemViewModel> mods)
    {
        if (_settings.Settings.GamePath == null || mods.Count == 0) return;
        if (!CanModifyFromDrop()) return;

        _logger.LogInformation("Activating {Count} dragged mod(s)", mods.Count);
        SetBusy(_localization.GetString("status.activating_group", mods.Count));
        int activated = 0;
        var missingDeps = new List<string>();

        try
        {
            var blocked = new List<(ModItemViewModel Mod, List<string> Missing)>();
            foreach (var target in mods.ToList())
            {
                if (target.IsActive) continue;

                var missing = await AutoActivateDependenciesAsync(target);
                if (missing.Count > 0)
                {
                    blocked.Add((target, missing));
                    continue;
                }

                var success = await _modInstall.ActivateModAsync(target.ModInfo, _settings.Settings.GamePath);
                if (success)
                {
                    target.SyncFromModel();
                    MoveToActive(target);
                    await EnableRequirementsInGameAsync(target);
                    activated++;
                }
            }

            ClearBusy();
            var activatedAnyway = await HandleMissingDependenciesAsync(blocked);
            activated += activatedAnyway.Count;
            missingDeps.AddRange(blocked
                .Where(b => !activatedAnyway.Contains(b.Mod))
                .Select(b => $"{b.Mod.DisplayName} (missing: {string.Join(", ", b.Missing)})"));
        }
        catch (Exception ex)
        {
            // Called fire-and-forget from drag & drop, so nothing upstream would observe this
            _logger.LogError(ex, "Activating {Count} dropped mods failed", mods.Count);
        }
        finally
        {
            ClearBusy();
        }

        LogActivationResult(activated, mods.Count, missingDeps);
        StatusMessage = missingDeps.Count > 0
            ? _localization.GetString("status.activated_simple_missing_deps", activated, mods.Count, string.Join("; ", missingDeps))
            : _localization.GetString("status.activated_simple", activated, mods.Count);
        ClearChecks();
    }

    /// <summary>
    /// Deactivates exactly the given mods (see <see cref="ActivateModsAsync"/> for rationale, H11).
    /// </summary>
    public async Task DeactivateModsAsync(IReadOnlyList<ModItemViewModel> mods)
    {
        if (_settings.Settings.GamePath == null || mods.Count == 0) return;
        if (!CanModifyFromDrop()) return;

        var confirmed = await ConfirmDeactivationAsync(mods.Where(m => m.IsActive).ToList());
        if (confirmed == null) return;
        mods = confirmed;

        _logger.LogInformation("Deactivating {Count} dragged mod(s)", mods.Count);
        SetBusy(_localization.GetString("status.deactivating_group", mods.Count));
        int deactivated = 0;

        try
        {
            foreach (var target in mods.ToList())
            {
                if (!target.IsActive) continue;

                var success = await _modInstall.DeactivateModAsync(target.ModInfo, _settings.Settings.GamePath);
                if (success) { target.SyncFromModel(); MoveToInactive(target); deactivated++; }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Deactivating {Count} dropped mods failed", mods.Count);
        }
        finally
        {
            ClearBusy();
        }

        _logger.LogInformation("Deactivated {Done} of {Count} mod(s)", deactivated, mods.Count);
        StatusMessage = _localization.GetString("status.deactivated_simple", deactivated, mods.Count);
        ClearChecks();
    }

    /// <summary>
    /// Drag & drop bypasses the command CanExecute checks, so the drop paths
    /// re-check them here: no file changes while the game runs or another
    /// operation is still in progress.
    /// </summary>
    private bool CanModifyFromDrop()
    {
        if (IsGameRunning)
        {
            _logger.LogInformation("Drop ignored, the game is running");
            StatusMessage = _localization.GetString("status.game_running_locked");
            return false;
        }
        if (IsBusy || _isApplyingProfile || _isImportingModpack)
        {
            _logger.LogInformation("Drop ignored, another operation is running");
            return false;
        }
        return true;
    }

    private bool CanInstallCompanion() => !IsCompanionModInstalled || IsCompanionModInactive;

    private void RecheckCompanionCanExecute()
    {
        // Called after UpdateCompanionModState to sync command availability
        InstallCompanionModCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Downloads the latest release of the companion mod (DVModProfiles) from GitHub,
    /// installs it into the game, and activates it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInstallCompanion))]
    private async Task InstallCompanionModAsync()
    {
        if (_settings.Settings.GamePath == null) return;

        // If companion is installed but inactive, just activate it
        if (IsCompanionModInactive)
        {
            var companion = AvailableMods.Concat(ActiveMods)
                .FirstOrDefault(m => string.Equals(m.Id, CompanionModId, StringComparison.OrdinalIgnoreCase));
            if (companion != null)
            {
                _logger.LogInformation("Activating companion mod {ModId}", CompanionModId);
                SetBusy(_localization.GetString("busy.activating_companion"));
                var ok = await _modInstall.ActivateModAsync(companion.ModInfo, _settings.Settings.GamePath);
                if (ok)
                {
                    companion.SyncFromModel();
                    MoveToActive(companion);
                    StatusMessage = _localization.GetString("status.companion_activated");
                }
                else
                {
                    StatusMessage = _localization.GetString("status.activation_failed", companion.DisplayName);
                }
                UpdateCompanionModState();
                ClearBusy();
            }
            return;
        }

        // Otherwise, download and install
        _logger.LogInformation("Installing companion mod {ModId}", CompanionModId);
        SetBusy(_localization.GetString("busy.installing_companion"));

        try
        {
            // Resolve the latest release download URL via the update service
            var stub = new ModInfo
            {
                Id = CompanionModId,
                Version = "0.0.0",
                Repository = CompanionModRepository
            };

            using var resolveCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var updateInfo = await _updateService.CheckUpdateAsync(stub, resolveCts.Token);
            if (updateInfo?.DownloadUrl == null)
            {
                _logger.LogWarning("Companion mod install failed: no download found");
                ClearBusy();
                StatusMessage = _localization.GetString("status.companion_install_failed");
                return;
            }

            var progress = new Progress<double>(p =>
                BusyMessage = _localization.GetString("busy.downloading_mod", CompanionModId) + $" {p:P0}");

            var result = await _modInstall.DownloadAndInstallFromUrlAsync(
                updateInfo.DownloadUrl, _settings.Settings.GamePath, _settings.Settings.StoragePath,
                progress);

            if (result.Count == 0)
            {
                ClearBusy();
                StatusMessage = _localization.GetString("status.companion_install_failed");
                return;
            }

            // Refresh so the mod appears in the lists
            await RefreshModsAsync();

            // Auto-activate the companion mod
            var companion = AvailableMods.Concat(ActiveMods)
                .FirstOrDefault(m => string.Equals(m.Id, CompanionModId, StringComparison.OrdinalIgnoreCase));
            if (companion != null && !companion.IsActive)
            {
                BusyMessage = _localization.GetString("busy.activating_companion");
                var ok = await _modInstall.ActivateModAsync(companion.ModInfo, _settings.Settings.GamePath);
                if (ok)
                {
                    companion.SyncFromModel();
                    MoveToActive(companion);
                }
            }

            ClearBusy();
            StatusMessage = _localization.GetString("status.companion_installed");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Companion mod install failed");
            ClearBusy();
            StatusMessage = _localization.GetString("status.companion_install_failed");
        }
    }

    [RelayCommand]
    private void OpenModFolder()
    {
        if (SelectedMod == null) return;
        var folderPath = SelectedMod.ModInfo.FolderPath;
        if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
            Helpers.PlatformHelper.Open(folderPath);
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task UninstallSelectedModAsync()
    {
        if (SelectedMod == null || _settings.Settings.GamePath == null) return;

        // Snapshot before the first await — a refresh during the await can clear SelectedMod (M5)
        var selectedVm = SelectedMod;
        var displayName = selectedVm.DisplayName;
        var modId = selectedVm.Id;
        var message = _localization.GetString("dialog.uninstall_message", displayName);
        var dependents = ActiveMods.Contains(selectedVm)
            ? ModRequirements.FindDependents(modId, ActiveModInfos())
            : [];
        var dependentIds = string.Join(", ", dependents.Select(d => d.Id));
        if (dependents.Count > 0)
            message += Environment.NewLine + Environment.NewLine + _localization.GetString(
                "dialog.uninstall_required_by", string.Join(", ", dependents.Select(d => d.EffectiveDisplayName)));
        var confirmed = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.uninstall_title"), message);

        if (!confirmed)
        {
            if (dependents.Count > 0)
                _logger.LogInformation("Uninstall of {ModId} cancelled: required by {Dependents}", modId, dependentIds);
            else
                _logger.LogInformation("Uninstall of {ModId} cancelled", modId);
            return;
        }

        if (dependents.Count > 0)
            _logger.LogInformation("Uninstalling {ModId} although {Dependents} require it", modId, dependentIds);
        else
            _logger.LogInformation("Uninstalling {ModId}", modId);
        SetBusy(_localization.GetString("busy.uninstalling_mod", displayName));
        var success = await _modInstall.UninstallModAsync(
            selectedVm.ModInfo, _settings.Settings.GamePath, _settings.Settings.StoragePath, hardDelete: false);
        ClearBusy();

        if (success)
        {
            // Remove from groups before refresh to prevent ghost entries
            foreach (var g in _settings.Settings.ModGroups)
                g.ModIds.Remove(modId);
            await _settings.SaveAsync();

            await RefreshModsAsync();
            StatusMessage = _localization.GetString("status.uninstalled", displayName);
        }
    }

    // ── Start Game ────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task StartGameAsync()
    {
        var unmet = ModRequirements.FindUnmet(ActiveModInfos(), InactiveModInfos());
        if (unmet.Count > 0)
        {
            var lines = unmet
                .GroupBy(u => u.Mod)
                .Select(g => $"• {g.Key.EffectiveDisplayName}: {string.Join(", ", g.Select(DescribeUnmet))}");
            var separator = Environment.NewLine + Environment.NewLine;
            var startAnyway = await _dialogService.ConfirmAsync(
                _localization.GetString("dialog.unmet_title"),
                _localization.GetString("dialog.unmet_message", string.Join(Environment.NewLine, lines), separator),
                _localization.GetString("dialog.button.start_anyway"),
                _localization.GetString("settings.button.cancel"));
            var summary = string.Join("; ", unmet.Select(u => $"{u.Mod.Id} needs {u.RequiredId} ({u.Reason})"));
            if (!startAnyway)
            {
                _logger.LogInformation("Start game cancelled, missing requirements: {Unmet}", summary);
                return;
            }
            _logger.LogInformation("Started game with missing requirements: {Unmet}", summary);
        }

        _logger.LogInformation("Starting the game through Steam");
        Helpers.PlatformHelper.Open("steam://launch/588030/dialog");
        StatusMessage = _localization.GetString("status.game_starting");
    }

    /// <summary>
    /// Opens the multiplayer server browser on the lobby server the Multiplayer mod uses.
    /// Save Modlist stores a server's mods as a profile while the browser stays open;
    /// Save & Activate closes it and sets the mods up for that server.
    /// </summary>
    [RelayCommand]
    private async Task OpenServerBrowserAsync()
    {
        var vm = App.Services.GetRequiredService<ServerBrowserViewModel>();
        vm.GetInstalledMods = AllModInfos;
        vm.SaveModlist = SaveServerModlistAsync;
        vm.GetCompanionModFolder = CompanionModFolder;
        var dialog = new DVModManager.Views.ServerBrowserDialog { DataContext = vm };
        _ = vm.LoadAsync();
        await dialog.ShowDialog(GetMainWindow());

        if (vm.JoinServer != null) await PrepareServerJoinAsync(vm.JoinServer, vm.JoinHostSettingsSync);
    }

    private string? CompanionModFolder() => AllModInfos()
        .FirstOrDefault(m => !m.IsPlaceholder && string.Equals(m.Id, CompanionModId, StringComparison.OrdinalIgnoreCase))
        ?.FolderPath;

    /// <summary>Writes the server's host settings choice into DVModProfiles' Settings.xml. False when it could not.</summary>
    private bool StoreHostSettingsSync(string server, HostSettingsSync choice)
    {
        // The apply may have moved the mod, so look its folder up again
        var folder = CompanionModFolder();
        if (folder == null)
        {
            _logger.LogWarning("DVModProfiles is not installed, the host settings choice for {Server} was not stored", server);
            return false;
        }
        try
        {
            HostSettingsPreferences.Write(folder, server, server, choice);
            _logger.LogInformation("Host settings for {Server} set to {Choice} in DVModProfiles", server, choice);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            _logger.LogError(ex, "Could not store the host settings choice for {Server} in DVModProfiles", server);
            return false;
        }
    }

    private List<ModInfo> AllModInfos() => AvailableMods.Concat(ActiveMods).Select(v => v.ModInfo).ToList();

    /// <summary>Asks for a name and saves the server's profile without applying it. Returns the name, or null.</summary>
    private async Task<string?> SaveServerModlistAsync(ServerProfile serverProfile)
    {
        if (IsNewProfileBlocked()) return null;

        var name = await PromptProfileNameAsync(serverProfile.Profile.Name);
        if (name == null)
        {
            _logger.LogInformation("Saving the mod list of a server cancelled");
            return null;
        }
        // An apply or import may have started from the main window while the dialogs were open.
        if (IsNewProfileBlocked()) return null;

        serverProfile.Profile.Name = name;
        await _profileService.SaveProfileAsync(serverProfile.Profile, _settings.Settings.ProfilesPath);
        await RefreshProfileListAsync();
        _logger.LogInformation("Saved the mod list of a server as profile {Name} ({Count} mods)",
            name, serverProfile.Profile.Mods.Count);
        StatusMessage = _localization.GetString("status.profile_saved", name);
        return name;
    }

    /// <summary>
    /// Saves the server's mods as the profile "MP: server", replacing an older one of
    /// the same name, and applies it. The apply overview lists every change first, the
    /// Multiplayer version switch included, and can still be cancelled.
    /// </summary>
    private async Task PrepareServerJoinAsync(MultiplayerServer server, HostSettingsSync? hostSettingsSync)
    {
        if (IsNewProfileBlocked()) return;

        var profilesPath = _settings.Settings.ProfilesPath;
        var savedProfiles = await _profileService.GetProfilesAsync(profilesPath);
        var name = _localization.GetString("server.profile_name", server.Name);
        // Keep the stored spelling, or on Linux a second file could appear next to the old one.
        name = ProfileService.FindByFileName(savedProfiles, name)?.Name ?? name;

        var current = AllModInfos();
        var serverProfile = _profileService.BuildServerProfile(name, server, current, savedProfiles,
            MultiplayerCompatibilityCatalog.ForInstalled(current));
        await _profileService.SaveProfileAsync(serverProfile.Profile, profilesPath);
        await RefreshProfileListAsync();
        _logger.LogInformation("Preparing to join {Server}: saved profile {Name}, applying it", server.Name, name);

        await ApplyProfileAsync(name);
        // The active profile name alone can't tell: it is already this one when the server
        // was prepared before and the overview is cancelled now. What is left to do can.
        var installed = AllModInfos();
        var left = _profileService.BuildApplyOverview(serverProfile.Profile,
            _profileService.ComputeDiff(serverProfile.Profile, installed), installed);
        if (_settings.Settings.ActiveProfileName != name || left.HasWork)
        {
            _logger.LogInformation("Joining {Server} not fully prepared, the profile was not applied completely",
                server.Name);
            return;
        }

        StatusMessage = hostSettingsSync is { } choice && !StoreHostSettingsSync(server.Name, choice)
            ? _localization.GetString("status.host_settings_failed", server.Name)
            : _localization.GetString("status.server_prepared", server.Name);
        var start = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.server_ready_title"),
            _localization.GetString("dialog.server_ready_message", server.Name),
            _localization.GetString("toolbar.start_game"),
            _localization.GetString("dialog.button.later"));
        if (start) await StartGameAsync();
    }

    private string DescribeUnmet(UnmetRequirement u) =>
        DescribeRequirement(new RequirementStatus(u.RequiredId, u.MinVersion, u.Installed, u.Reason));

    private string DescribeRequirement(RequirementStatus s)
    {
        var name = s.Installed?.EffectiveDisplayName ?? s.RequiredId;
        return s.Reason switch
        {
            null                     => name,
            UnmetReason.NotInstalled => _localization.GetString("unmet.not_installed", name),
            UnmetReason.Inactive     => _localization.GetString("mod.name_inactive", name),
            _                        => _localization.GetString("unmet.version_too_old", name, s.MinVersion, s.Installed?.Version)
        };
    }

    // ── Updates ───────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        var allMods = AvailableMods.Concat(ActiveMods).Select(v => v.ModInfo).ToList();
        if (allMods.Count == 0) return;

        _logger.LogInformation("Checking {Count} mod(s) for updates", allMods.Count);
        SetBusy(_localization.GetString("status.checking_updates"));
        var updates = await _updateService.CheckAllUpdatesAsync(allMods);
        ClearBusy();
        if (updates.Count == 0)
            _logger.LogInformation("All mods up to date");
        else
            _logger.LogInformation("{Count} update(s) available: {Updates}", updates.Count,
                string.Join(", ", updates.Select(u => $"{u.ModId} {u.CurrentVersion} -> {u.LatestVersion}")));

        foreach (var update in updates)
        {
            var vm = AvailableMods.Concat(ActiveMods).FirstOrDefault(m => m.Id == update.ModId);
            vm?.ApplyUpdate(update);
        }
        if (updates.Count > 0) ApplyFilters();

        StatusMessage = updates.Count > 0
            ? _localization.GetString("status.updates_available", updates.Count)
            : _localization.GetString("status.all_up_to_date");
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task UpdateSelectedModAsync()
    {
        if (SelectedMod?.ModInfo.PendingUpdate == null || _settings.Settings.GamePath == null) return;

        // Snapshot before the first await — a refresh during the await can clear SelectedMod (M5)
        var selectedVm = SelectedMod;
        var displayName = selectedVm.DisplayName;
        var update = selectedVm.ModInfo.PendingUpdate!;

        // Nexus mods (and GitHub releases without a direct asset URL) require manual download
        bool canAutoDownload = update.Source == "github" && !string.IsNullOrEmpty(update.DownloadUrl);
        if (!canAutoDownload)
        {
            var url = update.ChangelogUrl ?? update.DownloadUrl;
            if (!string.IsNullOrEmpty(url))
                Helpers.PlatformHelper.Open(url);
            _logger.LogInformation("Update of {ModId} to v{Version} needs a manual download, opened its page",
                selectedVm.Id, update.LatestVersion);
            StatusMessage = _localization.GetString("status.update_opened", displayName, update.LatestVersion);
            return;
        }

        _logger.LogInformation("Updating {ModId} from v{FromVersion} to v{Version}",
            selectedVm.Id, selectedVm.Version, update.LatestVersion);
        SetBusy(_localization.GetString("status.updating", displayName, update.LatestVersion));
        var progress = new Progress<double>(p =>
            BusyMessage = _localization.GetString("busy.update_progress", displayName, p));
        var success = await _modInstall.UpdateModAsync(
            selectedVm.ModInfo, update, _settings.Settings.GamePath, _settings.Settings.StoragePath, progress,
            m => ConfirmExtraModsAsync(displayName, m));
        ClearBusy();

        if (success)
        {
            // Clear the pending update before refresh so the badge doesn't persist
            selectedVm.ModInfo.PendingUpdate = null;
            await RefreshModsAsync();
            StatusMessage = _localization.GetString("status.updated", displayName, update.LatestVersion);
        }
        else
        {
            StatusMessage = _localization.GetString("status.update_failed", displayName);
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task UpdateAllModsAsync()
    {
        var modsWithUpdates = AvailableMods.Concat(ActiveMods)
            .Where(m => m.HasUpdate
                && m.ModInfo.PendingUpdate?.Source == "github"
                && !string.IsNullOrEmpty(m.ModInfo.PendingUpdate?.DownloadUrl))
            .ToList();

        if (modsWithUpdates.Count == 0)
        {
            StatusMessage = _localization.GetString("status.no_downloadable_updates");
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.update_all_title"),
            _localization.GetString("dialog.update_all_message", modsWithUpdates.Count));
        if (!confirmed)
        {
            _logger.LogInformation("Update all cancelled");
            return;
        }
        _logger.LogInformation("Updating {Count} mod(s)", modsWithUpdates.Count);

        int updated = 0;
        foreach (var mod in modsWithUpdates)
        {
            var modName = mod.DisplayName;
            SetBusy(_localization.GetString("busy.update_multiple", modName, 0.0, updated + 1, modsWithUpdates.Count));
            var progress = new Progress<double>(p =>
                BusyMessage = _localization.GetString("busy.update_multiple", modName, p, updated + 1, modsWithUpdates.Count));
            var success = await _modInstall.UpdateModAsync(
                mod.ModInfo, mod.ModInfo.PendingUpdate!, _settings.Settings.GamePath!, _settings.Settings.StoragePath, progress,
                m => ConfirmExtraModsAsync(modName, m));
            if (success)
            {
                mod.ModInfo.PendingUpdate = null;
                updated++;
            }
        }

        ClearBusy();
        await RefreshModsAsync();
        _logger.LogInformation("Updated {Done} of {Count} mod(s)", updated, modsWithUpdates.Count);
        StatusMessage = _localization.GetString("status.updated_n_total", updated, modsWithUpdates.Count);
    }

    // ── Rollback ──────────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task RollbackSelectedModAsync(string version)
    {
        if (SelectedMod == null || _settings.Settings.GamePath == null) return;

        var displayName = SelectedMod.DisplayName;
        var modId = SelectedMod.Id;
        _logger.LogInformation("Rolling back {ModId} from v{FromVersion} to v{Version}",
            modId, SelectedMod.Version, version);
        SetBusy(_localization.GetString("status.rolling_back", displayName, version));
        var success = await _modInstall.RollbackToVersionAsync(
            modId, version, _settings.Settings.GamePath, _settings.Settings.StoragePath);
        ClearBusy();

        if (success)
        {
            await RefreshModsAsync();
            StatusMessage = _localization.GetString("status.rolled_back", displayName, version);
        }
        else
        {
            StatusMessage = _localization.GetString("status.rollback_failed", displayName);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteCachedVersion))]
    private async Task DeleteCachedVersionAsync(ModVersion? version)
    {
        // Snapshot before the await: selection can change while the dialog is open
        var mod = SelectedMod;
        if (version == null || mod == null) return;

        var confirmed = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.delete_version_title"),
            _localization.GetString("dialog.delete_version_message", version.Version, mod.DisplayName));
        if (!confirmed)
        {
            _logger.LogInformation("Deleting cached version {Version} of {ModId} cancelled", version.Version, mod.Id);
            return;
        }

        // A rollback may have started while the dialog was open and be reading this archive
        if (IsBusy) return;

        try
        {
            await _versionCache.DeleteVersionAsync(mod.Id, version.Version, _settings.Settings.StoragePath);
            _logger.LogInformation("Deleted cached version {Version} of {ModId}", version.Version, mod.Id);
            StatusMessage = _localization.GetString("status.version_deleted", version.Version, mod.DisplayName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Deleting cached version {Version} of {Id} failed", version.Version, mod.Id);
            StatusMessage = _localization.GetString("status.version_delete_failed", version.Version, mod.DisplayName);
        }

        if (SelectedMod == mod)
            await LoadVersionHistoryForSelectedAsync(mod);
    }

    // Only touches the version cache, so a running game doesn't matter, but a
    // rollback in progress might be extracting the archive
    private bool CanDeleteCachedVersion(ModVersion? version) => version != null && !IsBusy;

    // ── Profiles ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task SaveCurrentProfileAsync()
    {
        // The selection can name an active profile whose file is gone, such as the
        // "Default" fresh settings start with. Saving it would recreate a profile the
        // dropdown does not list, so ask for a name instead.
        if (!ProfileNames.Contains(SelectedProfileName))
        {
            await CreateProfileFromActiveModsAsync();
            return;
        }

        await SaveActiveModsAsProfileAsync(SelectedProfileName);
    }

    /// <summary>
    /// Saves the active mods as a profile of this name and makes it the active profile.
    /// Nothing is installed or moved: the profile records the mods as they are.
    /// </summary>
    private async Task SaveActiveModsAsProfileAsync(string name)
    {
        var activeMods = ActiveMods.Select(v => v.ModInfo).ToList();
        var profile = new ModProfile
        {
            Name = name,
            Mods = activeMods.Select(m => ProfileService.EntryFromInstalledMod(m, isActive: true)).ToList()
        };

        await _profileService.SaveProfileAsync(profile, _settings.Settings.ProfilesPath);
        // Set ActiveProfileName first so OnSelectedProfileNameChanged doesn't apply it.
        _settings.Settings.ActiveProfileName = name;
        SelectedProfileName = name;
        await _settings.SaveAsync();
        await RefreshProfileListAsync();
        StatusMessage = _localization.GetString("status.profile_saved", name);
    }

    /// <summary>
    /// Asks for a name and saves the active mods as a new profile, which becomes the active one.
    /// A taken name is only reused after the user agrees to overwrite that profile.
    /// </summary>
    private async Task CreateProfileFromActiveModsAsync()
    {
        if (IsNewProfileBlocked()) return;

        var name = "";
        try
        {
            var input = await PromptProfileNameAsync(name);
            if (input == null)
            {
                _logger.LogInformation("New profile cancelled");
                return;
            }
            name = input;

            // An apply or import may have started from the main window while the dialogs were open.
            if (IsNewProfileBlocked()) return;

            await SaveActiveModsAsProfileAsync(name);
            _logger.LogInformation("New profile {Name} created from the current mods", name);
        }
        catch (Exception ex)
        {
            // Started fire-and-forget from the dropdown, so nothing above would see this.
            _logger.LogError(ex, "Creating profile {Name} failed", name);
            StatusMessage = _localization.GetString("status.profile_save_error", name);
        }
    }

    /// <summary>
    /// Asks for a profile name, starting from <paramref name="initial"/>. A taken name is only
    /// returned after the user agrees to overwrite that profile, spelled as it is stored.
    /// Returns null when the user cancels. With <paramref name="renaming"/> set, the prompt asks
    /// for a new name for that profile and refuses any taken name, including one that only changes
    /// the case of its own name. The unchanged name is returned as it is.
    /// </summary>
    private async Task<string?> PromptProfileNameAsync(string initial, string? renaming = null)
    {
        var name = initial;
        var profilesPath = _settings.Settings.ProfilesPath;
        while (true)
        {
            var input = renaming == null
                ? await _dialogService.ShowNewProfileNameAsync(name)
                : await _dialogService.ShowNewProfileNameAsync(name,
                    _localization.GetString("dialog.rename_profile_title"),
                    _localization.GetString("dialog.rename_profile_message", renaming));
            if (input == null) return null;
            name = input;
            // The name left as it was: nothing to rename. A change in letter case only is refused below.
            if (renaming != null && name == renaming) return name;

            // The list skips unreadable files, which the file check still catches.
            var existing = ProfileService.FindByFileName(
                await _profileService.GetProfilesAsync(profilesPath), name);
            if (existing == null && !await _profileService.ProfileExistsAsync(name, profilesPath)) return name;
            // Keep the stored spelling, or on Linux "default" would sit next to "Default.json".
            var takenName = existing?.Name ?? name;

            if (renaming != null)
            {
                // A rename never replaces another profile; the prompt opens again for another name.
                _logger.LogInformation("Renaming profile {OldName} to {Name} refused, that name is taken", renaming, takenName);
                await _dialogService.ShowMessageAsync(
                    _localization.GetString("dialog.profile_exists_title"),
                    _localization.GetString("dialog.rename_profile_taken_message", takenName));
                continue;
            }

            if (await _dialogService.ConfirmAsync(
                    _localization.GetString("dialog.profile_exists_title"),
                    _localization.GetString("dialog.profile_exists_message", takenName),
                    _localization.GetString("dialog.button.overwrite"),
                    _localization.GetString("settings.button.cancel")))
                return takenName;
            _logger.LogInformation("Overwriting profile {Name} declined", takenName);
        }
    }

    private bool IsNewProfileBlocked(bool renaming = false)
    {
        if (!IsBusy && !IsGameRunning && !_isApplyingProfile && !_isImportingModpack) return false;

        _logger.LogInformation("{Action} blocked, {Reason}", renaming ? "Profile rename" : "New profile",
            IsGameRunning ? "the game is running" : "another operation is running");
        StatusMessage = _localization.GetString(
            IsGameRunning ? "status.game_running_locked"
            : renaming ? "status.profile_rename_blocked" : "status.profile_new_blocked");
        return true;
    }

    /// <summary>
    /// Takes DVModProfiles' saved mod settings along to the renamed profile. The profile itself is
    /// already renamed, so a failure here is logged and the rename still counts.
    /// </summary>
    private void RenameCompanionSnapshot(string oldName, string newName)
    {
        var gamePath = _settings.Settings.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return;
        try
        {
            _profileService.RenameCompanionSnapshot(gamePath, oldName, newName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            _logger.LogWarning(ex, "Moving the DVModProfiles settings snapshot of profile {OldName} to {NewName} failed",
                oldName, newName);
        }
    }

    /// <summary>
    /// Asks for a new name for the profile <paramref name="oldName"/> and renames it. Returns the
    /// new name, or null when nothing was renamed.
    /// </summary>
    private async Task<string?> RenameProfileAsync(string oldName)
    {
        if (IsNewProfileBlocked(renaming: true)) return null;

        var newName = "";
        try
        {
            var input = await PromptProfileNameAsync(oldName, renaming: oldName);
            if (input == null || input == oldName)
            {
                _logger.LogInformation("Renaming profile {Name} cancelled", oldName);
                return null;
            }
            newName = input;

            // An apply or import may have started from the main window while the dialogs were open.
            if (IsNewProfileBlocked(renaming: true)) return null;

            var wasActive = IsActiveProfile(oldName);
            // The active name can point at no file (the "Default" fresh settings start with), so
            // the prompt lets it through. The renamed profile's mods are not the installed ones.
            var takesActiveName = !wasActive && IsActiveProfile(newName);

            await _profileService.RenameProfileAsync(oldName, newName, _settings.Settings.ProfilesPath);
            RenameCompanionSnapshot(oldName, newName);

            if (wasActive)
            {
                // Set before the list refresh selects the new name, so it is not applied again.
                _settings.Settings.ActiveProfileName = newName;
                await _settings.SaveAsync();
            }
            else if (takesActiveName)
            {
                await ForgetActiveProfileAsync();
            }
            await RefreshProfileListAsync();
            StatusMessage = _localization.GetString("status.profile_renamed", oldName, newName);
            return newName;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Renaming profile {OldName} to {NewName} failed", oldName, newName);
            StatusMessage = _localization.GetString("status.profile_rename_error", oldName);
            return null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task DeactivateAllModsAsync()
    {
        if (_settings.Settings.GamePath == null) return;
        var active = ActiveMods.ToList();
        if (active.Count == 0) { StatusMessage = _localization.GetString("status.no_active_mods"); return; }

        var confirmed = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.unload_all_title"),
            _localization.GetString("dialog.unload_all_message", active.Count));
        if (!confirmed)
        {
            _logger.LogInformation("Deactivate all cancelled");
            return;
        }
        _logger.LogInformation("Deactivating all {Count} active mod(s)", active.Count);

        SetBusy(_localization.GetString("busy.unloading_all"));
        int done = 0;
        foreach (var vm in active)
        {
            BusyMessage = _localization.GetString("busy.downloading_multiple", vm.DisplayName, done + 1, active.Count);
            var ok = await _modInstall.DeactivateModAsync(vm.ModInfo, _settings.Settings.GamePath!);
            if (ok) done++;
        }
        ClearBusy();
        await RefreshModsAsync();
        _logger.LogInformation("Deactivated {Done} of {Count} mod(s)", done, active.Count);
        StatusMessage = _localization.GetString("status.deactivated_simple", done, active.Count);
    }

    private bool _isApplyingProfile;

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task ApplyProfileAsync(string profileName)
    {
        // IsBusy drops between phases while dialogs are open, so it can't stop a second
        // apply, or one started while a modpack import installs, from moving the same mod
        // folders concurrently. Manage Profiles stays usable during an import's busy phase.
        if (_isApplyingProfile)
        {
            _logger.LogInformation("Apply of profile {Name} ignored, another apply is running", profileName);
            return;
        }
        if (_isImportingModpack)
        {
            _logger.LogInformation("Apply of profile {Name} blocked by a modpack import", profileName);
            StatusMessage = _localization.GetString("status.profile_switch_blocked");
            return;
        }
        _isApplyingProfile = true;
        try
        {
            await ApplyProfileCoreAsync(profileName);
        }
        catch (Exception ex)
        {
            // The dropdown starts applies fire-and-forget, so nothing above would see this.
            _logger.LogError(ex, "Applying profile {Name} failed", profileName);
            ClearBusy();
            SelectedProfileName = _settings.Settings.ActiveProfileName;
            StatusMessage = _localization.GetString("status.profile_apply_error", profileName);
            try
            {
                await RefreshModsAsync();
            }
            catch (Exception refreshEx)
            {
                _logger.LogWarning(refreshEx, "Refreshing mods after the failed apply failed");
            }
            await _dialogService.ShowMessageAsync(
                _localization.GetString("dialog.profile_apply_error_title"),
                _localization.GetString("dialog.profile_apply_error_message", profileName) + "\n\n" + ex.Message);
        }
        finally
        {
            _isApplyingProfile = false;
            CheckVersionCacheWhenIdle();
        }
    }

    private async Task ApplyProfileCoreAsync(string profileName)
    {
        if (_settings.Settings.GamePath == null) return;

        var profile = await _profileService.GetProfileAsync(profileName, _settings.Settings.ProfilesPath);
        if (profile == null)
        {
            _logger.LogWarning("Profile {Name} not found", profileName);
            SelectedProfileName = _settings.Settings.ActiveProfileName;
            return;
        }

        var allMods = AvailableMods.Concat(ActiveMods).Select(v => v.ModInfo).ToList();
        var diff = _profileService.ComputeDiff(profile, allMods);
        var overview = _profileService.BuildApplyOverview(profile, diff, allMods);

        if (!overview.HasWork)
        {
            // Record it anyway, or the dropdown would show a profile that isn't the active one
            if (_settings.Settings.ActiveProfileName != profileName)
            {
                _settings.Settings.ActiveProfileName = profileName;
                SelectedProfileName = profileName;
                await _settings.SaveAsync();
            }
            if (await SyncPlaceholdersAsync(profile)) await RefreshModsAsync();
            _logger.LogInformation("Profile {Name} is already applied", profileName);
            StatusMessage = _localization.GetString("status.profile_already_applied");
            return;
        }

        _logger.LogInformation(
            "Applying profile {Name}: {Activate} to activate, {Deactivate} to deactivate, {Rollback} rollback(s), {Download} download(s), {Redownload} version change(s)",
            profileName, diff.ToActivate.Count, diff.ToDeactivate.Count, diff.ToRollback.Count,
            diff.ToDownload.Count, diff.ToRedownload.Count);
        var keepVersion = await _dialogService.ShowProfileApplyOverviewAsync(profileName, overview);
        if (keepVersion == null)
        {
            _logger.LogInformation("Applying profile {Name} cancelled at the overview", profileName);
            // Snap the dropdown back so it never shows a profile that was not applied.
            SelectedProfileName = _settings.Settings.ActiveProfileName;
            StatusMessage = _localization.GetString("status.profile_apply_cancelled", profileName);
            return;
        }
        if (keepVersion.Count > 0)
            _logger.LogInformation("Keeping the installed version of {ModIds}", string.Join(", ", keepVersion));

        var failures = new List<string>();
        var downloadFailures = new List<(string ModId, string? HomePageUrl)>();
        var storagePath = _settings.Settings.StoragePath;
        var gamePath = _settings.Settings.GamePath;

        // Busy for the whole phase so watcher refreshes and other commands can't
        // interleave with the downloads and folder moves.
        SetBusy(_localization.GetString("busy.applying_profile", profileName));
        try
        {
            // ── Missing mods with a GitHub repository ─────────────────────────
            var githubEntries = diff.ToDownload.Where(e => !string.IsNullOrEmpty(e.RepositoryUrl)).ToList();
            for (var i = 0; i < githubEntries.Count; i++)
            {
                var entry = githubEntries[i];
                BusyMessage = _localization.GetString("busy.resolving_mod", EntryName(entry));
                try
                {
                    using var resolveCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var updateInfo = await ResolveProfileEntryAsync(entry, resolveCts.Token);
                    if (updateInfo?.DownloadUrl == null)
                    {
                        downloadFailures.Add((FailedEntryLabel(entry), entry.HomePageUrl));
                        continue;
                    }

                    var step = i + 1;
                    var progress = new Progress<double>(p =>
                        BusyMessage = _localization.GetString("busy.downloading_multiple", EntryName(entry), step, githubEntries.Count) + $" {p:P0}");
                    using var downloadCts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    var result = await _modInstall.DownloadAndInstallFromUrlAsync(
                        updateInfo.DownloadUrl, gamePath, storagePath,
                        progress, entry.ModId, NullIfBlank(entry.Version), downloadCts.Token);
                    if (result.Count == 0) downloadFailures.Add((FailedEntryLabel(entry), entry.HomePageUrl));
                }
                catch (Exception ex)
                {
                    // Timeouts land here too; one failed download must not stop the rest.
                    _logger.LogWarning(ex, "Profile download of {ModId} failed", entry.ModId);
                    downloadFailures.Add((FailedEntryLabel(entry), entry.HomePageUrl));
                }
            }

            // ── Installed mods at another version than the profile pins ───────
            foreach (var entry in diff.ToRedownload.Where(e => !keepVersion.Contains(e.ModId)))
            {
                var currentMod = FindModById(allMods, entry.ModId);
                if (currentMod == null) continue;

                // A cached copy of the pinned version is restored locally; anything else is downloaded.
                var isCached = await TryModChangeAsync(entry.ModId, async () =>
                    await _versionCache.GetVersionArchivePathAsync(entry.ModId, entry.Version, storagePath) != null);
                if (isCached)
                {
                    BusyMessage = _localization.GetString("status.rolling_back", EntryName(entry), entry.Version);
                    if (!await TryModChangeAsync(entry.ModId, () =>
                            _modInstall.RollbackToVersionAsync(entry.ModId, entry.Version, gamePath, storagePath)))
                        failures.Add(_localization.GetString("dialog.profile_apply_failed_rollback", EntryName(entry), entry.Version));
                    continue;
                }

                BusyMessage = _localization.GetString("busy.resolving_mod", EntryName(entry));
                try
                {
                    using var resolveCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var updateInfo = await ResolveProfileEntryAsync(entry, resolveCts.Token);
                    if (updateInfo?.DownloadUrl == null)
                    {
                        downloadFailures.Add((FailedEntryLabel(entry), entry.HomePageUrl));
                        continue;
                    }

                    var progress = new Progress<double>(p =>
                        BusyMessage = _localization.GetString("busy.download_progress", EntryName(entry), p));
                    // UpdateModAsync archives the current version and keeps the active/inactive state.
                    var ok = await _modInstall.UpdateModAsync(
                        currentMod, updateInfo, gamePath, storagePath,
                        progress, m => ConfirmExtraModsAsync(entry.ModId, m),
                        requiredVersion: entry.Version);
                    if (!ok) downloadFailures.Add((FailedEntryLabel(entry), entry.HomePageUrl));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Profile version change of {ModId} failed", entry.ModId);
                    downloadFailures.Add((FailedEntryLabel(entry), entry.HomePageUrl));
                }
            }

            // Downloads add folders, so activation works from a fresh scan.
            if (githubEntries.Count > 0 || diff.ToRedownload.Count > 0)
            {
                await RefreshModsAsync();
                allMods = AvailableMods.Concat(ActiveMods).Select(v => v.ModInfo).ToList();
                diff = _profileService.ComputeDiff(profile, allMods);
                BusyMessage = _localization.GetString("busy.applying_profile", profileName);
            }

            foreach (var id in diff.ToDeactivate)
            {
                var mod = FindModById(allMods, id);
                if (mod == null || !mod.IsActive) continue;
                if (!await TryModChangeAsync(id, () => _modInstall.DeactivateModAsync(mod, gamePath)))
                    failures.Add(_localization.GetString("dialog.profile_apply_failed_deactivate", id));
            }

            foreach (var (modId, _, toVersion) in diff.ToRollback.Where(r => !keepVersion.Contains(r.ModId)))
            {
                if (!await TryModChangeAsync(modId, () =>
                        _modInstall.RollbackToVersionAsync(modId, toVersion, gamePath, storagePath)))
                    failures.Add(_localization.GetString("dialog.profile_apply_failed_rollback", modId, toVersion));
            }

            foreach (var id in diff.ToActivate)
            {
                var mod = FindModById(allMods, id);
                if (mod?.IsActive == true) continue;
                if (mod == null || !await TryModChangeAsync(id, () => _modInstall.ActivateModAsync(mod, gamePath)))
                    failures.Add(_localization.GetString("dialog.profile_apply_failed_activate", id));
            }
        }
        finally
        {
            ClearBusy();
        }

        // Set ActiveProfileName FIRST so OnSelectedProfileNameChanged sees
        // value == ActiveProfileName and does not re-enter ApplyProfileAsync.
        _settings.Settings.ActiveProfileName = profileName;
        SelectedProfileName = profileName;
        await _settings.SaveAsync();
        // The folder moves above are done, so the lists still match the disk here.
        await RefreshModsAsync();
        if (await SyncPlaceholdersAsync(profile)) await RefreshModsAsync();

        var failureCount = failures.Count + downloadFailures.Count;
        if (failureCount == 0)
            _logger.LogInformation("Applied profile {Name}", profileName);
        else
            _logger.LogWarning("Applied profile {Name} with {Count} failure(s): {Failures}", profileName, failureCount,
                string.Join("; ", failures.Concat(downloadFailures.Select(f => "download " + f.ModId))));
        StatusMessage = failureCount == 0
            ? _localization.GetString("status.profile_applied", profileName)
            : _localization.GetString("status.profile_applied_with_failures", profileName, failureCount);

        if (downloadFailures.Count > 0
            && await _dialogService.ShowFailedDownloadsAsync(
                _localization.GetString("dialog.failed_downloads_title"), downloadFailures))
        {
            foreach (var (_, homePageUrl) in downloadFailures.Where(f => !string.IsNullOrEmpty(f.HomePageUrl)))
                Helpers.PlatformHelper.Open(homePageUrl!);
        }

        if (failures.Count > 0)
        {
            await _dialogService.ShowMessageAsync(
                _localization.GetString("dialog.profile_apply_failed_title"),
                _localization.GetString("dialog.profile_apply_failed_message") + "\n" + string.Join("\n", failures));
        }
    }

    /// <summary>
    /// Runs one mod change of a profile apply. An exception counts as a failed change,
    /// so one broken mod folder does not stop the rest of the apply.
    /// </summary>
    private async Task<bool> TryModChangeAsync(string modId, Func<Task<bool>> change)
    {
        try
        {
            return await change();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Profile change for {ModId} failed", modId);
            return false;
        }
    }

    // Case-insensitive like ProfileService.ComputeDiff, which produced the ids.
    private static ModInfo? FindModById(IEnumerable<ModInfo> mods, string id) =>
        mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Finds the download for the exact version a profile entry pins. Entries without a
    /// version take the latest release, as before.
    /// </summary>
    private Task<ModUpdateInfo?> ResolveProfileEntryAsync(ProfileModEntry entry, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(entry.Version))
            return _updateService.CheckUpdateAsync(
                new ModInfo { Id = entry.ModId, Version = "0.0.0", Repository = entry.RepositoryUrl! }, ct);

        return _updateService.ResolveVersionAsync(entry.RepositoryUrl!, entry.ModId, entry.Version, ct);
    }

    /// <summary>
    /// Makes the placeholders in <c>Mods/</c> match <paramref name="profile"/>: every active
    /// entry that is not installed gets one, and placeholders of mods the profile does not
    /// use are removed. Returns true when anything on disk changed.
    /// </summary>
    private async Task<bool> SyncPlaceholdersAsync(ModProfile profile)
    {
        var gamePath = _settings.Settings.GamePath;
        if (gamePath == null) return false;

        var wanted = profile.Mods.Where(e => e.IsActive)
            .Select(e => e.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = AvailableMods.Concat(ActiveMods).Select(v => v.ModInfo).ToList();
        var changed = false;

        foreach (var placeholder in all.Where(m => m.IsPlaceholder && !wanted.Contains(m.Id)))
        {
            try
            {
                ModPlaceholder.Remove(placeholder.FolderPath);
                changed = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not remove placeholder in {Path}", placeholder.FolderPath);
            }
        }

        // Existing placeholders are in this set too, so they are not recreated.
        var present = all.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var modsDir = Path.Combine(gamePath, "Mods");
        foreach (var entry in profile.Mods.Where(e => e.IsActive && !present.Contains(e.ModId)))
        {
            try
            {
                if (await ModPlaceholder.CreateAsync(modsDir, PlaceholderEntry(entry))) changed = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not create placeholder for {ModId}", entry.ModId);
            }
        }
        return changed;
    }

    /// <summary>The profile entry a placeholder stores, with the Nexus id filled in from the homepage link.</summary>
    private static ProfileModEntry PlaceholderEntry(ProfileModEntry entry) => new()
    {
        ModId         = entry.ModId,
        DisplayName   = entry.DisplayName,
        Version       = entry.Version,
        IsActive      = entry.IsActive,
        RepositoryUrl = entry.RepositoryUrl,
        HomePageUrl   = entry.HomePageUrl,
        NexusModId    = entry.NexusModId ?? NexusLinks.TryParseModId(entry.HomePageUrl)
    };

    private static string EntryName(ProfileModEntry entry) =>
        string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.ModId : entry.DisplayName;

    private static string FailedEntryLabel(ProfileModEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Version) ? EntryName(entry) : $"{EntryName(entry)} v{entry.Version}";

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // ── Remove (for externally deleted mods) ─────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task RemoveSelectedModAsync()
    {
        if (SelectedMod == null) return;

        // Snapshot before the first await — a refresh during the await can clear SelectedMod (M5)
        var selectedVm = SelectedMod;
        var displayName = selectedVm.DisplayName;
        var modId = selectedVm.Id;
        var confirmed = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.remove_title"),
            _localization.GetString("dialog.remove_message", displayName));

        if (!confirmed)
        {
            _logger.LogInformation("Removing {ModId} cancelled", modId);
            return;
        }
        _logger.LogInformation("Removing {ModId} from the list", modId);

        // Try to delete the folder from disk if it still exists
        if (_settings.Settings.GamePath != null)
        {
            var folderPath = selectedVm.ModInfo.FolderPath;
            if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
            {
                try { Directory.Delete(folderPath, true); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to delete mod folder {Path}", folderPath); }
            }
        }

        // Remove from the UI lists
        AvailableMods.Remove(selectedVm);
        ActiveMods.Remove(selectedVm);
        selectedVm.Dispose();

        // Clean up any group references
        foreach (var g in _settings.Settings.ModGroups)
            g.ModIds.Remove(modId);
        await _settings.SaveAsync();

        ApplyFilters();
        StatusMessage = _localization.GetString("status.removed", displayName);
    }

    // ── Refresh ───────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task RefreshModsAsync()
    {
        if (_settings.Settings.GamePath == null)
        {
            StatusMessage = _localization.GetString("status.game_path_not_set");
            return;
        }

        var modsDir = Path.Combine(_settings.Settings.GamePath, "Mods");
        if (!Directory.Exists(modsDir))
        {
            StatusMessage = _localization.GetString("status.mods_folder_not_found", modsDir);
            return;
        }

        IReadOnlyList<DVModManager.Models.ModInfo> mods;
        try
        {
            mods = await _modDiscovery.ScanAllModsAsync(_settings.Settings.GamePath);
        }
        catch (Exception ex)
        {
            StatusMessage = _localization.GetString("status.scan_error", ex.Message);
            return;
        }

        var ummStates = _ummParams.ReadEnabledStates(_settings.Settings.GamePath);
        foreach (var mod in mods)
            mod.UmmEnabled = !ummStates.TryGetValue(mod.Id, out var enabled) || enabled;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Preserve any pending update state before clearing — RefreshModsAsync
            // creates new ModInfo/VM instances so update badges would be lost otherwise
            // A mod can appear twice (same Id in both Mods and Mods.inactive) or as a
            // duplicate, so guard against duplicate keys with a case-insensitive compare.
            var pendingUpdates = new Dictionary<string, ModUpdateInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in AvailableMods.Concat(ActiveMods))
                if (m.ModInfo.PendingUpdate != null)
                    pendingUpdates.TryAdd(m.Id, m.ModInfo.PendingUpdate);

            // The selected row is replaced too: find its successor by Id, or the details
            // panel keeps showing the old row's state, such as an update that is installed now.
            var selectedId = SelectedMod?.Id;
            var selectedWasActive = SelectedMod?.IsActive;

            // Dispose VMs being replaced so their LanguageChanged subscriptions
            // don't accumulate across refreshes (H9).
            foreach (var vm in AvailableMods.Concat(ActiveMods))
                vm.Dispose();

            AvailableMods.Clear();
            ActiveMods.Clear();

            foreach (var mod in mods.OrderBy(m => m.EffectiveDisplayName))
            {
                var vm = new ModItemViewModel(mod);
                // Re-apply any update badge that was set before the refresh
                if (pendingUpdates.TryGetValue(vm.Id, out var pending)
                    && vm.Version != pending.LatestVersion)
                    vm.ApplyUpdate(pending);
                if (mod.IsActive) ActiveMods.Add(vm);
                else AvailableMods.Add(vm);
            }

            var multiplayerList = MultiplayerCompatibilityCatalog.ForInstalled(mods);
            foreach (var vm in AvailableMods.Concat(ActiveMods))
                vm.MultiplayerSide = multiplayerList == null
                    ? null
                    : MultiplayerCompatibilityRules.Classify(vm.ModInfo, multiplayerList);

            if (!string.IsNullOrEmpty(selectedId))
            {
                // An Id can be in both lists, so prefer the copy in the list it was selected in
                var successors = AvailableMods.Concat(ActiveMods)
                    .Where(v => string.Equals(v.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                SelectedMod = successors.FirstOrDefault(v => v.IsActive == selectedWasActive)
                    ?? successors.FirstOrDefault();
            }

            ApplyFilters();
            UpdateCompanionModState();

            var active = mods.Count(m => m.IsActive);
            var inactive = mods.Count(m => !m.IsActive);
            StatusMessage = mods.Count == 0
                ? _localization.GetString("status.no_mods_found", modsDir)
                : _localization.GetString("status.mods_found", mods.Count, active, inactive);
        });

        // Every operation that archives a version ends in a refresh
        _cacheCheckPending = true;
        CheckVersionCacheWhenIdle();
    }

    private bool _cacheCheckPending;
    private bool _cacheCheckRunning;
    // "Ignore" lasts until the next start
    private bool _cacheWarningIgnored;
    // Set when archiving was just turned off: the next check offers to delete all unused versions
    private bool _archivingTurnedOff;

    /// <summary>
    /// Runs a requested check of the version cache limit unless an operation is running; its end
    /// calls this again. A profile apply checks up front which versions are cached, so none may
    /// vanish meanwhile.
    /// </summary>
    private void CheckVersionCacheWhenIdle()
    {
        if (!_cacheCheckPending || _cacheCheckRunning) return;
        if (_cacheWarningIgnored && !_archivingTurnedOff) return;
        if (IsBusy || _isApplyingProfile || _isImportingModpack) return;
        _cacheCheckPending = false;
        _cacheCheckRunning = true;
        _ = CheckVersionCacheAsync();
    }

    private async Task CheckVersionCacheAsync()
    {
        try
        {
            if (await FindCacheOverflowAsync() == null)
            {
                _archivingTurnedOff = false;
                return;
            }

            // Operations open their own dialogs after the refresh; don't put the warning on top of them
            do await Task.Delay(500);
            while (GetMainWindow().OwnedWindows.Count > 0);
            if (IsBusy || _isApplyingProfile || _isImportingModpack)
            {
                _cacheCheckPending = true;
                return;
            }

            // The wait can be long, so look again before listing anything
            var turnedOff = _archivingTurnedOff;
            var found = await FindCacheOverflowAsync();
            _archivingTurnedOff = false;
            if (found is not { } overflow) return;

            var names = AvailableMods.Concat(ActiveMods)
                .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.OrdinalIgnoreCase);
            if (!await _dialogService.ShowCacheDeletionAsync(overflow,
                    turnedOff ? null : _settings.Settings.MaxCacheSizeBytes, id => names.GetValueOrDefault(id, id)))
            {
                // Also after "Keep", or the limit warning could follow right away
                _cacheWarningIgnored = true;
                _logger.LogInformation("Deleting {Count} cached version(s) declined ({Reason})",
                    overflow.ToDelete.Count, turnedOff ? "archiving turned off" : "over the limit, asked again at the next start");
                return;
            }

            var deleted = await _modInstall.DeleteCachedVersionsAsync(_settings.Settings.StoragePath, overflow.ToDelete);
            var freedMb = deleted.Sum(v => v.ArchiveSizeBytes) / (1024 * 1024);
            _logger.LogInformation("Deleted {Count} of {Total} cached version(s), {Size} MB freed",
                deleted.Count, overflow.ToDelete.Count, freedMb);
            await LoadVersionHistoryForSelectedAsync(SelectedMod);
            StatusMessage = _localization.GetString("status.cache_pruned", deleted.Count, overflow.ToDelete.Count, freedMb);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Checking the version cache limit failed");
        }
        finally
        {
            _cacheCheckRunning = false;
            CheckVersionCacheWhenIdle();
        }
    }

    /// <summary>
    /// The versions over the cache limit, or all unused ones when archiving was just turned off.
    /// Null when there are none or a profile can't be read.
    /// </summary>
    private async Task<VersionCacheOverflow?> FindCacheOverflowAsync()
    {
        var pinned = await _profileService.GetPinnedVersionsAsync(_settings.Settings.ProfilesPath);
        if (pinned == null)
        {
            _logger.LogWarning("Version cache limit not checked, a profile can't be read and may need a cached version");
            return null;
        }

        var overflow = await _modInstall.FindVersionCacheOverflowAsync(
            _settings.Settings.StoragePath, _archivingTurnedOff ? 0 : _settings.Settings.MaxCacheSizeBytes, pinned);
        return overflow.ToDelete.Count > 0 ? overflow : null;
    }

    private async Task RefreshProfileListAsync()
    {
        var profiles = await _profileService.GetProfilesAsync(_settings.Settings.ProfilesPath);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var current = SelectedProfileName;

            // Only profiles with a file are listed. Clearing the choices makes the ComboBox
            // report a null selection, which OnSelectedProfileChoiceChanged ignores.
            ProfileNames.Clear();
            ProfileChoices.Clear();
            foreach (var p in profiles)
            {
                ProfileNames.Add(p.Name);
                ProfileChoices.Add(p.Name);
            }
            ProfileChoices.Add(NewProfileEntry.Instance);

            SelectedProfileName = SelectedAfterRefresh(ProfileNames, current, _settings.Settings.ActiveProfileName);
            // The name may be unchanged, which skips OnSelectedProfileNameChanged.
            ShowSelectedProfile();
        });
    }

    /// <summary>
    /// The profile to select once the list holds <paramref name="names"/>: the current one if it
    /// is still listed (it may have been deleted), else the active one. An active profile without
    /// a file, such as the "Default" fresh settings name, leaves the dropdown blank.
    /// </summary>
    internal static string SelectedAfterRefresh(IReadOnlyCollection<string> names, string? current, string? active)
    {
        if (!string.IsNullOrEmpty(current) && names.Contains(current)) return current;
        if (!string.IsNullOrEmpty(active) && names.Contains(active)) return active;
        return "";
    }

    // ── Settings ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        var vm = App.Services.GetRequiredService<SettingsViewModel>();
        vm.Load(_settings.Settings);
        var dialog = new DVModManager.Views.SettingsDialog { DataContext = vm };
        await dialog.ShowDialog(GetMainWindow());
        if (!vm.Saved)
        {
            _logger.LogInformation("Settings closed without saving");
        }
        else
        {
            var previousGamePath = _settings.Settings.GamePath;
            var previousLanguage = _settings.Settings.Language;
            var previousStoragePath = _settings.Settings.StoragePath;
            var previousArchiving = _settings.Settings.EnableVersionArchiving;
            vm.Apply(_settings.Settings);             // copy UI values → AppSettings
            _archivingTurnedOff = previousArchiving && !_settings.Settings.EnableVersionArchiving;

            // The storage path only switches once its data has been moved there
            var newStoragePath = _settings.Settings.StoragePath;
            _settings.Settings.StoragePath = previousStoragePath;
            if (_storageMove.Check(previousStoragePath, newStoragePath) == StorageMoveCheck.Ok)
                await MoveStorageAsync(previousStoragePath, newStoragePath);

            await _settings.SaveAsync();
            _logger.LogInformation("Settings saved");
            if (_settings.Settings.GamePath != previousGamePath)
                _logger.LogInformation("Game path changed from {Old} to {New}", previousGamePath, _settings.Settings.GamePath);
            if (_settings.Settings.Language != previousLanguage)
                _logger.LogInformation("Language changed from {Old} to {New}", previousLanguage, _settings.Settings.Language);

            // Apply language change if it changed
            if (_settings.Settings.Language != previousLanguage)
            {
                _localization.SetLanguage(_settings.Settings.Language);
            }
            
            await RefreshModsAsync();
            await RefreshProfileListAsync();
            await LoadVersionHistoryForSelectedAsync(SelectedMod);

            // Restart file watchers if the game path changed
            if (_settings.Settings.GamePath != null &&
                _settings.Settings.GamePath != previousGamePath)
            {
                _modDiscovery.StartWatching(_settings.Settings.GamePath);
            }
        }
    }

    /// <summary>
    /// Moves versions, downloads and profiles to <paramref name=newPath/> and switches
    /// the storage path on success. On failure the old path stays in use.
    /// </summary>
    private async Task MoveStorageAsync(string oldPath, string newPath)
    {
        // Another operation may still be writing into the old storage folder
        if (IsBusy)
        {
            _logger.LogWarning("Storage move to {Path} skipped, another operation is running", newPath);
            StatusMessage = _localization.GetString("status.storage_move_busy");
            return;
        }

        _logger.LogInformation("Moving storage from {Old} to {New}", oldPath, newPath);
        SetBusy(_localization.GetString("busy.moving_storage", newPath, 0.0));
        var progress = new Progress<double>(p =>
            BusyMessage = _localization.GetString("busy.moving_storage", newPath, p));

        StorageMoveResult result;
        try
        {
            result = await _storageMove.MoveAsync(oldPath, newPath, progress);
        }
        finally
        {
            ClearBusy();
        }

        if (result == StorageMoveResult.Failed)
        {
            StatusMessage = _localization.GetString("status.storage_move_failed", newPath);
            await _dialogService.ShowMessageAsync(
                _localization.GetString("dialog.storage_move_title"),
                _localization.GetString("status.storage_move_failed", newPath));
            return;
        }

        _settings.Settings.StoragePath = newPath;
        StatusMessage = result == StorageMoveResult.MovedWithLeftovers
            ? _localization.GetString("status.storage_moved_leftovers", newPath, oldPath)
            : _localization.GetString("status.storage_moved", newPath);
    }

    [RelayCommand]
    private async Task OpenProfilesAsync()
    {
        var vm = App.Services.GetRequiredService<ProfileViewModel>();
        await vm.LoadProfilesAsync(_settings.Settings.ProfilesPath);
        vm.ImportProfileFile = (path, onImportStarted) => ImportProfileFileAsync(path, onImportStarted);
        vm.CreateProfileFromSave = CreateProfileFromSaveAsync;
        vm.RenameProfile = RenameProfileAsync;
        vm.InstalledMods = AllModInfos;
        var dialog = new DVModManager.Views.ProfileDialog { DataContext = vm };
        await dialog.ShowDialog(GetMainWindow());

        // Always refresh so deletions/imports are reflected in the dropdown
        await RefreshProfileListAsync();

        if (vm.Applied && vm.AppliedProfileName != null)
            await ApplyProfileAsync(vm.AppliedProfileName);
    }

    /// <summary>
    /// Imports a profile .json or a modpack .zip: resolves a name clash, saves the profile and asks whether
    /// to activate it. Returns the saved name when the user wants it activated, else null.
    /// </summary>
    private async Task<string?> ImportProfileFileAsync(string path, Action<string>? onImportStarted = null)
    {
        _logger.LogInformation("Importing profile from {Path}", path);
        if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var modpack = _profileService.ReadModpackProfile(path);
            if (modpack != null) return await ImportModpackAsync(path, modpack, onImportStarted);

            _logger.LogWarning("{Path} is not a modpack", path);
            await _dialogService.ShowMessageAsync(_localization.GetString("dialog.import_failed"),
                _localization.GetString("import.modpack.not_a_modpack", Path.GetFileName(path)));
            return null;
        }

        try
        {
            var imported = await _profileService.ImportProfileAsync(path);
            var overwritesActive = await ResolveImportNameAsync(imported);
            if (overwritesActive == null)
            {
                _logger.LogInformation("Import of profile {Name} cancelled at the name conflict", imported.Name);
                return null;
            }

            await _profileService.SaveProfileAsync(imported, _settings.Settings.ProfilesPath);
            await RefreshProfileListAsync();
            StatusMessage = _localization.GetString("status.profile_imported", imported.Name);

            if (overwritesActive.Value) await ForgetActiveProfileAsync();

            return await AskActivateImportedAsync(imported.Name) ? imported.Name : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Profile import from {Path} failed", path);
            await _dialogService.ShowMessageAsync(_localization.GetString("dialog.import_failed"), ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Lets the user pick a game save and stores a profile of the installed mods, active where the
    /// save had them loaded. Saves are only read. Returns the saved profile's name, or null when
    /// nothing was created.
    /// </summary>
    private async Task<string?> CreateProfileFromSaveAsync()
    {
        var title = _localization.GetString("savegame.title");
        _logger.LogInformation("Creating a profile from a save");
        // Reading saves is fine while the game runs, but an apply or import is moving mod folders.
        if (IsBusy || _isApplyingProfile || _isImportingModpack)
        {
            _logger.LogInformation("Profile from save blocked, another operation is running");
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.blocked"));
            return null;
        }

        var gamePath = _settings.Settings.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            _logger.LogInformation("Profile from save not possible, no game path set");
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.no_game_path"));
            return null;
        }

        var sessions = await _saveGames.ListSessionsAsync(_saveGames.GetSaveRoots(gamePath));
        if (sessions.Count == 0)
        {
            _logger.LogInformation("Profile from save not possible, no saves found");
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.no_saves"));
            return null;
        }

        var picked = await _dialogService.ShowSaveGamePickerAsync(sessions);
        if (picked == null)
        {
            _logger.LogInformation("Profile from save cancelled at the save picker");
            return null;
        }
        var (session, save) = picked.Value;

        IReadOnlyList<SaveGameMod> savedMods;
        try
        {
            savedMods = await _saveGames.ReadLoadedModsAsync(save.FilePath);
        }
        catch (SaveGameFormatException ex)
        {
            _logger.LogWarning(ex, "Save {Path} could not be decoded", save.FilePath);
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.unreadable"));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Save {Path} could not be opened", save.FilePath);
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.open_failed", ex.Message));
            return null;
        }
        catch (Exception ex)
        {
            // Whatever else a damaged save throws must not take the app down.
            _logger.LogWarning(ex, "Save {Path} could not be read", save.FilePath);
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.unreadable"));
            return null;
        }

        if (savedMods.Count == 0)
        {
            _logger.LogInformation("Save {Path} lists no mods", save.FilePath);
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.no_mods"));
            return null;
        }

        var built = _profileService.BuildProfileFromSave(session.Name,
            await _modDiscovery.ScanAllModsAsync(gamePath), savedMods);
        var profile = built.Profile;
        var overwritesActive = await ResolveImportNameAsync(profile);
        if (overwritesActive == null)
        {
            _logger.LogInformation("Profile from save cancelled at the name conflict");
            return null;
        }

        // An apply or import may have started from the main window while the dialogs were open.
        if (IsBusy || _isApplyingProfile || _isImportingModpack)
        {
            _logger.LogInformation("Profile from save blocked, another operation is running");
            await _dialogService.ShowMessageAsync(title, _localization.GetString("savegame.blocked"));
            return null;
        }

        await _profileService.SaveProfileAsync(profile, _settings.Settings.ProfilesPath);
        await RefreshProfileListAsync();
        _logger.LogInformation("Created profile {Name} from save {Path}: {Count} mod(s) in the save, {NotInstalled} not installed",
            profile.Name, save.FilePath, savedMods.Count, built.NotInstalled.Count);
        StatusMessage = _localization.GetString("status.profile_from_save", profile.Name);
        if (overwritesActive.Value) await ForgetActiveProfileAsync();

        if (built.NotInstalled.Count > 0)
        {
            var list = string.Join("\n", built.NotInstalled.Select(m =>
                string.IsNullOrEmpty(m.Version) ? m.Id : $"{m.Id} {m.Version}"));
            await _dialogService.ShowMessageAsync(_localization.GetString("savegame.not_installed_title"),
                _localization.GetString("savegame.not_installed_message", profile.Name) + "\n\n" + list);
        }

        return profile.Name;
    }

    /// <summary>
    /// Imports the modpacks among <paramref name="zipPaths"/>, detected by content rather than
    /// extension. Returns the other archives, to install as mods, and the profile the user
    /// wants activated (the last one when several modpacks are imported).
    /// </summary>
    private async Task<(List<string> ModArchives, string? ProfileToApply)> ImportModpacksAsync(
        IReadOnlyList<string> zipPaths)
    {
        var modArchives = new List<string>();
        string? profileToApply = null;
        foreach (var path in zipPaths)
        {
            var modpack = _profileService.ReadModpackProfile(path);
            if (modpack == null)
            {
                modArchives.Add(path);
                continue;
            }
            profileToApply = await ImportModpackAsync(path, modpack) ?? profileToApply;
        }
        return (modArchives, profileToApply);
    }

    /// <summary>
    /// Installs the mods bundled in a modpack (inactive) and saves its profile, then asks
    /// whether to activate it. Returns the saved name when the user wants it activated, else null.
    /// </summary>
    private async Task<string?> ImportModpackAsync(string zipPath, ModProfile imported,
        Action<string>? onImportStarted = null)
    {
        // Held from the first dialog on: an apply started meanwhile would move the folders
        // this import installs into. Callers apply the profile only after this returns.
        if (_isApplyingProfile || _isImportingModpack)
        {
            _logger.LogInformation("Modpack import of {Path} blocked, another apply or import is running", zipPath);
            await _dialogService.ShowMessageAsync(_localization.GetString("import.modpack.title"),
                _localization.GetString("status.modpack_import_blocked"));
            return null;
        }
        _isImportingModpack = true;
        try
        {
            return await ImportModpackCoreAsync(zipPath, imported, onImportStarted);
        }
        finally
        {
            _isImportingModpack = false;
            CheckVersionCacheWhenIdle();
        }
    }

    private bool _isImportingModpack;

    private async Task<string?> ImportModpackCoreAsync(string zipPath, ModProfile imported,
        Action<string>? onImportStarted)
    {
        var gamePath = _settings.Settings.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return null;
        _logger.LogInformation("Importing modpack {Path} as profile {Name} ({Count} mod(s))",
            zipPath, imported.Name, imported.Mods.Count);

        // The profile dialog and drag & drop bypass the command's CanModify check.
        if (IsGameRunning)
        {
            _logger.LogInformation("Modpack import blocked, the game is running");
            await _dialogService.ShowMessageAsync(_localization.GetString("import.modpack.title"),
                _localization.GetString("status.game_running_locked"));
            return null;
        }

        // A profile exported with settings only carries no mod files to warn about.
        if (_profileService.ModpackBundlesMods(zipPath)
            && !await _dialogService.ConfirmAsync(
                _localization.GetString("import.modpack.title"),
                _localization.GetString("import.modpack.security_warning")))
        {
            _logger.LogInformation("Modpack import cancelled at the security warning");
            return null;
        }

        var overwritesActive = await ResolveImportNameAsync(imported);
        if (overwritesActive == null)
        {
            _logger.LogInformation("Modpack import cancelled at the name conflict");
            return null;
        }

        IReadOnlyDictionary<string, byte[]> packSettings;
        try
        {
            packSettings = _profileService.ReadModpackSettings(zipPath, imported);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Reading mod settings from {Path} failed", zipPath);
            await _dialogService.ShowMessageAsync(_localization.GetString("dialog.import_failed"), ex.Message);
            return null;
        }
        IReadOnlySet<string> overwriteSettings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (packSettings.Count > 0)
        {
            var installed = InstalledModsById(await _modDiscovery.ScanAllModsAsync(gamePath));
            var existing = _profileService.FindExistingSettings(packSettings.Keys,
                installed.ToDictionary(p => p.Key, p => p.Value.FolderPath, StringComparer.OrdinalIgnoreCase));
            if (existing.Count > 0)
            {
                var chosen = await _dialogService.ShowSettingsOverwriteAsync(existing
                    .Select(id => (ModId: id, DisplayName: installed[id].EffectiveDisplayName))
                    .OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList());
                if (chosen == null)
                {
                    _logger.LogInformation("Modpack import cancelled at the settings overwrite choice");
                    return null;
                }
                overwriteSettings = chosen;
            }
        }

        ModSettingsWriteResult? settingsResult = null;
        onImportStarted?.Invoke(imported.Name);
        SetBusy(_localization.GetString("import.modpack.title") + "…");
        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "dvmm_modpack_" + Guid.NewGuid());
            try
            {
                await Task.Run(() =>
                    ZipExtraction.ExtractToDirectory(zipPath, tempDir));

                // Install only the bundled mods the profile lists. A partial pack leaves the rest
                // to applying the profile, which downloads or adds a placeholder for them.
                var bundledCount = 0;
                foreach (var modFolder in _profileService.ListBundledModFolders(tempDir, imported))
                {
                    bundledCount++;
                    // Installing would replace the user's own copies of these files. The pack's
                    // Settings.xml was read above and is written below by the same rule as config/.
                    ModLocalFiles.DeleteFrom(modFolder, Path.GetFileName(modFolder));
                    await _modInstall.InstallFromFolderAsync(
                        modFolder,
                        gamePath,
                        _settings.Settings.StoragePath,
                        activate: false);
                }

                if (packSettings.Count > 0)
                {
                    var scanned = await _modDiscovery.ScanAllModsAsync(gamePath);
                    var folders = InstalledModsById(scanned)
                        .ToDictionary(p => p.Key, p => p.Value.FolderPath, StringComparer.OrdinalIgnoreCase);
                    var overwrite = new HashSet<string>(overwriteSettings, StringComparer.OrdinalIgnoreCase);
                    await AddPlaceholderFoldersAsync(imported, packSettings.Keys, scanned, gamePath, folders, overwrite);
                    settingsResult = await Task.Run(() =>
                        _profileService.WriteModSettings(packSettings, folders, overwrite));
                }

                await _profileService.SaveProfileAsync(imported, _settings.Settings.ProfilesPath);
                await RefreshModsAsync();
                await RefreshProfileListAsync();
                _logger.LogInformation(
                    "Imported modpack {Name}: {Bundled} bundled mod(s) installed, settings written for {Written}, kept {Kept}, failed {Failed}",
                    imported.Name, bundledCount, settingsResult?.Written.Count ?? 0, settingsResult?.Kept.Count ?? 0,
                    settingsResult?.Failed.Count ?? 0);
                StatusMessage = _localization.GetString("status.modpack_imported", imported.Name);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); }
                catch (Exception ex) { _logger.LogDebug(ex, "Cleanup of {Path} failed", tempDir); }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Modpack import from {Path} failed", zipPath);
            ClearBusy();
            StatusMessage = _localization.GetString("status.modpack_import_failed");
            // A status line is hidden behind the profile dialog, so say it in a dialog too.
            await _dialogService.ShowMessageAsync(_localization.GetString("dialog.import_failed"), ex.Message);
            return null;
        }
        ClearBusy();

        if (settingsResult is { } r && (r.NotInstalled.Count > 0 || r.Failed.Count > 0))
        {
            var lines = new List<string>();
            if (r.NotInstalled.Count > 0)
                lines.Add(_localization.GetString("import.settings.not_installed", string.Join(", ", r.NotInstalled)));
            if (r.Failed.Count > 0)
                lines.Add(_localization.GetString("import.settings.failed", string.Join(", ", r.Failed)));
            await _dialogService.ShowMessageAsync(_localization.GetString("import.settings.title"),
                string.Join("\n\n", lines));
        }

        if (overwritesActive.Value) await ForgetActiveProfileAsync();
        return await AskActivateImportedAsync(imported.Name) ? imported.Name : null;
    }

    /// <summary>
    /// Maps each pack setting of an active profile mod that is still not installed to its placeholder
    /// folder in <c>Mods/</c>, creating the placeholder the way applying the profile would. The real mod
    /// later installs into that folder and keeps the Settings.xml. A placeholder's Settings.xml came
    /// from an earlier import rather than from the user, so it is replaced without asking.
    /// </summary>
    private async Task AddPlaceholderFoldersAsync(ModProfile profile, IEnumerable<string> modIds,
        IReadOnlyList<ModInfo> scanned, string gamePath, Dictionary<string, string> folders, HashSet<string> overwrite)
    {
        var modsDir = Path.Combine(gamePath, "Mods");
        foreach (var modId in modIds.Where(id => !folders.ContainsKey(id)).ToList())
        {
            var entry = profile.Mods.FirstOrDefault(e =>
                e.IsActive && string.Equals(e.ModId, modId, StringComparison.OrdinalIgnoreCase));
            if (entry == null) continue;

            var folder = scanned.FirstOrDefault(m =>
                m.IsPlaceholder && string.Equals(m.Id, modId, StringComparison.OrdinalIgnoreCase))?.FolderPath;
            if (folder == null)
            {
                try
                {
                    if (await ModPlaceholder.CreateAsync(modsDir, PlaceholderEntry(entry)))
                        folder = PathSafety.SafeCombine(modsDir, entry.ModId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Could not create placeholder for {ModId}", entry.ModId);
                }
            }
            // Reported as not installed when no placeholder could be made.
            if (folder == null) continue;

            folders[modId] = folder;
            overwrite.Add(modId);
        }
    }

    /// <summary>
    /// Installed mods by id, for finding where a mod's Settings.xml lives. The first scan hit wins,
    /// which is the active copy when a mod sits in both Mods and Mods.inactive, as installs resolve it.
    /// </summary>
    private static Dictionary<string, ModInfo> InstalledModsById(IReadOnlyList<ModInfo> mods)
    {
        var byId = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
            if (mod.HasMetadata && !mod.IsPlaceholder && !string.IsNullOrEmpty(mod.Id))
                byId.TryAdd(mod.Id, mod);
        return byId;
    }

    /// <summary>
    /// Asks how to handle an imported profile whose name is taken and adjusts its name.
    /// Returns null when the user cancels, otherwise whether the import replaces the active profile.
    /// </summary>
    private async Task<bool?> ResolveImportNameAsync(ModProfile imported)
    {
        var profilesPath = _settings.Settings.ProfilesPath;
        // The active profile name can point at no file (fresh settings name "Default"), so it
        // is replaced even when there is no clash to ask about.
        if (!await _profileService.ProfileExistsAsync(imported.Name, profilesPath))
            return IsActiveProfile(imported.Name);

        switch (await _dialogService.ShowImportConflictAsync(imported.Name))
        {
            case ImportConflictChoice.Overwrite:
                // Names are matched by their sanitized file name, so keep the stored spelling.
                var existing = await _profileService.GetProfileAsync(imported.Name, profilesPath);
                if (existing != null)
                {
                    imported.Name = existing.Name;
                    imported.CreatedAt = existing.CreatedAt;
                }
                return IsActiveProfile(imported.Name);

            case ImportConflictChoice.SaveAsNew:
                imported.Name = await _profileService.GetUniqueProfileNameAsync(imported.Name, profilesPath);
                return false;

            default:
                return null;
        }
    }

    private async Task<bool> AskActivateImportedAsync(string profileName)
    {
        var activate = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.activate_imported_title"),
            _localization.GetString("dialog.activate_imported_message", profileName));
        if (!activate) _logger.LogInformation("Imported profile {Name} saved without applying it", profileName);
        return activate;
    }

    // Compared like profile files, so "Default" and "default" are the same profile.
    private bool IsActiveProfile(string profileName) =>
        ProfileService.IsSameProfileFile(profileName, _settings.Settings.ActiveProfileName);

    /// <summary>
    /// Records that no profile is applied, for when the active profile's file was replaced
    /// by an import. The dropdown goes blank, so picking the profile applies it and Save
    /// cannot write the installed mods over the import.
    /// </summary>
    private async Task ForgetActiveProfileAsync()
    {
        _settings.Settings.ActiveProfileName = "";
        await _settings.SaveAsync();
        SelectedProfileName = "";
    }

    // ── Version history for selected mod ─────────────────────────────────────

    public async Task<IReadOnlyList<ModVersion>> GetVersionHistoryForSelectedAsync()
    {
        if (SelectedMod == null) return [];
        return await _versionCache.GetVersionHistoryAsync(SelectedMod.Id, _settings.Settings.StoragePath);
    }

    // ── UMM in-game enabled flag ─────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task ToggleUmmEnabledAsync()
    {
        var gamePath = _settings.Settings.GamePath;
        var mod = SelectedMod;
        if (gamePath == null || mod == null || !mod.IsActive || mod.IsMissing) return;

        var enable = !mod.UmmEnabled;
        List<ModItemViewModel> targets = [mod];
        if (enable)
        {
            var requiredVms = RequirementsDisabledInGame(mod);
            if (requiredVms.Count > 0)
                _logger.LogInformation("Enabling {ModId} in-game together with its requirements: {Required}",
                    mod.Id, string.Join(", ", requiredVms.Select(r => r.Id)));
            targets.AddRange(requiredVms);
        }
        else
        {
            var confirmed = await ConfirmDeactivationAsync(targets, inGame: true);
            if (confirmed == null) return;
            targets = confirmed;
        }

        var changed = new List<string>();
        var currentId = mod.Id;
        try
        {
            foreach (var target in targets)
            {
                currentId = target.Id;
                await _ummParams.SetEnabledAsync(gamePath, target.Id, enable);
                target.ModInfo.UmmEnabled = enable;
                target.UmmEnabled = enable;
                changed.Add(target.DisplayName);
            }
            StatusMessage = _localization.GetString(
                enable ? "status.umm_enabled_set" : "status.umm_disabled_set", string.Join(", ", changed));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write UMM params for {ModId}", currentId);
            StatusMessage = _localization.GetString("status.umm_params_write_error", ex.Message);
        }
    }

    /// <summary>The active mods that <paramref name="mod"/> needs, directly or not, and that are disabled in-game.</summary>
    private List<ModItemViewModel> RequirementsDisabledInGame(ModItemViewModel mod)
    {
        var required = ModRequirements.FindRequirementsRecursive(mod.ModInfo, ActiveModInfos())
            .Where(m => !m.UmmEnabled)
            .ToHashSet();
        return ActiveMods.Where(m => required.Contains(m.ModInfo)).ToList();
    }

    /// <summary>
    /// Enables in-game the requirements of a mod that was just activated, when they are
    /// disabled there. Does nothing when the mod itself is disabled in-game.
    /// </summary>
    private async Task EnableRequirementsInGameAsync(ModItemViewModel activated)
    {
        var gamePath = _settings.Settings.GamePath;
        if (gamePath == null || !activated.UmmEnabled) return;

        var required = RequirementsDisabledInGame(activated);
        if (required.Count == 0) return;

        _logger.LogInformation("Enabling in-game the requirements of activated {ModId}: {Required}",
            activated.Id, string.Join(", ", required.Select(r => r.Id)));
        foreach (var target in required)
        {
            try
            {
                await _ummParams.SetEnabledAsync(gamePath, target.Id, true);
                target.ModInfo.UmmEnabled = true;
                target.UmmEnabled = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to write UMM params for {ModId}", target.Id);
            }
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private bool CanModify() => !IsGameRunning && !IsBusy;

    private void OnGameRunningChanged(object? sender, bool running)
    {
        Dispatcher.UIThread.Post(() =>
        {
            IsGameRunning = running;
            if (running) _logger.LogInformation("Game started, mod changes locked");
            else _logger.LogInformation("Game exited");
            StatusMessage = running ? _localization.GetString("status.game_running_locked") : _localization.GetString("status.game_stopped_unlocked");
            ActivateSelectedModCommand.NotifyCanExecuteChanged();
            DeactivateSelectedModCommand.NotifyCanExecuteChanged();
            InstallModFromFileCommand.NotifyCanExecuteChanged();
            UninstallSelectedModCommand.NotifyCanExecuteChanged();
            UpdateSelectedModCommand.NotifyCanExecuteChanged();
            UpdateAllModsCommand.NotifyCanExecuteChanged();
            ApplyProfileCommand.NotifyCanExecuteChanged();
            RemoveSelectedModCommand.NotifyCanExecuteChanged();
            InstallCompanionModCommand.NotifyCanExecuteChanged();
            ToggleUmmEnabledCommand.NotifyCanExecuteChanged();

            // UMM rewrites Params.xml on exit; pick up in-game enable/disable changes.
            if (!running && !IsBusy)
                _ = RefreshModsAsync();
        });
    }

    private volatile bool _pendingExternalRefresh;

    private void OnModsChangedExternally(object? sender, EventArgs e)
    {
        if (IsBusy)
        {
            // Queue the refresh so it fires after the current operation completes
            _pendingExternalRefresh = true;
            return;
        }
        Dispatcher.UIThread.Post(async () => await RefreshModsAsync());
    }

    private void UpdateLocalizedStrings()
    {
        WindowTitle = _localization.GetString("window.title");
        PanelAvailableHeader = _localization.GetString("panel.available");
        PanelActiveHeader = _localization.GetString("panel.active");
        UpdateAppVersionLabel();
        UpdateRequirementState();
    }

    /// <summary>
    /// Unchecks every mod. Rows keep their check when they move between lists, so without
    /// this the next action would take the mods of the previous one along.
    /// </summary>
    private void ClearChecks()
    {
        foreach (var mod in AvailableMods.Concat(ActiveMods))
            mod.IsChecked = false;
    }

    private void MoveToActive(ModItemViewModel vm)
    {
        AvailableMods.Remove(vm);
        ActiveMods.Add(vm);
        ApplyFilters();
    }

    private void MoveToInactive(ModItemViewModel vm)
    {
        ActiveMods.Remove(vm);
        AvailableMods.Add(vm);
        ApplyFilters();
    }

    private void LogActivationResult(int activated, int total, IReadOnlyList<string> missingDeps)
    {
        if (missingDeps.Count > 0)
            _logger.LogInformation("Activated {Done} of {Count} mod(s), left inactive for missing dependencies: {Missing}",
                activated, total, string.Join("; ", missingDeps));
        else
            _logger.LogInformation("Activated {Done} of {Count} mod(s)", activated, total);
    }

    /// <summary>
    /// Shows which dependencies of the <paramref name="blocked"/> mods could not be found and
    /// lets the user activate them anyway. Returns the mods activated.
    /// </summary>
    private async Task<List<ModItemViewModel>> HandleMissingDependenciesAsync(
        IReadOnlyList<(ModItemViewModel Mod, List<string> Missing)> blocked)
    {
        var activated = new List<ModItemViewModel>();
        if (blocked.Count == 0 || _settings.Settings.GamePath == null) return activated;

        foreach (var (mod, missing) in blocked)
        {
            mod.State = ModState.MissingDependency;
        }

        var separator = Environment.NewLine + Environment.NewLine;
        var list = string.Join(Environment.NewLine,
            blocked.Select(b => $"• {b.Mod.DisplayName}: {string.Join(", ", b.Missing)}"));
        var activateAnyway = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.missing_deps_title"),
            _localization.GetString("dialog.missing_deps_message", list, separator),
            _localization.GetString("dialog.button.activate_anyway"),
            _localization.GetString("dialog.button.keep_inactive"));
        if (!activateAnyway) return activated;

        foreach (var (mod, _) in blocked)
        {
            var displayName = mod.DisplayName;
            if (await _modInstall.ActivateModAsync(mod.ModInfo, _settings.Settings.GamePath))
            {
                mod.SyncFromModel();
                MoveToActive(mod);
                await EnableRequirementsInGameAsync(mod);
                activated.Add(mod);
                _logger.LogInformation("Activated {Mod} despite missing dependencies", displayName);
            }
        }
        return activated;
    }

    /// <summary>
    /// Recursively activate all required dependencies (BFS).
    /// Returns the list of dependency IDs that could not be found at all.
    /// </summary>
    private async Task<List<string>> AutoActivateDependenciesAsync(ModItemViewModel vm)
    {
        if (_settings.Settings.GamePath == null) return [];

        // Use last-write-wins to handle any duplicates (e.g. mods with empty Id) (H3):
        // ToDictionary throws on duplicate/empty keys, so build via indexer instead.
        // Placeholders never satisfy a dependency; the mod they stand for is not installed.
        var activeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in ActiveMods)
            if (!string.IsNullOrEmpty(m.Id) && !m.IsPlaceholder)
                activeMap[m.Id] = m.Version;

        var inactiveMap = new Dictionary<string, ModItemViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in AvailableMods)
            if (!string.IsNullOrEmpty(m.Id) && !m.IsPlaceholder)
                inactiveMap[m.Id] = m;

        var trulyMissing = new List<string>();
        var activated    = new List<ModItemViewModel>();
        var processed    = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // BFS queue — seed with the direct requirements
        var queue = new Queue<string>();
        foreach (var req in vm.Requirements)
            queue.Enqueue(req);

        while (queue.Count > 0)
        {
            var req = queue.Dequeue();
            if (string.IsNullOrEmpty(req) || !processed.Add(req)) continue;

            ModRequirements.ParseRequirement(req, out var depId, out var minVersion);

            // Check if already active with a sufficient version
            if (activeMap.TryGetValue(depId, out var activeVersion))
            {
                if (minVersion != null && !ModRequirements.MeetsMinVersion(activeVersion, minVersion))
                    trulyMissing.Add(req); // Active but version too old
                continue;
            }

            if (inactiveMap.TryGetValue(depId, out var depVm))
            {
                // If a minimum version is required, check the available version too
                if (minVersion != null && !ModRequirements.MeetsMinVersion(depVm.Version, minVersion))
                {
                    trulyMissing.Add(req);
                    continue;
                }

                BusyMessage = _localization.GetString("busy.activating_dependency", depVm.DisplayName);
                var ok = await _modInstall.ActivateModAsync(depVm.ModInfo, _settings.Settings.GamePath);
                if (ok)
                {
                    depVm.SyncFromModel();
                    activated.Add(depVm);
                    activeMap[depId] = depVm.Version;
                    // Enqueue this dependency's own requirements for transitive resolution
                    foreach (var subReq in depVm.Requirements)
                        queue.Enqueue(subReq);
                }
                else
                {
                    trulyMissing.Add(req);
                }
            }
            else
            {
                trulyMissing.Add(req);
            }
        }

        // Move all activated dependencies in one pass (already on UI thread)
        foreach (var dep in activated)
        {
            AvailableMods.Remove(dep);
            ActiveMods.Add(dep);
        }
        if (activated.Count > 0)
            ApplyFilters();

        return trulyMissing;
    }

    private async Task PromptGamePathAsync()
    {
        var path = await _dialogService.PickFolderAsync(_localization.GetString("dialog.select_game_folder"));
        if (path == null || !_gameDetection.ValidateGamePath(path))
        {
            if (path == null)
                _logger.LogInformation("Game folder selection cancelled");
            else
                _logger.LogWarning("{Path} is not a Derail Valley folder", path);
            await _dialogService.ShowMessageAsync(_localization.GetString("dialog.error"), _localization.GetString("dialog.invalid_game_path"));
            return;
        }
        _settings.Settings.GamePath = path;
        _logger.LogInformation("Game path set to {Path}", path);
        await _settings.SaveAsync();
        await RefreshModsAsync();
    }

    private void SetBusy(string message)
    {
        IsBusy = true;
        DeleteCachedVersionCommand.NotifyCanExecuteChanged();
        BusyMessage = message;
        // The busy indicator shows the progress. A copy here would keep the first message
        // while the busy indicator moves on.
        StatusMessage = "";
        ActivateSelectedModCommand.NotifyCanExecuteChanged();
        DeactivateSelectedModCommand.NotifyCanExecuteChanged();
        RemoveSelectedModCommand.NotifyCanExecuteChanged();
        ToggleUmmEnabledCommand.NotifyCanExecuteChanged();
    }

    private void ClearBusy()
    {
        IsBusy = false;
        DeleteCachedVersionCommand.NotifyCanExecuteChanged();
        BusyMessage = "";
        ActivateSelectedModCommand.NotifyCanExecuteChanged();
        DeactivateSelectedModCommand.NotifyCanExecuteChanged();
        RemoveSelectedModCommand.NotifyCanExecuteChanged();
        ToggleUmmEnabledCommand.NotifyCanExecuteChanged();

        // Process any queued external refresh that was suppressed while busy
        if (_pendingExternalRefresh)
        {
            _pendingExternalRefresh = false;
            _ = RefreshModsAsync();
        }

        CheckVersionCacheWhenIdle();
    }

    // ── Manager update check ──────────────────────────────────────────────────

    private async Task CheckManagerUpdateAsync()
    {
        try
        {
            var http = _httpFactory.CreateClient("github");
            string json;
            json = await http.GetStringAsync(ManagerUpdateRepository);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Version", out var vProp)) return;
            var latestVersion = vProp.GetString();
            if (latestVersion == null) return;

            if (!IsNewerVersion(AppVersion, latestVersion)) return;

            _logger.LogInformation("Manager update {Version} available, running {Current}", latestVersion, AppVersion);
            LatestManagerVersion = latestVersion;
            ManagerUpdateUrl = doc.RootElement.TryGetProperty("ReleaseUrl", out var ruProp)
                ? ruProp.GetString() ?? ""
                : "";
            HasManagerUpdate = true;
            UpdateAppVersionLabel();
        }
        catch (Exception ex)
        {
            // Silent — don't bother the user, but do record the reason (H13)
            _logger.LogDebug(ex, "Manager update check failed");
        }
    }

    private static bool IsNewerVersion(string current, string latest)
    {
        if (Version.TryParse(Normalize(current), out var c) &&
            Version.TryParse(Normalize(latest), out var l))
            return l > c;
        return false;
    }

    private static string Normalize(string v)
    {
        var s = v.Trim().TrimStart('v', 'V');
        // Ensure at least Major.Minor for System.Version
        if (s.Count(c => c == '.') < 1) s += ".0";
        return s;
    }

    private void UpdateAppVersionLabel()
    {
        if (HasManagerUpdate)
            AppVersionLabel = _localization.GetString("app.version_update", AppVersion, LatestManagerVersion);
        else
            AppVersionLabel = _localization.GetString("app.version", AppVersion);
    }

    [RelayCommand]
    public async Task OpenManagerUpdateAsync()
    {
        if (!HasManagerUpdate || IsBusy) return;

        // Published build in a writable folder only; otherwise the release page is the way to update
        if (!_managerUpdate.CanSelfUpdate)
        {
            _logger.LogInformation("Self-update not possible here, opening the release page of {Version}", LatestManagerVersion);
            OpenManagerReleasePage();
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(
            _localization.GetString("dialog.manager_update_title"),
            _localization.GetString("dialog.manager_update_message", AppVersion, LatestManagerVersion),
            _localization.GetString("dialog.button.update_restart"),
            _localization.GetString("dialog.button.open_release_page"));
        if (!confirmed)
        {
            _logger.LogInformation("Self-update declined, opening the release page of {Version}", LatestManagerVersion);
            OpenManagerReleasePage();
            return;
        }

        _logger.LogInformation("Updating the manager from {Current} to {Version}", AppVersion, LatestManagerVersion);
        SetBusy(_localization.GetString("busy.manager_update_downloading", 0));
        var applied = false;
        try
        {
            var progress = new Progress<double>(p =>
                BusyMessage = _localization.GetString("busy.manager_update_downloading", (int)(p * 100)));
            var staged = await _managerUpdate.DownloadAndStageAsync(LatestManagerVersion, ManagerUpdateUrl, progress);

            BusyMessage = _localization.GetString("busy.manager_update_installing");
            _managerUpdate.ApplyUpdate(staged);
            applied = true;
            _managerUpdate.StartNewInstance();
        }
        catch (Exception ex) when (applied)
        {
            // The new executable is already in place; only the automatic restart failed
            _logger.LogError(ex, "Manager update installed, but the new instance could not be started");
            ClearBusy();
            await _dialogService.ShowMessageAsync(
                _localization.GetString("dialog.manager_update_title"),
                _localization.GetString("dialog.manager_update_restart_failed_message",
                    LatestManagerVersion, ex.Message, Environment.NewLine + Environment.NewLine));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Manager self-update failed");
            ClearBusy();
            var openPage = await _dialogService.ConfirmAsync(
                _localization.GetString("dialog.manager_update_failed_title"),
                _localization.GetString("dialog.manager_update_failed_message", ex.Message, Environment.NewLine + Environment.NewLine),
                _localization.GetString("dialog.button.open_release_page"),
                _localization.GetString("settings.button.cancel"));
            if (openPage) OpenManagerReleasePage();
            return;
        }

        // New instance is starting; let this one exit so its settings save hooks run
        if (Avalonia.Application.Current?.ApplicationLifetime is
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    private void OpenManagerReleasePage()
    {
        if (!string.IsNullOrEmpty(ManagerUpdateUrl))
            Helpers.PlatformHelper.Open(ManagerUpdateUrl);
    }

    private static Avalonia.Controls.Window GetMainWindow()
    {
        if (App.Services.GetService(typeof(DVModManager.Views.MainWindow)) is DVModManager.Views.MainWindow w) return w;
        return (Avalonia.Controls.Window)Avalonia.Application.Current!
            .ApplicationLifetime.Cast<Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime>()!
            .MainWindow!;
    }
}

// Extension for null-safe cast
file static class NullExtensions
{
    public static T Cast<T>(this object? o) where T : class =>
        o as T ?? throw new InvalidCastException($"Cannot cast to {typeof(T).Name}");
}
