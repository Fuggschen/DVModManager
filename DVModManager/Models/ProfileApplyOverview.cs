namespace DVModManager.Models;

/// <summary>A mod listed in the apply overview, with the name the user knows it by.</summary>
public sealed record OverviewMod(string ModId, string DisplayName, string? Version);

/// <summary>An installed mod whose version differs from the one the profile pins.</summary>
public sealed record OverviewVersionSwitch(string ModId, string DisplayName, string FromVersion, string ToVersion);

/// <summary>
/// A profile mod that is not installed and has no repository to download from.
/// <paramref name="PageUrl"/> is where the user can get it by hand, if the profile knows one.
/// </summary>
public sealed record OverviewMissing(string ModId, string DisplayName, string? Version, string? PageUrl, bool IsNexusPage, bool HasPlaceholder);

/// <summary>Everything applying a profile would change, grouped the way the overview dialog shows it.</summary>
public sealed class ProfileApplyOverview
{
    public IReadOnlyList<OverviewMod> Activate { get; init; } = [];
    public IReadOnlyList<OverviewMod> Deactivate { get; init; } = [];
    public IReadOnlyList<OverviewMod> Download { get; init; } = [];
    public IReadOnlyList<OverviewVersionSwitch> VersionSwitches { get; init; } = [];
    public IReadOnlyList<OverviewMissing> NotFound { get; init; } = [];

    /// <summary>
    /// True when applying would change something. A missing mod that already has a
    /// placeholder is known to the user, so on its own it does not bring the overview up again.
    /// </summary>
    public bool HasWork =>
        Activate.Count > 0 || Deactivate.Count > 0 || Download.Count > 0
        || VersionSwitches.Count > 0 || NotFound.Any(m => !m.HasPlaceholder);
}
