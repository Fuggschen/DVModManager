namespace DVModManager.Models;

/// <summary>Where a server's mod stands before the server's profile is applied.</summary>
public enum ServerModState
{
    /// <summary>Installed at the server's version, or the server asks for no version.</summary>
    Ready,

    /// <summary>Installed at another version; applying switches to the server's.</summary>
    OtherVersion,

    /// <summary>Not installed; applying downloads it from GitHub.</summary>
    Download,

    /// <summary>
    /// Not installed and not on GitHub; applying leaves a placeholder. The profile
    /// keeps a Nexus or web page when one is known, for the user to download it.
    /// </summary>
    NoAutoDownload,

    /// <summary>Not required by the server; one of the user's client-only or host-only mods that stays on.</summary>
    Kept
}

/// <param name="RequiredVersion">The server's version, or null when it sent none.</param>
/// <param name="InstalledVersion">The installed copy's version, or null when it is not installed.</param>
/// <param name="Compatibility">How the Multiplayer mod treats it, from the installed copy when there is one.</param>
public record ServerModStatus(string ModId, string DisplayName, string? RequiredVersion,
    string? InstalledVersion, ServerModState State,
    MultiplayerCompatibility Compatibility = MultiplayerCompatibility.Undefined);

/// <param name="Profile">Every mod the server requires, active and pinned, plus the user's active client-side mods.</param>
/// <param name="Mods">The server's required mods in the server's order, then the user's mods that stay on.</param>
public record ServerProfile(ModProfile Profile, IReadOnlyList<ServerModStatus> Mods);
