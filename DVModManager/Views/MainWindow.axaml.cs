using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DVModManager.ViewModels;

namespace DVModManager.Views;

public partial class MainWindow : Window
{
    private readonly HashSet<string> _externalDropExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip"
    };

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
                await vm.InitializeAsync();
        };
    }

    private bool IsExternalFileDrag(DragEventArgs e)
    {
        if (!e.DataTransfer.Formats.Contains(DataFormat.File))
            return false;
        var files = e.DataTransfer.TryGetFiles();
        if (files == null) return false;
        foreach (var file in files)
        {
            var ext = Path.GetExtension(file.Name);
            if (_externalDropExtensions.Contains(ext))
                return true;
        }
        return false;
    }

    /// <summary>The panel under the cursor and the saved group a drop there installs into.</summary>
    private (ModListView? Panel, string? GroupId) FindDropTarget(DragEventArgs e)
    {
        if (this.InputHitTest(e.GetPosition(this)) is not Visual hit) return (null, null);
        var panel = hit.FindAncestorOfType<ModListView>(includeSelf: true);
        if (panel == null) return (null, null);
        var item = hit.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        return (panel, MainWindowViewModel.DropGroupIdFor(item?.DataContext));
    }

    private void ShowDropHint(DragEventArgs e)
    {
        var (target, groupId) = FindDropTarget(e);
        var vm = DataContext as MainWindowViewModel;
        var groupHint = groupId == null ? null : vm?.DropGroupHint(groupId);
        if (groupHint == null) groupId = null;

        foreach (var panel in this.GetVisualDescendants().OfType<ModListView>())
            panel.ShowDropHint(panel == target, panel == target ? groupHint : null);
        vm?.HighlightDropGroup(groupId, target?.Panel);
    }

    private void HideDropHint()
    {
        foreach (var panel in this.GetVisualDescendants().OfType<ModListView>())
            panel.ShowDropHint(false, null);
        (DataContext as MainWindowViewModel)?.HighlightDropGroup(null, null);
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (!IsExternalFileDrag(e)) return;
        ShowDropHint(e);
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => HideDropHint();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!IsExternalFileDrag(e)) return;
        ShowDropHint(e);
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        HideDropHint();

        var files = e.DataTransfer.TryGetFiles();
        if (files == null) return;

        var archivePaths = new List<string>();
        foreach (var file in files)
        {
            var ext = Path.GetExtension(file.Name);
            if (_externalDropExtensions.Contains(ext))
                archivePaths.Add(file.Path.LocalPath);
        }

        if (archivePaths.Count == 0) return;

        var (targetPanel, groupId) = FindDropTarget(e);
        bool activate = targetPanel != null &&
            string.Equals(targetPanel.Panel, "active", StringComparison.OrdinalIgnoreCase);

        if (DataContext is MainWindowViewModel vm)
            await vm.InstallDroppedArchivesAsync(archivePaths, activate, groupId);

        e.Handled = true;
    }

    private void OnUpdateLabelPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            _ = vm.OpenManagerUpdateAsync();
    }
}
