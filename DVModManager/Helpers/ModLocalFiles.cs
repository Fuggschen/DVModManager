namespace DVModManager.Helpers;

/// <summary>
/// Files in a mod folder that belong to this install rather than to the mod: they never travel
/// in a modpack's <c>mods/</c> folder, so an import cannot replace the receiver's own copies.
/// </summary>
public static class ModLocalFiles
{
    /// <summary>The file UMM keeps a mod's settings in, next to its Info.json.</summary>
    public const string SettingsFileName = "Settings.xml";
    public const string SettingsBackupPrefix = SettingsFileName + ".bak-";
    public const string CompanionModId = "DVModProfiles";

    /// <summary>
    /// True for a mod's root Settings.xml and its import backups, and for the DVModProfiles
    /// settings snapshots and save associations. <paramref name="relativePath"/> uses '/'.
    /// </summary>
    public static bool IsLocal(string modId, string relativePath)
    {
        if (relativePath.Equals(SettingsFileName, StringComparison.OrdinalIgnoreCase)
            || relativePath.StartsWith(SettingsBackupPrefix, StringComparison.OrdinalIgnoreCase))
            return true;

        return modId.Equals(CompanionModId, StringComparison.OrdinalIgnoreCase)
               && (relativePath.StartsWith("profiles/", StringComparison.OrdinalIgnoreCase)
                   || relativePath.Equals("associations.json", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Deletes the files <see cref="IsLocal"/> matches from an extracted mod folder.</summary>
    public static void DeleteFrom(string modFolder, string modId)
    {
        foreach (var file in Directory.EnumerateFiles(modFolder, "*", SearchOption.AllDirectories).ToList())
        {
            var relative = Path.GetRelativePath(modFolder, file).Replace('\\', '/');
            if (IsLocal(modId, relative)) File.Delete(file);
        }
    }
}
