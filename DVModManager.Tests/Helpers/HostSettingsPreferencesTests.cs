using System.Xml.Serialization;
using DVModManager.Helpers;
using DVModManager.Models;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class HostSettingsPreferencesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dvmm-hostprefs-" + Guid.NewGuid().ToString("N"));

    public HostSettingsPreferencesTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string SettingsPath => Path.Combine(_folder, "Settings.xml");

    // How UMM saves DVModProfiles' settings: XmlSerializer over its Settings class
    public class ModSettings
    {
        public bool useSteamCloud = true;
        public bool shareWithMultiplayerClients = true;
        public List<string> notSharedWithMultiplayerClients = [];
        public List<ModPreference> hostProfilePreferences = [];
    }

    [XmlType("HostProfilePreference")]
    public class ModPreference
    {
        public string Server = "";
        public string Label = "";
        public ModChoice Choice = ModChoice.Ask;
    }

    public enum ModChoice { Ask, Always, Once, Never }

    [XmlRoot("Settings")]
    public class SettingsRoot : ModSettings;

    private static readonly XmlSerializer Serializer = new(typeof(SettingsRoot));

    private void SaveAsTheMod(SettingsRoot settings)
    {
        using var stream = File.Create(SettingsPath);
        Serializer.Serialize(stream, settings);
    }

    private SettingsRoot LoadAsTheMod()
    {
        using var stream = File.OpenRead(SettingsPath);
        return (SettingsRoot)Serializer.Deserialize(stream)!;
    }

    [Fact]
    public void Write_WithoutASettingsFile_CreatesOneTheModCanRead()
    {
        HostSettingsPreferences.Write(_folder, "ALFA-X", "ALFA-X", HostSettingsSync.Once);

        var pref = Assert.Single(LoadAsTheMod().hostProfilePreferences);
        Assert.Equal("ALFA-X", pref.Server);
        Assert.Equal("ALFA-X", pref.Label);
        Assert.Equal(ModChoice.Once, pref.Choice);
    }

    [Fact]
    public void Write_ChangesTheServersEntry_AndKeepsEverythingElse()
    {
        SaveAsTheMod(new SettingsRoot
        {
            useSteamCloud = false,
            notSharedWithMultiplayerClients = ["SkinManager"],
            hostProfilePreferences =
            [
                new ModPreference { Server = "ALFA-X", Label = "ALFA-X", Choice = ModChoice.Never },
                new ModPreference { Server = "steam:123", Label = "Kim's game", Choice = ModChoice.Always },
            ],
        });

        HostSettingsPreferences.Write(_folder, "ALFA-X", "ALFA-X", HostSettingsSync.Always);

        var settings = LoadAsTheMod();
        Assert.False(settings.useSteamCloud);
        Assert.Equal(["SkinManager"], settings.notSharedWithMultiplayerClients);
        Assert.Equal(2, settings.hostProfilePreferences.Count);
        Assert.Equal(ModChoice.Always, settings.hostProfilePreferences.Single(p => p.Server == "ALFA-X").Choice);
        Assert.Equal(ModChoice.Always, settings.hostProfilePreferences.Single(p => p.Server == "steam:123").Choice);
    }

    [Fact]
    public void Read_ReturnsTheChoice_AndNullForAskOrAnUnknownServer()
    {
        SaveAsTheMod(new SettingsRoot
        {
            hostProfilePreferences =
            [
                new ModPreference { Server = "ALFA-X", Choice = ModChoice.Once },
                new ModPreference { Server = "Ask me", Choice = ModChoice.Ask },
            ],
        });

        Assert.Equal(HostSettingsSync.Once, HostSettingsPreferences.Read(_folder, "ALFA-X"));
        Assert.Null(HostSettingsPreferences.Read(_folder, "Ask me"));
        Assert.Null(HostSettingsPreferences.Read(_folder, "alfa-x"));
        Assert.Null(HostSettingsPreferences.Read(_folder, "Elsewhere"));
    }

    [Fact]
    public void Read_WithoutASettingsFile_IsNull()
    {
        Assert.Null(HostSettingsPreferences.Read(_folder, "ALFA-X"));
    }

    [Theory]
    [InlineData(ModChoice.Once, HostSettingsSync.Once, true)]
    [InlineData(ModChoice.Always, HostSettingsSync.Once, false)]
    [InlineData(ModChoice.Once, HostSettingsSync.Never, false)]
    public void Write_KeepsTheSyncedCopy_OnlyWhenOnceStaysOnce(ModChoice before, HostSettingsSync after, bool kept)
    {
        SaveAsTheMod(new SettingsRoot
        {
            hostProfilePreferences = [new ModPreference { Server = "A/B", Choice = before }],
        });
        var copy = Path.Combine(_folder, "multiplayer", "A_B.json");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "{}");

        HostSettingsPreferences.Write(_folder, "A/B", "A/B", after);

        Assert.Equal(kept, File.Exists(copy));
    }
}
