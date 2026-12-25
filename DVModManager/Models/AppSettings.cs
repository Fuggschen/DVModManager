namespace DVModManager.Models;

public class AppSettings : PublicSettings
{
    public string? GamePath { get; set; }


    /// <summary>"Dark" or "Light"</summary>
    public string ThemeVariant { get; set; } = "Dark";

    /// <summary>Language code: "en", "de", "fr", etc.</summary>
    public string Language { get; set; } = "en";

    public bool AutoCheckUpdatesOnStartup { get; set; } = true;

    public bool EnableVersionArchiving { get; set; } = true;

    /// <summary>Maximum combined size of the version archives no profile uses. Default 5 GB.</summary>
    public long MaxCacheSizeBytes { get; set; } = 5L * 1024 * 1024 * 1024;

    /// <summary>
    /// Per-build default loader method: "Doorstop" for the Windows build,
    /// "Assembly" for the Linux build.
    /// </summary>
#if LOADER_DEFAULT_ASSEMBLY
    public const string DefaultUmmLoaderMethod = "Assembly";
#else
    public const string DefaultUmmLoaderMethod = "Doorstop";
#endif

    /// <summary>
    /// UMM loader injection method: "Doorstop" or "Assembly"
    /// (see <see cref="DefaultUmmLoaderMethod"/> for the per-build default).
    /// </summary>
    public string UmmLoaderMethod { get; set; } = DefaultUmmLoaderMethod;

    /// <summary>Where UMM is installed from: "Official" or "Alternative" (see <see cref="Models.UmmSource"/>).</summary>
    public string UmmSource { get; set; } = nameof(Models.UmmSource.Official);

    /// <summary><see cref="UmmSource"/> as the enum; unknown values fall back to Official.</summary>
    public static Models.UmmSource ParseUmmSource(string? value) =>
        Enum.TryParse<Models.UmmSource>(value, out var source) && Enum.IsDefined(source)
            ? source
            : Models.UmmSource.Official;

    /// <summary>Patched Mono runtime build to install: "Standard" or "Debug".</summary>
    public string MonoRuntimeChannel { get; set; } = nameof(Models.MonoRuntimeChannel.Standard);

    /// <summary>User-defined visual groups for both mod panels.</summary>
    public List<ModGroup> ModGroups { get; set; } = [];

    /// <summary>Group IDs that are currently collapsed in the Available panel (persisted).</summary>
    public HashSet<string> CollapsedGroupIdsAvailable { get; set; } = [];

    /// <summary>Group IDs that are currently collapsed in the Active panel (persisted).</summary>
    public HashSet<string> CollapsedGroupIdsActive { get; set; } = [];

    /// <summary>Legacy field — migrated to per-panel sets on load.</summary>
    public HashSet<string>? CollapsedGroupIds { get; set; }

    // --- Derived paths ---
    public string VersionsPath => Path.Combine(StoragePath, "versions");
    public string DownloadsPath => Path.Combine(StoragePath, "downloads");
    public string LogsPath => Path.Combine(StoragePath, "logs");
}
