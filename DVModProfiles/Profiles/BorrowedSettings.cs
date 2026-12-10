using Newtonsoft.Json;
using UnityEngine.SceneManagement;

namespace DVModProfiles.Profiles;

// Plays with someone else's mod settings for a while, then puts the player's own back.
//
// Applying settings rewrites every mod's Settings.xml, so the player's own are kept on disk until
// they're restored: if the game exits without the restore happening, the next launch does it.
//
// Some mods sync their own settings with a multiplayer host, and put the player's back when they
// leave. This stays out of their way: the player's own settings are taken as the session starts,
// before any such mod could have swapped in the host's, and they go back once the main menu has
// loaded, after those mods have put themselves back and while no world is being torn down.
public static class BorrowedSettings
{
    // About this install's Settings.xml files, so it stays on this machine and is never synced
    private const string RESTORE_FILE = "multiplayer-restore.json";

    private const string OWN_NAME = "your own mod settings";

    // The player's own settings while someone else's are in use
    private static ProfileSettings? own;

    // The player's own settings as the current session started
    private static ProfileSettings? ownAtStart;

    public static void BeginSession()
    {
        // Back in the menu to start another, so a restore still waiting on it is due now
        Restore();
        ownAtStart = SettingsStore.Snapshot(OWN_NAME);
    }

    public static void EndSession()
    {
        ownAtStart = null;
        if (own == null)
        {
            return;
        }

        if (IsMainMenu(SceneManager.GetActiveScene()))
        {
            Restore();
            return;
        }

        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (IsMainMenu(scene))
        {
            Restore();
        }
    }

    private static bool IsMainMenu(Scene scene) =>
        scene.name?.StartsWith("mainmenu", StringComparison.OrdinalIgnoreCase) == true;

    public static void Use(ProfileSettings borrowed)
    {
        if (own == null)
        {
            ProfileSettings snapshot = ownAtStart ?? SettingsStore.Snapshot(OWN_NAME);
            try
            {
                File.WriteAllText(RestorePath, JsonConvert.SerializeObject(snapshot, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Main.Logger.LogException($"Couldn't keep a copy of your own mod settings, so '{borrowed.Name}' " +
                                         "wasn't applied", ex);
                return;
            }

            own = snapshot;
        }

        SettingsApplier.Apply(borrowed);
    }

    private static void Restore()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (own == null)
        {
            return;
        }

        ProfileSettings settings = own;
        own = null;

        try
        {
            SettingsApplier.Apply(settings);
            File.Delete(RestorePath);
        }
        catch (Exception ex)
        {
            Main.Logger.LogException("Failed to put your own mod settings back", ex);
        }
    }

    // Puts the player's own settings back if the game exited while it had borrowed someone else's
    public static void RecoverAfterExit()
    {
        try
        {
            if (!File.Exists(RestorePath))
            {
                return;
            }

            Main.Logger.Log("The game exited while playing with a multiplayer host's mod settings; putting yours back");
            own = JsonConvert.DeserializeObject<ProfileSettings>(File.ReadAllText(RestorePath));
            if (own == null)
            {
                File.Delete(RestorePath);
                return;
            }

            Restore();
        }
        catch (Exception ex)
        {
            Main.Logger.LogException("Failed to put your own mod settings back after the game exited mid-game", ex);
        }
    }

    private static string RestorePath => Path.Combine(Main.ModEntry.Path, RESTORE_FILE);
}
