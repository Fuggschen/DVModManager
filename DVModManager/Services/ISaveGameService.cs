namespace DVModManager.Services;

public interface ISaveGameService
{
    /// <summary>
    /// The game's save folders (<c>.../Altfuture/Derail Valley/Users</c>) that exist: the Windows one
    /// and the Proton prefix next to the Steam library of <paramref name="gamePath"/>.
    /// </summary>
    IReadOnlyList<string> GetSaveRoots(string? gamePath);

    /// <summary>Sessions that have at least one save, the session with the newest save first.</summary>
    Task<IReadOnlyList<SaveSession>> ListSessionsAsync(IReadOnlyList<string> saveRoots);

    /// <summary>
    /// The mods the game had loaded when it wrote the save. Throws <see cref="SaveGameFormatException"/>
    /// when the file cannot be decoded.
    /// </summary>
    Task<IReadOnlyList<SaveGameMod>> ReadLoadedModsAsync(string savePath);
}

/// <param name="UserFolder">The game's user folder name without its number prefix, e.g. "Player".</param>
/// <param name="GameMode">"Career" or "FreeRoam" as the game writes it.</param>
/// <param name="Saves">Newest first.</param>
public record SaveSession(string UserFolder, string Name, string GameMode, IReadOnlyList<SaveGameInfo> Saves);

/// <param name="Type">"Auto" or "Manual" as the game writes it, empty when the save's metadata is unreadable.</param>
public record SaveGameInfo(string FilePath, DateTimeOffset Timestamp, string Type, string Name);

/// <param name="Id">The mod's Info.json Id.</param>
public record SaveGameMod(string Id, string Version);

public class SaveGameFormatException : Exception
{
    public SaveGameFormatException(string message, Exception? inner = null) : base(message, inner) { }
}
