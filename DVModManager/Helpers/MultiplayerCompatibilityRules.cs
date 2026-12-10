using DVModManager.Models;

namespace DVModManager.Helpers;

/// <summary>
/// Decides, the way the Multiplayer mod does, which local mods a client must
/// share with the host. A join fails when the client and host differ in any mod
/// that <see cref="MustMatchHost"/>; client-only and host-only mods are never compared.
/// </summary>
/// <remarks>
/// Mirrors <c>Multiplayer/API/ModCompatibilityManager.cs</c> in AMacro/dv-multiplayer
/// (branch beta): a valid Info.json value wins over the built-in list, and ids
/// compare case-sensitively. Mods can also register at runtime through the
/// Multiplayer API, which a manager cannot see; those count as <see cref="MultiplayerCompatibility.Undefined"/> here.
/// </remarks>
public static class MultiplayerCompatibilityRules
{
    // The Multiplayer mod's built-in entries, copied from ModCompatibilityManager.Awake.
    private static readonly Dictionary<string, MultiplayerCompatibility> BuiltIn = new(StringComparer.Ordinal)
    {
        ["Multiplayer"] = MultiplayerCompatibility.All,
        ["RuntimeUnityEditor"] = MultiplayerCompatibility.Client,
        ["BookletOrganizer"] = MultiplayerCompatibility.Host,
        ["RemoteDispatch"] = MultiplayerCompatibility.Client,
        ["CommsRadioAPI"] = MultiplayerCompatibility.Client,
        ["DVCustomCargo"] = MultiplayerCompatibility.All,
        ["DVDiscordPresenceMod"] = MultiplayerCompatibility.Client,
        ["DVLangHelper"] = MultiplayerCompatibility.Client,
        ["LightingOverhaul"] = MultiplayerCompatibility.Client,
        ["dv-improved-job-overview"] = MultiplayerCompatibility.Client,
        ["dv_f_spammer"] = MultiplayerCompatibility.Client,
        ["MessageBox"] = MultiplayerCompatibility.Client,
        ["BetterModUI"] = MultiplayerCompatibility.Client
    };

    public static MultiplayerCompatibility Classify(ModInfo mod)
    {
        // Case-sensitive like the Multiplayer mod's Enum.TryParse; numbers that name
        // no value fall through instead of becoming an unknown compatibility.
        if (Enum.TryParse<MultiplayerCompatibility>(mod.MultiplayerCompatibility, ignoreCase: false, out var declared)
            && Enum.IsDefined(declared))
            return declared;

        return BuiltIn.TryGetValue(mod.Id, out var builtIn) ? builtIn : MultiplayerCompatibility.Undefined;
    }

    /// <summary>True when the client must run this mod exactly when the host does.</summary>
    public static bool MustMatchHost(ModInfo mod) =>
        Classify(mod) is MultiplayerCompatibility.Undefined or MultiplayerCompatibility.All or MultiplayerCompatibility.Incompatible;

    /// <summary>True when the mod can stay as it is on a client, whatever the host runs.</summary>
    public static bool IsClientSafe(ModInfo mod) => !MustMatchHost(mod);
}
