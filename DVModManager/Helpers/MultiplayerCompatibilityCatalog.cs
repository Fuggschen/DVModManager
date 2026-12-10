using DVModManager.Models;

namespace DVModManager.Helpers;

/// <summary>
/// The installed Multiplayer mod's compatibility list, read once per dll version.
/// </summary>
public static class MultiplayerCompatibilityCatalog
{
    private static readonly Lock Gate = new();
    private static string? _cachedKey;
    private static IReadOnlyDictionary<string, MultiplayerCompatibility>? _cachedList;

    /// <summary>
    /// The list of the Multiplayer mod among <paramref name="installedMods"/>, or null when it is
    /// not installed or its dlls can't be read.
    /// </summary>
    public static IReadOnlyDictionary<string, MultiplayerCompatibility>? ForInstalled(IEnumerable<ModInfo> installedMods)
    {
        var multiplayer = installedMods.FirstOrDefault(m => !m.IsPlaceholder && !string.IsNullOrEmpty(m.FolderPath)
            && m.Id.Equals(Services.ProfileService.MultiplayerModId, StringComparison.OrdinalIgnoreCase));
        return multiplayer == null ? null : ForFolder(multiplayer.FolderPath);
    }

    public static IReadOnlyDictionary<string, MultiplayerCompatibility>? ForFolder(string modFolder)
    {
        // An update replaces the dlls, so their write times tell a new version apart
        var key = string.Join("|", modFolder,
            File.GetLastWriteTimeUtc(Path.Combine(modFolder, MultiplayerDllReader.MultiplayerDll)).Ticks,
            File.GetLastWriteTimeUtc(Path.Combine(modFolder, MultiplayerDllReader.ApiDll)).Ticks);
        lock (Gate)
        {
            if (key == _cachedKey) return _cachedList;
        }

        IReadOnlyDictionary<string, MultiplayerCompatibility>? list;
        try
        {
            list = MultiplayerDllReader.Read(modFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException
                                       or InvalidOperationException)
        {
            list = null;
        }

        lock (Gate)
        {
            _cachedKey = key;
            _cachedList = list;
        }
        return list;
    }
}
