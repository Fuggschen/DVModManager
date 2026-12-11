using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DVModManager.Helpers;
using DVModManager.Models;
using DVModManager.Services;
using DVModManager.ViewModels;
using DVModManager.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DVModManager;

public class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        Services = services.BuildServiceProvider();

        // Initialize localization service with default language (English).
        // If settings are loaded later, the language will be updated via MainWindowViewModel.
        // For now, we just ensure the service is ready before any UI is created.
        var localizationService = Services.GetRequiredService<ILocalizationService>();
        // Expose as an Application-level resource so XAML can bind to it via {StaticResource Loc}
        Resources["Loc"] = localizationService;
        // Language will be applied after settings load in MainWindowViewModel.InitializeAsync()

        // Catch unhandled exceptions on any thread and surface them in the status bar / console
        // Use the shared resolver so logs land with settings, incl. XDG_CONFIG_HOME on Linux (H8)
        var logDir = ManagerStorage.LogsDirectory;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            var text = ex?.ToString() ?? e.ExceptionObject?.ToString() ?? "Unknown error";
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var entry = $"[{stamp}] [FATAL] Unhandled exception (terminating={e.IsTerminating}):{Environment.NewLine}{text}{Environment.NewLine}";
            try
            {
                Directory.CreateDirectory(logDir);
                File.AppendAllText(ManagerStorage.LogFilePath(logDir, DateTime.Now), entry);
            }
            catch { }
            Console.Error.WriteLine(entry);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            var text = e.Exception.ToString();
            var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var entry = $"[{stamp}] [TASK] Unobserved task exception:{Environment.NewLine}{text}{Environment.NewLine}";
            try
            {
                Directory.CreateDirectory(logDir);
                File.AppendAllText(ManagerStorage.LogFilePath(logDir, DateTime.Now), entry);
            }
            catch { }
            Console.Error.WriteLine(entry);
            e.SetObserved();
        };

        // Remove the executable replaced by a self-update in the previous session
        _ = Services.GetRequiredService<IManagerUpdateService>().CleanupOldFilesAsync();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow { DataContext = vm };

            // Provide the window reference to the dialog service
            Services.GetRequiredService<IDialogService>().SetOwner(window);

            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) =>
            {
                Services.GetRequiredService<IGameDetectionService>().Dispose();
                Services.GetRequiredService<IModDiscoveryService>().Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Logging
        var logDir = ManagerStorage.LogsDirectory;
        services.AddLogging(b =>
        {
            b.AddConsole();
            b.AddProvider(new FileLoggerProvider(logDir, LogLevel.Debug));
            LoggingSetup.ConfigureFilters(b);
        });

        // HTTP — named clients so every consumer pools connections (M7) and the
        // User-Agent is set exactly once instead of per request.
        // Every client races IPv6 against IPv4: hosts like GitHub and the lobby server have
        // both, and without the race a broken IPv6 route ends in a timeout (mostly on Linux).
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() =>
            new System.Net.Http.SocketsHttpHandler { ConnectCallback = DualStackConnector.ConnectAsync }));
        services.AddHttpClient("github", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(60);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("DVModManager/1.0");
        });
        services.AddHttpClient("nexus", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(60);
        });
        services.AddHttpClient("lobby", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("DVModManager/1.0");
        });

        // Localization (must be registered early, before UI/ViewModels)
        services.AddSingleton<ILocalizationService, LocalizationService>();

        // Core infrastructure
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IDialogService, DialogService>();

        // Game & mod services
        services.AddSingleton<IGameDetectionService, GameDetectionService>();
        services.AddSingleton<IModDiscoveryService, ModDiscoveryService>();
        services.AddSingleton<IVersionCacheService, VersionCacheService>();
        services.AddSingleton<IStorageMoveService, StorageMoveService>();
        services.AddSingleton<IModInstallService, ModInstallService>();
        services.AddSingleton<IProfileService, ProfileService>();
        services.AddSingleton<ISaveGameService, SaveGameService>();
        services.AddSingleton<IMultiplayerServerService, MultiplayerServerService>();

        // Update services
        services.AddSingleton<IGitHubModsService, GitHubModsService>();
        services.AddSingleton<INexusModsService, NexusModsService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<IManagerUpdateService, ManagerUpdateService>();

        // UMM loader integration
        services.AddSingleton<IUmmReleaseFeedService, UmmReleaseFeedService>();
        services.AddSingleton<IUmmPayloadService, UmmPayloadService>();
        services.AddSingleton<AssemblyPatcher>();
        services.AddSingleton<IUmmLoaderService, UmmLoaderService>();
        services.AddSingleton<IUmmParamsService, UmmParamsService>();
        services.AddSingleton<IMonoRuntimeService, MonoRuntimeService>();

        // ViewModels
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<ProfileViewModel>();
        services.AddTransient<ServerBrowserViewModel>();
    }
}
