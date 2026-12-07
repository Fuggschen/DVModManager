using Avalonia.Controls;
using DVModManager.ViewModels;

namespace DVModManager.Views;

public partial class ProfileDialog : Window
{
    public ProfileDialog()
    {
        InitializeComponent();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Closing mid-import would drop the "activate now?" answer, since the main
        // window reads it from this dialog once it closes.
        if (DataContext is ProfileViewModel { IsImporting: true }) e.Cancel = true;
        base.OnClosing(e);
    }
}
