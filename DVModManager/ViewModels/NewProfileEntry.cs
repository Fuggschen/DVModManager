namespace DVModManager.ViewModels;

/// <summary>
/// The "New…" item at the end of the profile dropdown. A separate type rather than a
/// label string, so a profile that happens to carry the label's text stays a profile.
/// </summary>
public sealed class NewProfileEntry
{
    public static readonly NewProfileEntry Instance = new();

    private NewProfileEntry() { }
}
