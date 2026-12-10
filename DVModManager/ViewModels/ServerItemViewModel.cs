using DVModManager.Models;
using DVModManager.Services;

namespace DVModManager.ViewModels;

/// <summary>One row of the server list.</summary>
public class ServerItemViewModel
{
    public MultiplayerServer Server { get; }

    /// <summary>Required mods that are not installed at the server's version.</summary>
    public int NotReadyCount { get; }

    public string Name => Server.Name;
    public bool HasPassword => Server.HasPassword;
    public string Players { get; }
    public string Mode { get; }
    public string Difficulty { get; }
    public string NotReadyText { get; }
    public string Versions { get; }
    public string TimePassed { get; }
    public string Details => Server.Details;
    public bool HasDetails => !string.IsNullOrWhiteSpace(Server.Details);
    public bool HasNotReady => NotReadyCount > 0;

    public ServerItemViewModel(MultiplayerServer server, int notReadyCount, ILocalizationService loc)
    {
        Server = server;
        NotReadyCount = notReadyCount;
        Players = loc.GetString("server.players", server.CurrentPlayers, server.MaxPlayers);
        Mode = ModeText(server.GameMode, loc);
        Difficulty = DifficultyText(server.Difficulty, loc);
        NotReadyText = notReadyCount > 0 ? loc.GetString("server.not_ready_count", notReadyCount) : "";
        Versions = loc.GetString("server.versions",
            string.IsNullOrEmpty(server.GameVersion) ? "?" : server.GameVersion,
            string.IsNullOrEmpty(server.MultiplayerVersion) ? "?" : server.MultiplayerVersion);
        TimePassed = string.IsNullOrEmpty(server.TimePassed) ? "" : loc.GetString("server.time_passed", server.TimePassed);
    }

    public static string ModeText(int mode, ILocalizationService loc) => mode switch
    {
        0 => loc.GetString("server.mode.career"),
        1 => loc.GetString("server.mode.sandbox"),
        2 => loc.GetString("server.mode.scenario"),
        _ => loc.GetString("server.unknown")
    };

    public static string DifficultyText(int difficulty, ILocalizationService loc) => difficulty switch
    {
        0 => loc.GetString("server.difficulty.standard"),
        1 => loc.GetString("server.difficulty.comfort"),
        2 => loc.GetString("server.difficulty.realistic"),
        3 => loc.GetString("server.difficulty.custom"),
        _ => loc.GetString("server.unknown")
    };
}
