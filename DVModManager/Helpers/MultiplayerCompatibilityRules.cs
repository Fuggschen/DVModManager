using DVModManager.Models;

namespace DVModManager.Helpers;

/// <summary>
/// Decides, the way the Multiplayer mod does, which local mods a client must
/// share with the host. A join fails when the client and host differ in any mod
/// that <see cref="MustMatchHost"/>; client-only and host-only mods are never compared.
/// </summary>
/// <remarks>
/// Mirrors <c>Multiplayer/API/ModCompatibilityManager.cs</c> in AMacro/dv-multiplayer
/// (branch beta): a valid Info.json value wins over the Multiplayer mod's own list, and ids
/// compare case-sensitively. That list is read from the installed Multiplayer.dll
/// (<see cref="MultiplayerDllReader"/>); null means it isn't available. Mods can also register
/// at runtime through the Multiplayer API, which a manager cannot see; those count as
/// <see cref="MultiplayerCompatibility.Undefined"/> here.
/// </remarks>
public static class MultiplayerCompatibilityRules
{
    public static MultiplayerCompatibility Classify(ModInfo mod,
        IReadOnlyDictionary<string, MultiplayerCompatibility>? multiplayerList)
    {
        // Case-sensitive like the Multiplayer mod's Enum.TryParse; numbers that name
        // no value fall through instead of becoming an unknown compatibility.
        if (Enum.TryParse<MultiplayerCompatibility>(mod.MultiplayerCompatibility, ignoreCase: false, out var declared)
            && Enum.IsDefined(declared))
            return declared;

        return multiplayerList != null && multiplayerList.TryGetValue(mod.Id, out var listed)
            ? listed
            : MultiplayerCompatibility.Undefined;
    }

    /// <summary>True when the client must run this mod exactly when the host does.</summary>
    public static bool MustMatchHost(ModInfo mod, IReadOnlyDictionary<string, MultiplayerCompatibility>? multiplayerList) =>
        Classify(mod, multiplayerList) is MultiplayerCompatibility.Undefined or MultiplayerCompatibility.All
            or MultiplayerCompatibility.Incompatible;

    /// <summary>
    /// True when the mod can stay on for a client, whatever the host runs. Host-only mods
    /// pass the Multiplayer mod's check too, but they do nothing on a client.
    /// </summary>
    public static bool IsClientSafe(ModInfo mod, IReadOnlyDictionary<string, MultiplayerCompatibility>? multiplayerList) =>
        Classify(mod, multiplayerList) == MultiplayerCompatibility.Client;
}
