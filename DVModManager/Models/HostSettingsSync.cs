namespace DVModManager.Models;

/// <summary>
/// What DVModProfiles does with a multiplayer host's mod settings when joining its server.
/// The names are written into DVModProfiles' Settings.xml, so they match its HostProfileChoice.
/// </summary>
public enum HostSettingsSync
{
    Never,

    /// <summary>Copy the host's settings on the next join, then keep using that copy.</summary>
    Once,

    Always
}
