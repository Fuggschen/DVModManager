using DVModManager.Models;

namespace DVModManager.Services;

public interface IMultiplayerServerService
{
    /// <summary>
    /// The lobby server the Multiplayer mod is set to use, read from its
    /// Settings.xml in the game folder; the mod's default when that is missing.
    /// </summary>
    string ResolveLobbyAddress(string? gamePath);

    /// <summary>
    /// Lists the servers registered with the lobby server. Entries that cannot be
    /// read are left out.
    /// </summary>
    /// <exception cref="LobbyUnavailableException">The lobby server could not be reached or sent no list.</exception>
    Task<IReadOnlyList<MultiplayerServer>> GetServersAsync(string? gamePath, CancellationToken ct = default);
}

/// <summary>The lobby server could not be reached, answered with an error, or sent something that is not a server list.</summary>
public sealed class LobbyUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
