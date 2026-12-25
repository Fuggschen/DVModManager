using DVModManager.Models;

namespace DVModManager.Services;

public interface IProfileService
{
    Task<IReadOnlyList<ModProfile>> GetProfilesAsync(string profilesPath);
    Task<ModProfile?> GetProfileAsync(string name, string profilesPath);
    /// <summary>
    /// The mod versions the saved profiles pin, or null when a profile can't be read and the
    /// list would be incomplete.
    /// </summary>
    Task<IReadOnlyList<ProfileModEntry>?> GetPinnedVersionsAsync(string profilesPath);
    Task SaveProfileAsync(ModProfile profile, string profilesPath);
    Task DeleteProfileAsync(string name, string profilesPath);
    /// <summary>
    /// Moves the profile <paramref name="oldName"/> to the file of <paramref name="newName"/> and
    /// sets the name stored in it. Throws <see cref="IOException"/> when a profile file of that
    /// name exists, ignoring case, so a change in letter case only is refused as well. Mods and
    /// creation time stay as they were.
    /// </summary>
    Task RenameProfileAsync(string oldName, string newName, string profilesPath);
    /// <summary>
    /// Moves the mod settings DVModProfiles stored for <paramref name="oldName"/> in its local
    /// storage to <paramref name="newName"/> and sets the name inside it. A snapshot in Steam Cloud
    /// is out of reach and stays as it is. Returns false when there is no local snapshot to move
    /// or one is already stored under <paramref name="newName"/>.
    /// </summary>
    bool RenameCompanionSnapshot(string gamePath, string oldName, string newName);
    Task<string> ExportProfileAsync(ModProfile profile, string destinationFilePath);
    Task<ModProfile> ImportProfileAsync(string sourceFilePath);
    /// <summary>
    /// Writes <c>profile.json</c>, the mod folders under <c>mods/</c> when <paramref name="includeMods"/>,
    /// and each mod's Settings.xml under <c>config/&lt;ModId&gt;/</c> when <paramref name="includeSettings"/>.
    /// Settings come from the DVModProfiles snapshot of this profile where it has one, else from the
    /// mod folder. Files <see cref="Helpers.ModLocalFiles.IsLocal"/> matches are never written under <c>mods/</c>.
    /// With <paramref name="bundledModIds"/> set, only those mods go under <c>mods/</c>; profile.json still lists every mod.
    /// </summary>
    Task<string> ExportProfileAsZipAsync(ModProfile profile, string gamePath, string zipPath,
        bool includeMods = true, bool includeSettings = false, IReadOnlySet<string>? bundledModIds = null);
    /// <summary>Each profile mod once, with whether its files can go into a modpack.</summary>
    IReadOnlyList<ZipExportCandidate> GetZipExportCandidates(ModProfile profile, string gamePath);
    /// <summary>The folders under <c>mods/</c> of an extracted modpack whose mod the profile lists.</summary>
    IReadOnlyList<string> ListBundledModFolders(string extractedPackDir, ModProfile profile);
    /// <summary>
    /// Returns the profile of a modpack written by <see cref="ExportProfileAsZipAsync"/>, or null
    /// when the file is not such a modpack (a plain mod archive, a corrupt zip, any other file).
    /// </summary>
    ModProfile? ReadModpackProfile(string zipPath);
    /// <summary>True when the modpack bundles mod files under <c>mods/</c>.</summary>
    bool ModpackBundlesMods(string zipPath);
    /// <summary>
    /// Reads the Settings.xml files of a modpack, keyed by the mod id as <paramref name="profile"/>
    /// spells it. <c>config/&lt;ModId&gt;/</c> wins over <c>mods/&lt;ModId&gt;/</c>, which older packs used.
    /// Ids that are unsafe as folder names or not listed in the profile are dropped.
    /// </summary>
    IReadOnlyDictionary<string, byte[]> ReadModpackSettings(string zipPath, ModProfile profile);
    /// <summary>Returns the ids in <paramref name="modIds"/> whose installed mod folder already has a Settings.xml.</summary>
    IReadOnlyList<string> FindExistingSettings(IEnumerable<string> modIds, IReadOnlyDictionary<string, string> modFolders);
    /// <summary>
    /// Writes each Settings.xml into the folder <paramref name="modFolders"/> maps its id to. An existing
    /// file is only replaced for ids in <paramref name="overwrite"/>, after a copy is kept as
    /// <c>Settings.xml.bak-&lt;yyyyMMdd-HHmmss&gt;</c> next to it.
    /// </summary>
    ModSettingsWriteResult WriteModSettings(IReadOnlyDictionary<string, byte[]> settings,
        IReadOnlyDictionary<string, string> modFolders, IReadOnlySet<string> overwrite);
    /// <summary>True when a profile with this name is stored, compared by its sanitized file name.</summary>
    Task<bool> ProfileExistsAsync(string name, string profilesPath);
    /// <summary>Returns a profile name that doesn't collide with existing files, appending (2), (3) etc. as needed.</summary>
    Task<string> GetUniqueProfileNameAsync(string name, string profilesPath);
    /// <summary>
    /// A profile named <paramref name="name"/> that lists every installed mod, active when the save
    /// had it loaded. Placeholders and folders without Info.json are left out. Ids match case-insensitively.
    /// </summary>
    SaveGameProfile BuildProfileFromSave(string name, IReadOnlyList<ModInfo> installedMods,
        IReadOnlyList<SaveGameMod> savedMods);
    /// <summary>
    /// A profile named <paramref name="name"/> that lets the user join <paramref name="server"/>:
    /// every required mod active at the server's version, the Multiplayer mod at the server's
    /// version when the list leaves it out, and the user's active client-only and host-only mods.
    /// Applying it turns every other mod off, as the Multiplayer mod requires. Download sources
    /// come from the installed copy, a placeholder, <paramref name="savedProfiles"/>, then the server's link.
    /// <paramref name="multiplayerList"/> is the installed Multiplayer mod's own compatibility list;
    /// without it only Info.json values count, and the statuses carry no compatibility.
    /// </summary>
    ServerProfile BuildServerProfile(string name, MultiplayerServer server,
        IReadOnlyList<ModInfo> installedMods, IReadOnlyList<ModProfile> savedProfiles,
        IReadOnlyDictionary<string, MultiplayerCompatibility>? multiplayerList);
    ProfileDiff ComputeDiff(ModProfile profile, IReadOnlyList<ModInfo> currentMods);
    /// <summary>Groups <paramref name="diff"/> into what the apply overview shows, plus profile mods that cannot be downloaded.</summary>
    ProfileApplyOverview BuildApplyOverview(ModProfile profile, ProfileDiff diff, IReadOnlyList<ModInfo> currentMods);
}

