using Avalonia.Controls;
using DVModManager.Models;

namespace DVModManager.Services;

public enum ExportOption { Json, Zip, Cancel }

/// <param name="IncludeSettings">Whether each mod's Settings.xml goes into the export.</param>
public record ExportChoice(ExportOption Option, bool IncludeSettings,
    bool IncludeClientMods = true, bool IncludeHostMods = true);

public enum ImportConflictChoice { Overwrite, SaveAsNew, Cancel }

/// <summary>Answer to deactivating mods that other active mods require.</summary>
public enum RequiredByChoice { DeactivateChosen, DeactivateAll, Cancel }

public interface IDialogService
{
    void SetOwner(Window owner);
    Task<string?> PickFolderAsync(string title);
    Task<string?> OpenFileAsync(string title, string filterName, string[] extensions);
    Task<IReadOnlyList<string>> OpenFilesAsync(string title, string filterName, string[] extensions);
    Task<string?> SaveFileAsync(string title, string filterName, string[] extensions, string defaultName);
    Task ShowMessageAsync(string title, string message);
    /// <summary>Shows an error with an "Open log" button next to OK, for failures whose details are in the log.</summary>
    Task ShowErrorAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string confirmLabel, string cancelLabel);
    /// <summary>Shows a list of failed downloads with "Open on Nexus" and "Cancel" buttons. Returns true if the user chose "Open on Nexus".</summary>
    Task<bool> ShowFailedDownloadsAsync(string title, IReadOnlyList<(string ModId, string? HomePageUrl)> failedMods);
    /// <summary>Shows export format choice (JSON, ZIP, or Cancel) and whether to include mod settings.</summary>
    /// <param name="showMultiplayerOptions">Shows the client-only and host-only mod checkboxes.</param>
    Task<ExportChoice> ShowExportOptionsAsync(string title, bool showMultiplayerOptions);
    /// <summary>
    /// Lists installed mods whose settings a modpack would replace, one checkbox each, all unticked.
    /// Returns the ids the user ticked, or null if the import was cancelled.
    /// </summary>
    Task<IReadOnlySet<string>?> ShowSettingsOverwriteAsync(IReadOnlyList<(string ModId, string DisplayName)> mods);
    /// <summary>
    /// Lists the profile's mods for a ZIP export, ticked as <see cref="ZipExportCandidate.SelectedByDefault"/>.
    /// Returns the ids to bundle, or null if the export was cancelled.
    /// </summary>
    Task<IReadOnlySet<string>?> ShowZipModSelectionAsync(IReadOnlyList<ZipExportCandidate> mods);
    /// <summary>
    /// Asks whether to delete the listed cached versions, because the cache is over
    /// <paramref name="maxSizeBytes"/> or, with null, because archiving was turned off.
    /// <paramref name="displayName"/> gives a mod id's name. Returns true to delete them now.
    /// </summary>
    Task<bool> ShowCacheDeletionAsync(VersionCacheOverflow overflow, long? maxSizeBytes, Func<string, string> displayName);
    /// <summary>Asks what to do when an imported profile has the name of an existing one.</summary>
    Task<ImportConflictChoice> ShowImportConflictAsync(string profileName);
    /// <summary>
    /// Warns that the mods to deactivate are required by other active mods. Offers to
    /// deactivate only the chosen mods, to deactivate the listed dependents too, or to cancel.
    /// With <paramref name="inGame"/> the buttons speak of disabling in-game instead.
    /// </summary>
    Task<RequiredByChoice> ShowRequiredByWarningAsync(string message, bool inGame = false);
    /// <summary>
    /// Asks for the name of a new profile, prefilled with <paramref name="initialName"/>.
    /// <paramref name="title"/> and <paramref name="message"/> replace the new-profile texts.
    /// Returns the trimmed name, or null if the user cancelled.
    /// </summary>
    Task<string?> ShowNewProfileNameAsync(string initialName, string? title = null, string? message = null);
    /// <summary>
    /// Lets the user pick one save: a session list (in the given order) and the session's saves.
    /// Returns null if the user cancelled.
    /// </summary>
    Task<(SaveSession Session, SaveGameInfo Save)?> ShowSaveGamePickerAsync(IReadOnlyList<SaveSession> sessions);
    /// <summary>
    /// Shows what applying a profile will change. Returns the ids of version switches the
    /// user unticked, or null if the apply was cancelled.
    /// </summary>
    Task<IReadOnlySet<string>?> ShowProfileApplyOverviewAsync(string profileName, ProfileApplyOverview overview);
}
