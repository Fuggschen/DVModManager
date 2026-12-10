using DVModManager.Helpers;
using DVModManager.Models;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class MultiplayerCompatibilityRulesTests
{
    private static readonly Dictionary<string, MultiplayerCompatibility> List = new()
    {
        ["Multiplayer"] = MultiplayerCompatibility.All,
        ["RuntimeUnityEditor"] = MultiplayerCompatibility.Client,
        ["BookletOrganizer"] = MultiplayerCompatibility.Host,
        ["MessageBox"] = MultiplayerCompatibility.Client,
    };

    private static ModInfo Mod(string id, string? compatibility = null) =>
        new() { Id = id, MultiplayerCompatibility = compatibility };

    [Fact]
    public void Classify_NoEntry_IsUndefined_AndMustMatchTheHost()
    {
        var mod = Mod("DoubleTrack");

        Assert.Equal(MultiplayerCompatibility.Undefined, MultiplayerCompatibilityRules.Classify(mod, List));
        Assert.True(MultiplayerCompatibilityRules.MustMatchHost(mod, List));
        Assert.False(MultiplayerCompatibilityRules.IsClientSafe(mod, List));
    }

    [Theory]
    [InlineData("Multiplayer", MultiplayerCompatibility.All)]
    [InlineData("BookletOrganizer", MultiplayerCompatibility.Host)]
    [InlineData("RuntimeUnityEditor", MultiplayerCompatibility.Client)]
    public void Classify_UsesTheMultiplayerModsList(string id, MultiplayerCompatibility expected)
    {
        Assert.Equal(expected, MultiplayerCompatibilityRules.Classify(Mod(id), List));
    }

    [Fact]
    public void Classify_WithoutTheList_OnlyUsesInfoJson()
    {
        Assert.Equal(MultiplayerCompatibility.Undefined, MultiplayerCompatibilityRules.Classify(Mod("MessageBox"), null));
        Assert.Equal(MultiplayerCompatibility.Client, MultiplayerCompatibilityRules.Classify(Mod("SomeMod", "Client"), null));
    }

    [Fact]
    public void Classify_InfoJsonValue_WinsOverTheList()
    {
        Assert.Equal(MultiplayerCompatibility.All,
            MultiplayerCompatibilityRules.Classify(Mod("RuntimeUnityEditor", "All"), List));
    }

    [Fact]
    public void Classify_ListIds_CompareCaseSensitively()
    {
        Assert.Equal(MultiplayerCompatibility.Undefined,
            MultiplayerCompatibilityRules.Classify(Mod("runtimeunityeditor"), List));
    }

    [Theory]
    [InlineData("client")]
    [InlineData("Sometimes")]
    [InlineData("7")]
    [InlineData("")]
    public void Classify_InvalidInfoJsonValue_FallsBackToTheList(string value)
    {
        Assert.Equal(MultiplayerCompatibility.Client,
            MultiplayerCompatibilityRules.Classify(Mod("MessageBox", value), List));
        Assert.Equal(MultiplayerCompatibility.Undefined,
            MultiplayerCompatibilityRules.Classify(Mod("SomeMod", value), List));
    }

    [Theory]
    [InlineData("Undefined", false)]
    [InlineData("All", false)]
    [InlineData("Incompatible", false)]
    [InlineData("Host", true)]
    [InlineData("Client", true)]
    public void IsClientSafe_OnlyForHostAndClientMods(string value, bool expected)
    {
        Assert.Equal(expected, MultiplayerCompatibilityRules.IsClientSafe(Mod("SomeMod", value), List));
    }
}
