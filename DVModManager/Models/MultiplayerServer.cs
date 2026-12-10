namespace DVModManager.Models;

/// <summary>A game server registered with the Multiplayer mod's lobby server.</summary>
public sealed record MultiplayerServer
{
    /// <summary>The lobby server's id for this server; changes when the host restarts it.</summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// Server name. DVModProfiles keys its per-server settings by this name,
    /// so two servers with the same name share one entry there.
    /// </summary>
    public string Name { get; init; } = "";

    public bool HasPassword { get; init; }

    /// <summary>0 Career, 1 Sandbox, 2 Scenario.</summary>
    public int GameMode { get; init; }

    /// <summary>0 Standard, 1 Comfort, 2 Realistic, 3 Custom.</summary>
    public int Difficulty { get; init; }

    /// <summary>In-game time since the session started, as the host formats it.</summary>
    public string TimePassed { get; init; } = "";

    public int CurrentPlayers { get; init; }
    public int MaxPlayers { get; init; }

    /// <summary>Mods a client must have, at these exact versions, to join.</summary>
    public IReadOnlyList<ServerMod> RequiredMods { get; init; } = [];

    public string GameVersion { get; init; } = "";
    public string MultiplayerVersion { get; init; } = "";

    /// <summary>Free text the host wrote about the server.</summary>
    public string Details { get; init; } = "";
}

/// <summary>
/// A mod a server requires. <paramref name="Version"/> is null when the host did
/// not send one; <paramref name="Url"/> is null when it has no GitHub or Nexus link.
/// </summary>
public sealed record ServerMod(string Id, string? Version, string? Url);
