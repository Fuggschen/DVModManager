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
}
