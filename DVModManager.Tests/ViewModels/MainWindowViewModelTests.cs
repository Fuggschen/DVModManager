using DVModManager.Models;
using DVModManager.ViewModels;
using Xunit;

namespace DVModManager.Tests.ViewModels;

public class MainWindowViewModelTests
{
    private static readonly string[] Listed = ["Freight", "Racing"];

    [Fact]
    public void SelectedAfterRefresh_KeepsTheCurrentProfileWhileItIsListed()
    {
        Assert.Equal("Racing", MainWindowViewModel.SelectedAfterRefresh(Listed, "Racing", "Freight"));
    }

    [Fact]
    public void SelectedAfterRefresh_FallsBackToTheActiveProfileWhenTheCurrentOneIsGone()
    {
        Assert.Equal("Freight", MainWindowViewModel.SelectedAfterRefresh(Listed, "Deleted", "Freight"));
    }

    [Fact]
    public void SelectedAfterRefresh_LeavesTheSelectionBlankForAnActiveProfileWithoutFile()
    {
        // Fresh settings name "Default" as the active profile before any profile is saved.
        Assert.Equal("", MainWindowViewModel.SelectedAfterRefresh(Listed, "Default", "Default"));
        Assert.Equal("", MainWindowViewModel.SelectedAfterRefresh([], "Default", "Default"));
    }

    [Fact]
    public void SelectedAfterRefresh_LeavesTheSelectionBlankWithoutActiveProfile()
    {
        Assert.Equal("", MainWindowViewModel.SelectedAfterRefresh(Listed, "", ""));
    }

    [Theory]
    [InlineData(MultiplayerCompatibility.Client, true, false)]
    [InlineData(MultiplayerCompatibility.Host, false, true)]
    [InlineData(MultiplayerCompatibility.All, false, false)]
    [InlineData(null, false, false)]
    public void ModRow_MarksClientAndHostMods(MultiplayerCompatibility? side, bool client, bool host)
    {
        using var mod = new ModItemViewModel(new ModInfo { Id = "SomeMod" }) { MultiplayerSide = side };

        Assert.Equal(client, mod.IsClientOnly);
        Assert.Equal(host, mod.IsHostOnly);
    }

    private static ModGroupHeaderViewModel Header(string groupId) =>
        new(groupId, "Group", 0, false, "available",
            onRename: (_, _) => Task.CompletedTask,
            onDelete: _ => Task.CompletedTask,
            onToggle: (_, _, _) => Task.CompletedTask);

    [Fact]
    public void DropGroupIdFor_UsesTheGroupOfAHeaderOrAGroupedMod()
    {
        using var header = Header("g1");
        using var mod = new ModItemViewModel(new ModInfo { Id = "a" }) { GroupId = "g1" };

        Assert.Equal("g1", MainWindowViewModel.DropGroupIdFor(header));
        Assert.Equal("g1", MainWindowViewModel.DropGroupIdFor(mod));
    }

    [Fact]
    public void DropGroupIdFor_IsNullForUngroupedModsEmptySpaceAndTheUpdatesSection()
    {
        using var ungrouped = new ModItemViewModel(new ModInfo { Id = "a" });
        using var updatesHeader = Header(ModGroupHeaderViewModel.UpdatesSectionId);
        using var updatesMod = new ModItemViewModel(new ModInfo { Id = "b" }) { GroupId = ModGroupHeaderViewModel.UpdatesSectionId };

        Assert.Null(MainWindowViewModel.DropGroupIdFor(ungrouped));
        Assert.Null(MainWindowViewModel.DropGroupIdFor(null));
        Assert.Null(MainWindowViewModel.DropGroupIdFor(updatesHeader));
        Assert.Null(MainWindowViewModel.DropGroupIdFor(updatesMod));
    }
}
