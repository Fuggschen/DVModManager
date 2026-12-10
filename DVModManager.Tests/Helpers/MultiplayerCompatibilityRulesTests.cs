using DVModManager.Helpers;
using DVModManager.Models;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class MultiplayerCompatibilityRulesTests
{
    private static ModInfo Mod(string id, string? compatibility = null) =>
        new() { Id = id, MultiplayerCompatibility = compatibility };

    [Fact]
    public void Classify_NoEntry_IsUndefined_AndMustMatchTheHost()
    {
        var mod = Mod("DoubleTrack");

        Assert.Equal(MultiplayerCompatibility.Undefined, MultiplayerCompatibilityRules.Classify(mod));
        Assert.True(MultiplayerCompatibilityRules.MustMatchHost(mod));
        Assert.False(MultiplayerCompatibilityRules.IsClientSafe(mod));
    }

    [Theory]
    [InlineData("Multiplayer", MultiplayerCompatibility.All)]
    [InlineData("DVCustomCargo", MultiplayerCompatibility.All)]
    [InlineData("BookletOrganizer", MultiplayerCompatibility.Host)]
    [InlineData("RuntimeUnityEditor", MultiplayerCompatibility.Client)]
    [InlineData("dv-improved-job-overview", MultiplayerCompatibility.Client)]
    public void Classify_UsesTheMultiplayerModsBuiltInList(string id, MultiplayerCompatibility expected)
    {
        Assert.Equal(expected, MultiplayerCompatibilityRules.Classify(Mod(id)));
    }

    [Fact]
    public void Classify_InfoJsonValue_WinsOverTheBuiltInList()
    {
        Assert.Equal(MultiplayerCompatibility.All,
            MultiplayerCompatibilityRules.Classify(Mod("RuntimeUnityEditor", "All")));
    }

    [Fact]
    public void Classify_BuiltInIds_CompareCaseSensitively()
    {
        Assert.Equal(MultiplayerCompatibility.Undefined,
            MultiplayerCompatibilityRules.Classify(Mod("runtimeunityeditor")));
    }

    [Theory]
    [InlineData("client")]
    [InlineData("Sometimes")]
    [InlineData("7")]
    [InlineData("")]
    public void Classify_InvalidInfoJsonValue_FallsBackToTheBuiltInList(string value)
    {
        Assert.Equal(MultiplayerCompatibility.Client,
            MultiplayerCompatibilityRules.Classify(Mod("MessageBox", value)));
        Assert.Equal(MultiplayerCompatibility.Undefined,
            MultiplayerCompatibilityRules.Classify(Mod("SomeMod", value)));
    }

    [Theory]
    [InlineData("Undefined", false)]
    [InlineData("All", false)]
    [InlineData("Incompatible", false)]
    [InlineData("Host", true)]
    [InlineData("Client", true)]
    public void IsClientSafe_OnlyForHostAndClientMods(string value, bool expected)
    {
        Assert.Equal(expected, MultiplayerCompatibilityRules.IsClientSafe(Mod("SomeMod", value)));
    }
}