/// <param name="HasDownloadSource">The profile has a RepositoryUrl, so the importer can download the mod itself.</param>
/// <param name="IsBundleable">The mod's files are installed here, so they can go into the ZIP.</param>
public record ZipExportCandidate(
    string ModId,
    string DisplayName,
    string? Version,
    bool HasDownloadSource,
    bool IsActive,
    bool IsBundleable)
{
    /// <summary>Bundled unless the importer can fetch it: a Nexus or homepage link needs a manual download.</summary>
    public bool SelectedByDefault => IsBundleable && !HasDownloadSource;
}

/// <param name="NotInstalled">Mods the save had loaded that are not installed, so the profile leaves them out.</param>
public record SaveGameProfile(ModProfile Profile, IReadOnlyList<SaveGameMod> NotInstalled);

public record ProfileDiff(
    IReadOnlyList<string> ToActivate,
    IReadOnlyList<string> ToDeactivate,
    IReadOnlyList<(string ModId, string FromVersion, string ToVersion)> ToRollback,
    IReadOnlyList<ProfileModEntry> ToDownload,
    IReadOnlyList<ProfileModEntry> ToRedownload);

/// <param name="Written">Ids whose Settings.xml was written, including replaced ones.</param>
/// <param name="Kept">Ids whose existing Settings.xml was left alone.</param>
/// <param name="NotInstalled">Ids without an installed mod folder to write into.</param>
/// <param name="Failed">Ids whose file could not be written.</param>
public record ModSettingsWriteResult(
    IReadOnlyList<string> Written,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> NotInstalled,
    IReadOnlyList<string> Failed);
