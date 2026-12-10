namespace DVModManager.Models;

/// <summary>
/// How the Multiplayer mod treats a mod when a client joins. Same names as the
/// Multiplayer mod's own enum, which mods set as <c>"MultiplayerCompatibility"</c> in Info.json.
/// </summary>
public enum MultiplayerCompatibility
{
    /// <summary>No entry. Treated like <see cref="All"/>: host and client must both run it.</summary>
    Undefined,

    /// <summary>Host and client must both run it, at the same version.</summary>
    All,

    /// <summary>Breaks multiplayer; the mod warns when it is enabled.</summary>
    Incompatible,

    /// <summary>Only matters on the host; a client may run it or not.</summary>
    Host,

    /// <summary>Only matters on the client; never checked against the host.</summary>
    Client
}
