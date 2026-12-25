using Avalonia.Controls;
using DVModManager.Models;
using DVModManager.Services;
using DVModManager.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DVModManager.Tests.ViewModels;

public class SettingsViewModelTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "SettingsVm_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => TestData.DeleteDirectory(_workDir);

    private StorageMoveService CreateStorageMove() =>
        new(NullLogger<StorageMoveService>.Instance, _workDir);

    private class DummyDialogService : IDialogService
    {
        public string? FileToOpen { get; set; }
        public bool ConfirmResult { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public List<string> Messages { get; } = [];

        public void SetOwner(Window owner) { }
        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
        public List<string> Errors { get; } = [];
        public Task ShowErrorAsync(string title, string message)
        {
            Errors.Add(message);
            return Task.CompletedTask;
        }
        public Task<bool> ConfirmAsync(string title, string message)
        {
            ConfirmCalls++;
            return Task.FromResult(ConfirmResult);
        }
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel, string cancelLabel) => Task.FromResult(true);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> OpenFileAsync(string title, string filterName, string[] extensions) => Task.FromResult(FileToOpen);
        public Task<IReadOnlyList<string>> OpenFilesAsync(string title, string filterName, string[] extensions) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string?> SaveFileAsync(string title, string filterName, string[] extensions, string? defaultFileName = null) => Task.FromResult<string?>(null);
        public Task<bool> ShowCacheDeletionAsync(VersionCacheOverflow overflow, long? maxSizeBytes, Func<string, string> displayName) => Task.FromResult(false);
        public Task<ExportChoice> ShowExportOptionsAsync(string title, bool showMultiplayerOptions) => Task.FromResult(new ExportChoice(ExportOption.Json, false));
        public Task<IReadOnlySet<string>?> ShowSettingsOverwriteAsync(IReadOnlyList<(string ModId, string DisplayName)> mods) => Task.FromResult<IReadOnlySet<string>?>(null);
        public Task<IReadOnlySet<string>?> ShowZipModSelectionAsync(IReadOnlyList<ZipExportCandidate> mods) => Task.FromResult<IReadOnlySet<string>?>(null);
        public Task<ImportConflictChoice> ShowImportConflictAsync(string profileName) => Task.FromResult(ImportConflictChoice.Cancel);
        public Task<RequiredByChoice> ShowRequiredByWarningAsync(string message, bool inGame = false) => Task.FromResult(RequiredByChoice.Cancel);
        public Task<string?> ShowNewProfileNameAsync(string initialName, string? title = null, string? message = null) => Task.FromResult<string?>(null);
        public Task<(SaveSession Session, SaveGameInfo Save)?> ShowSaveGamePickerAsync(IReadOnlyList<SaveSession> sessions) => Task.FromResult<(SaveSession, SaveGameInfo)?>(null);
        public Task<IReadOnlySet<string>?> ShowProfileApplyOverviewAsync(string profileName, ProfileApplyOverview overview) => Task.FromResult<IReadOnlySet<string>?>(null);
        public Task<bool> ShowFailedDownloadsAsync(string title, IReadOnlyList<(string ModId, string? HomePageUrl)> failedMods) => Task.FromResult(false);
    }

    private class StubLoaderService : IUmmLoaderService
    {
        public int InstallCalls { get; private set; }
        public string? InstalledVersion { get; set; }
        public string? LastVersion { get; private set; }
        public int ZipInstalls { get; private set; }
        public UmmPackageCheck PackageCheck { get; set; } = new(UmmPackageProblem.None, "0.34.0", []);
        public UmmLoaderStatus GetStatus(string gamePath) => new() { InstalledVersion = InstalledVersion };
        public UmmSource? LastSource { get; private set; }
        public Task<bool> InstallAsync(string gamePath, string? version = null, UmmSource source = UmmSource.Official,
            IProgress<double>? progress = null, CancellationToken ct = default)
        {
            InstallCalls++;
            LastVersion = version;
            LastSource = source;
            return Task.FromResult(true);
        }
        public Task<bool> InstallFromZipAsync(string zipPath, string gamePath,
            CancellationToken ct = default)
        {
            ZipInstalls++;
            return Task.FromResult(true);
        }
        public UmmPackageCheck CheckPackage(string zipPath) => PackageCheck;
        public Task<bool> UninstallAsync(string gamePath, CancellationToken ct = default) => Task.FromResult(true);
    }

    private class StubUmmFeedService(params string[] versions) : IUmmReleaseFeedService
    {
        public string[] AlternativeVersions { get; set; } = [];
        public Task<IReadOnlyList<UmmReleaseInfo>> GetCandidatesAsync(UmmSource source = UmmSource.Official,
            CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<UmmReleaseInfo>>(
                (source == UmmSource.Alternative ? AlternativeVersions : versions)
                .Select(v => new UmmReleaseInfo { Version = v, Source = source }).ToList());
    }

    private SettingsViewModel CreateLoaderVm(DummyDialogService dialog, StubLoaderService loader, params string[] feedVersions) =>
        CreateLoaderVm(dialog, loader, new StubUmmFeedService(feedVersions));

    private SettingsViewModel CreateLoaderVm(DummyDialogService dialog, StubLoaderService loader, StubUmmFeedService feed)
    {
        var settings = TestData.CreateSettingsService(_workDir);
        settings.Settings.GamePath = "/path/to/game";
        var vm = new SettingsViewModel(dialog, new GameDetectionService(NullLogger<GameDetectionService>.Instance),
            settings, loader, feed, CreateStorageMove(), new StubRuntimeService(),
            NullLogger<SettingsViewModel>.Instance);
        vm.Load(settings.Settings);
        return vm;
    }

    [Fact]
    public async Task LoaderSource_Alternative_ListsItsVersions_AndInstallsFromIt()
    {
        var loader = new StubLoaderService();
        var feed = new StubUmmFeedService("0.34.0", "0.33.3") { AlternativeVersions = ["0.33.5", "0.33.4"] };
        var vm = CreateLoaderVm(new DummyDialogService(), loader, feed);

        vm.SelectedLoaderSourceIndex = (int)UmmSource.Alternative;
        await vm.InstallLoaderCommand.ExecuteAsync(null);

        Assert.Equal(["0.33.5", "0.33.4"], vm.AvailableLoaderVersions);
        Assert.Equal("0.33.5", loader.LastVersion);
        Assert.Equal(UmmSource.Alternative, loader.LastSource);
    }

    [Fact]
    public void LoaderSource_Change_IsSaved()
    {
        var settings = TestData.CreateSettingsService(_workDir);
        settings.Settings.GamePath = "/path/to/game";
        var vm = new SettingsViewModel(new DummyDialogService(), new GameDetectionService(NullLogger<GameDetectionService>.Instance),
            settings, new StubLoaderService(), new StubUmmFeedService("0.34.0"), CreateStorageMove(), new StubRuntimeService(),
            NullLogger<SettingsViewModel>.Instance);
        vm.Load(settings.Settings);

        vm.SelectedLoaderSourceIndex = (int)UmmSource.Alternative;

        Assert.Equal(nameof(UmmSource.Alternative), settings.Settings.UmmSource);
    }

    [Fact]
    public void LoaderSource_Saved_IsSelectedOnLoad_WithItsNewestVersion()
    {
        var settings = TestData.CreateSettingsService(_workDir);
        settings.Settings.GamePath = "/path/to/game";
        settings.Settings.UmmSource = nameof(UmmSource.Alternative);
        var feed = new StubUmmFeedService("0.34.0") { AlternativeVersions = ["0.33.5", "0.33.4"] };
        var vm = new SettingsViewModel(new DummyDialogService(), new GameDetectionService(NullLogger<GameDetectionService>.Instance),
            settings, new StubLoaderService(), feed, CreateStorageMove(), new StubRuntimeService(),
            NullLogger<SettingsViewModel>.Instance);

        vm.Load(settings.Settings);

        Assert.Equal((int)UmmSource.Alternative, vm.SelectedLoaderSourceIndex);
        Assert.Equal("0.33.5", vm.SelectedLoaderVersion);
    }

    [Fact]
    public void LoaderVersions_ListTheFeedVersions_AndSelectTheNewest()
    {
        var vm = CreateLoaderVm(new DummyDialogService(), new StubLoaderService(), "0.34.0", "0.33.3");

        Assert.Equal(["0.34.0", "0.33.3"], vm.AvailableLoaderVersions);
        Assert.Equal("0.34.0", vm.SelectedLoaderVersion);
    }

    [Fact]
    public async Task InstallLoader_InstallsTheSelectedVersion()
    {
        var loader = new StubLoaderService();
        var vm = CreateLoaderVm(new DummyDialogService(), loader, "0.34.0", "0.33.3");

        await vm.InstallLoaderCommand.ExecuteAsync(null);

        Assert.Equal("0.34.0", loader.LastVersion);
    }

    [Fact]
    public async Task InstallLoader_OlderThanInstalled_AsksFirst()
    {
        var dialog = new DummyDialogService { ConfirmResult = false };
        var loader = new StubLoaderService { InstalledVersion = "0.34.0" };
        var vm = CreateLoaderVm(dialog, loader, "0.34.0", "0.33.3");

        vm.SelectedLoaderVersion = "0.33.3";
        await vm.InstallLoaderCommand.ExecuteAsync(null);

        Assert.Equal(1, dialog.ConfirmCalls);
        Assert.Equal(0, loader.InstallCalls);
    }

    [Fact]
    public async Task InstallLoader_NewerThanInstalled_DoesNotAsk()
    {
        var dialog = new DummyDialogService();
        var loader = new StubLoaderService { InstalledVersion = "0.33.3" };
        var vm = CreateLoaderVm(dialog, loader, "0.34.0", "0.33.3");

        await vm.InstallLoaderCommand.ExecuteAsync(null);

        Assert.Equal(0, dialog.ConfirmCalls);
        Assert.Equal("0.34.0", loader.LastVersion);
    }

    [Fact]
    public async Task InstallLoaderFromZip_IncompletePackage_NamesTheMissingFilesAndInstallsNothing()
    {
        var dialog = new DummyDialogService { FileToOpen = "umm.zip" };
        var loader = new StubLoaderService
        {
            PackageCheck = new(UmmPackageProblem.MissingFiles, "0.34.0", ["dnlib.dll"])
        };
        var vm = CreateLoaderVm(dialog, loader);

        await vm.InstallLoaderFromZipCommand.ExecuteAsync(null);

        Assert.Equal(0, loader.ZipInstalls);
        Assert.Single(dialog.Messages);
    }

    [Fact]
    public async Task InstallLoaderFromZip_FullPackage_Installs()
    {
        var dialog = new DummyDialogService { FileToOpen = "umm.zip" };
        var loader = new StubLoaderService();
        var vm = CreateLoaderVm(dialog, loader);

        await vm.InstallLoaderFromZipCommand.ExecuteAsync(null);

        Assert.Equal(1, loader.ZipInstalls);
    }

    private class StubRuntimeService : IMonoRuntimeService
    {
        public MonoRuntimeStatus GetStatus(string gamePath, MonoRuntimeChannel channel) => new();
        public Task<MonoRuntimeRelease?> GetLatestReleaseAsync(MonoRuntimeChannel channel, CancellationToken ct = default)
            => Task.FromResult<MonoRuntimeRelease?>(null);
        public Task<bool> InstallPatchAsync(string gamePath, MonoRuntimeChannel channel,
            IProgress<double>? progress = null, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RestoreOriginalAsync(string gamePath, CancellationToken ct = default) => Task.FromResult(true);
    }

    [Fact]
    public void Load_And_Apply_CorrectlyMapsAppSettings()
    {
        var gameDetection = new GameDetectionService(NullLogger<GameDetectionService>.Instance);
        var dialogService = new DummyDialogService();
        var vm = new SettingsViewModel(dialogService, gameDetection, TestData.CreateSettingsService(_workDir), new StubLoaderService(), new StubUmmFeedService(), CreateStorageMove(), new StubRuntimeService(), NullLogger<SettingsViewModel>.Instance);

        var originalSettings = new AppSettings
        {
            GamePath = "/path/to/game",
            StoragePath = "/path/to/storage",
            AutoCheckUpdatesOnStartup = true,
            EnableVersionArchiving = true,
            MaxCacheSizeBytes = 10L * 1024 * 1024 * 1024,
            ThemeVariant = "Light",
            Language = "de"
        };

        vm.Load(originalSettings);

        Assert.Equal("/path/to/game", vm.GamePath);
        Assert.Equal("/path/to/storage", vm.StoragePath);
        Assert.True(vm.AutoCheckUpdates);
        Assert.True(vm.EnableVersionArchiving);
        Assert.Equal(10, vm.MaxCacheGb);
        Assert.Equal("Light", vm.ThemeVariant);
        Assert.Equal("de", vm.Language);
        Assert.False(vm.Saved);

        // Modify VM properties
        vm.GamePath = "  "; // should turn to null in Apply
        vm.StoragePath = "/new/storage";
        vm.AutoCheckUpdates = false;
        vm.EnableVersionArchiving = false;
        vm.MaxCacheGb = 3;
        vm.ThemeVariant = "Dark";
        vm.Language = "en";

        var targetSettings = new AppSettings();
        vm.Apply(targetSettings);

        Assert.Null(targetSettings.GamePath);
        Assert.Equal("/new/storage", targetSettings.StoragePath);
        Assert.False(targetSettings.AutoCheckUpdatesOnStartup);
        Assert.False(targetSettings.EnableVersionArchiving);
        Assert.Equal(3L * 1024 * 1024 * 1024, targetSettings.MaxCacheSizeBytes);
        Assert.Equal("Dark", targetSettings.ThemeVariant);
        Assert.Equal("en", targetSettings.Language);
    }

    [Fact]
    public void AvailableLanguages_ContainsExpectedEntries()
    {
        var gameDetection = new GameDetectionService(NullLogger<GameDetectionService>.Instance);
        var dialogService = new DummyDialogService();
        var vm = new SettingsViewModel(dialogService, gameDetection, TestData.CreateSettingsService(_workDir), new StubLoaderService(), new StubUmmFeedService(), CreateStorageMove(), new StubRuntimeService(), NullLogger<SettingsViewModel>.Instance);

        Assert.Contains("en", vm.AvailableLanguages);
        Assert.Contains("de", vm.AvailableLanguages);
        Assert.Contains("fr", vm.AvailableLanguages);
        Assert.Contains("zh", vm.AvailableLanguages);

        Assert.Equal("English", vm.LanguageDisplayNames["en"]);
        Assert.Equal("Deutsch", vm.LanguageDisplayNames["de"]);
    }

    [Fact]
    public async Task InstallLoader_AppliesSelectedMethodBeforeInstalling()
    {
        // Regression: the dropdown selection only reached AppSettings on Save,
        // so installing with "Assembly" selected used the old value and
        // installed Doorstop instead.
        var gameDetection = new GameDetectionService(NullLogger<GameDetectionService>.Instance);
        var dialogService = new DummyDialogService();
        var settings = TestData.CreateSettingsService(_workDir);
        settings.Settings.GamePath = "/path/to/game";
        var loader = new StubLoaderService();
        var vm = new SettingsViewModel(dialogService, gameDetection, settings, loader, new StubUmmFeedService(), CreateStorageMove(), new StubRuntimeService(), NullLogger<SettingsViewModel>.Instance);
        vm.Load(settings.Settings);

        vm.LoaderMethod = "Assembly";
        await vm.InstallLoaderCommand.ExecuteAsync(null);

        Assert.Equal(1, loader.InstallCalls);
        Assert.Equal("Assembly", settings.Settings.UmmLoaderMethod);
    }

    [Theory]
    [InlineData("Debug", "Debug")]
    [InlineData("Standard", "Standard")]
    [InlineData("bogus", "Standard")]
    public void Load_And_Apply_MapsRuntimeChannel(string stored, string expected)
    {
        var gameDetection = new GameDetectionService(NullLogger<GameDetectionService>.Instance);
        var vm = new SettingsViewModel(new DummyDialogService(), gameDetection, TestData.CreateSettingsService(_workDir), new StubLoaderService(), new StubUmmFeedService(), CreateStorageMove(), new StubRuntimeService(), NullLogger<SettingsViewModel>.Instance);

        vm.Load(new AppSettings { MonoRuntimeChannel = stored });
        Assert.Equal(expected, vm.RuntimeChannel);

        var target = new AppSettings();
        vm.Apply(target);
        Assert.Equal(expected, target.MonoRuntimeChannel);
    }

    [Fact]
    public void AppSettings_DefaultsToStandardRuntimeChannel()
    {
        Assert.Equal("Standard", new AppSettings().MonoRuntimeChannel);
    }
}
