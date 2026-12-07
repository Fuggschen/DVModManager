using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace DVModManager.Services;

public sealed class GameDetectionService : IGameDetectionService
{
    private const string ProcessName = "DerailValley";
    private const int SteamAppId = 588030;

    private readonly ILogger<GameDetectionService> _logger;
    private readonly Timer _pollingTimer;
    private bool _lastRunningState;

    public event EventHandler<bool>? GameRunningChanged;

    public GameDetectionService(ILogger<GameDetectionService> logger)
    {
        _logger = logger;
        _lastRunningState = IsGameRunning();
        _pollingTimer = new Timer(Poll, null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
    }

    private void Poll(object? state)
    {
        var running = IsGameRunning();
        if (running != _lastRunningState)
        {
            _lastRunningState = running;
            GameRunningChanged?.Invoke(this, running);
        }
    }

    /// <summary>
    /// True when Derail Valley is running, found either by its own process or by
    /// Steam reporting app 588030 as running. Process instances are always disposed
    /// (the poll loop calls this every 3s and leaking handles adds up) (H10).
    /// </summary>
    public bool IsGameRunning()
    {
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return false; }

        var found = false;
        var steamRunning = false;
        try
        {
            foreach (var process in processes)
            {
                string name;
                try { name = process.ProcessName; }
                catch { continue; }

                if (!found && MatchesGameProcess(process, name)) found = true;
                if (!steamRunning && name.Equals("steam", StringComparison.OrdinalIgnoreCase)) steamRunning = true;
            }
        }
        catch { /* keep what was found so far */ }
        finally
        {
            // Always dispose every Process handle, matched or not (H10)
            foreach (var process in processes)
            {
                try { process.Dispose(); } catch { /* best-effort */ }
            }
        }

        // Steam keeps RunningAppID after a crash, so only trust it while Steam is up;
        // a stale value would otherwise lock all mod changes.
        return found || (steamRunning && SteamReportsGameRunning());
    }

    private static bool MatchesGameProcess(Process process, string name)
    {
        if (IsGameProcessName(name)) return true;

        // Wine can leave the process named after the loader. Its argv[0] is the
        // Windows path of the exe, so check that instead of MainModule (which
        // points at the loader binary).
        if (OperatingSystem.IsLinux() && WineProcessNames.Contains(name))
        {
            try
            {
                var cmdline = File.ReadAllText($"/proc/{process.Id}/cmdline");
                return IsGameCommandLine(cmdline.Split('\0')[0]);
            }
            catch
            {
                // Process exited or belongs to another user
                return false;
            }
        }

        return false;
    }

    private static readonly HashSet<string> WineProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "wine", "wine64", "wine-preloader", "wine64-preloader",
    };

    /// <summary>
    /// Matches the game's process name. On Linux the name comes from
    /// /proc/&lt;pid&gt;/comm, which is cut to 15 characters, so a Proton game shows up
    /// as <c>DerailValley.ex</c>; .NET cannot restore it because Wine's argv[0] is a
    /// backslash path.
    /// </summary>
    internal static bool IsGameProcessName(string name) =>
        name.StartsWith(ProcessName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Matches argv[0] of a Wine process, a Windows path such as
    /// <c>Z:\games\Derail Valley\DerailValley.exe</c>, or a Unix path.
    /// </summary>
    internal static bool IsGameCommandLine(string argv0)
    {
        var fileName = argv0[(argv0.LastIndexOfAny(['/', '\\']) + 1)..];
        return fileName.Equals(ProcessName + ".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SteamReportsGameRunning()
    {
        if (OperatingSystem.IsWindows()) return ReadRunningAppIdWindows() == SteamAppId;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] registryFiles =
        [
            Path.Combine(home, ".steam", "registry.vdf"),
            Path.Combine(home, ".steam", "steam", "registry.vdf"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".steam", "registry.vdf"),
        ];

        foreach (var file in registryFiles)
        {
            try
            {
                if (File.Exists(file) && ParseRunningAppId(File.ReadAllText(file)) == SteamAppId) return true;
            }
            catch
            {
                // Steam rewrites the file while running; try again on the next poll
            }
        }
        return false;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int? ReadRunningAppIdWindows()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("RunningAppID") is int id ? id : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads <c>RunningAppID</c> from the text of Steam's registry.vdf.</summary>
    internal static int? ParseRunningAppId(string vdf)
    {
        var m = Regex.Match(vdf, @"""RunningAppID""\s+""(\d+)""", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : null;
    }

    public string? DetectGamePath()
    {
        if (OperatingSystem.IsWindows())
        {
            var path = DetectViaRegistryWindows();
            if (path != null) return path;
        }

        return DetectViaSteamConfigFile();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private string? DetectViaRegistryWindows()
    {
        try
        {
            using var key =
                Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Wow6432Node\Valve\Steam")
                ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");

            if (key?.GetValue("InstallPath") is not string steamPath) return null;
            return FindDerailValleyInLibraries(steamPath);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Registry-based Steam detection failed");
            return null;
        }
    }

    private string? DetectViaSteamConfigFile()
    {
        var steamPaths = new List<string>();

        if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            steamPaths.Add(Path.Combine(home, ".steam", "steam"));
            steamPaths.Add(Path.Combine(home, ".local", "share", "Steam"));
        }

        foreach (var steamPath in steamPaths)
        {
            if (!Directory.Exists(steamPath)) continue;
            var result = FindDerailValleyInLibraries(steamPath);
            if (result != null) return result;
        }
        return null;
    }

    private string? FindDerailValleyInLibraries(string steamPath)
    {
        var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        var libraryPaths = File.Exists(vdfPath) ? ParseLibraryFolders(vdfPath) : [];
        libraryPaths.Insert(0, steamPath);

        foreach (var lib in libraryPaths)
        {
            var gamePath = Path.Combine(lib, "steamapps", "common", "Derail Valley");
            if (ValidateGamePath(gamePath)) return gamePath;
        }
        return null;
    }

    private List<string> ParseLibraryFolders(string vdfPath)
    {
        var paths = new List<string>();
        try
        {
            var content = File.ReadAllText(vdfPath);
            // Match "path" entries in the VDF (supports both old and new format)
            foreach (Match m in Regex.Matches(content, @"""path""\s+""([^""]+)"""))
            {
                var path = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(path)) paths.Add(path);
            }
        }
        catch (Exception ex)
        {
            // Corrupt VDF silently skipping all libraries would hide real paths (H13)
            _logger.LogWarning(ex, "Failed to parse {Path}", vdfPath);
        }
        return paths;
    }

    public bool ValidateGamePath(string path) =>
        Directory.Exists(path) && Directory.Exists(Path.Combine(path, "DerailValley_Data"));

    public void Dispose() => _pollingTimer.Dispose();
}
