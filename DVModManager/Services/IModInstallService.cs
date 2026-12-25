using DVModManager.Models;

namespace DVModManager.Services;

public interface IModInstallService
{
    Task<bool> ActivateModAsync(ModInfo mod, string gamePath, CancellationToken ct = default);
    Task<bool> DeactivateModAsync(ModInfo mod, string gamePath, CancellationToken ct = default);
    /// <summary>
    /// Installs every mod in the archive (root or one folder deep). When it holds more than one,
    /// <paramref name="confirmMultiple"/> is asked first; false installs nothing. Empty on failure.
    /// </summary>
    Task<IReadOnlyList<ModInfo>> InstallFromArchiveAsync(string archivePath, string gamePath, string storagePath, bool activate = true, Func<IReadOnlyList<ModInfo>, Task<bool>>? confirmMultiple = null, CancellationToken ct = default);
    Task<ModInfo?> InstallFromFolderAsync(string modFolderPath, string gamePath, string storagePath, bool activate = false, CancellationToken ct = default);
    Task<bool> UninstallModAsync(ModInfo mod, string gamePath, string storagePath, bool hardDelete = false, CancellationToken ct = default);
    Task<bool> RollbackToVersionAsync(string modId, string version, string gamePath, string storagePath, CancellationToken ct = default);
    /// <summary>
    /// Updates <paramref name="mod"/> from its release zip. Other mods bundled in the zip are
    /// installed too, unless <paramref name="confirmExtraMods"/> returns false.
    /// With <paramref name="requiredVersion"/> set, a zip whose Info.json reports another version
    /// is rejected before anything on disk changes.
    /// </summary>
    Task<bool> UpdateModAsync(ModInfo mod, ModUpdateInfo update, string gamePath, string storagePath, IProgress<double>? progress = null, Func<IReadOnlyList<ModInfo>, Task<bool>>? confirmExtraMods = null, string? requiredVersion = null, CancellationToken ct = default);
    /// <summary>
    /// Downloads and installs a release zip, inactive. With <paramref name="expectedModId"/> and
    /// <paramref name="requiredVersion"/> set, installs nothing unless the zip holds that mod in that version.
    /// </summary>
    Task<IReadOnlyList<ModInfo>> DownloadAndInstallFromUrlAsync(string downloadUrl, string gamePath, string storagePath, IProgress<double>? progress = null, string? expectedModId = null, string? requiredVersion = null, CancellationToken ct = default);
    /// <summary>
    /// Gives folders that older versions named <c>{name}.conflict-{stamp}</c> their mod's plain Id,
    /// or moves them to the conflicts backup when another folder holds that Id. False when skipped
    /// because another operation is running.
    /// </summary>
    Task<bool> RepairLegacyConflictFoldersAsync(string gamePath);
    /// <summary>
    /// Deletes mod archives that earlier versions or interrupted downloads left in the downloads
    /// folder, and cached versions that hold only a placeholder. The UMM and Mono caches and
    /// unknown files stay.
    /// </summary>
    Task CleanUpLeftoversAsync(string storagePath, CancellationToken ct = default);
    /// <summary>
    /// The cached versions to delete so those not in <paramref name="pinned"/> fit into
    /// <paramref name="maxSizeBytes"/>. Deletes nothing.
    /// </summary>
    Task<VersionCacheOverflow> FindVersionCacheOverflowAsync(string storagePath, long maxSizeBytes, IReadOnlyList<ProfileModEntry> pinned);
    /// <summary>Deletes the given cached versions. Returns the ones that were deleted.</summary>
    Task<IReadOnlyList<ModVersion>> DeleteCachedVersionsAsync(string storagePath, IReadOnlyList<ModVersion> versions);
}
