using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DVModManager.Helpers;
using DVModManager.Models;

namespace DVModManager.Services;

public class DialogService : IDialogService
{
    private Window? _owner;
    private readonly ILocalizationService _loc;

    public DialogService(ILocalizationService loc)
    {
        _loc = loc;
    }

    public void SetOwner(Window owner) => _owner = owner;

    /// <summary>
    /// The window dialogs should be owned by. Prefers the currently active
    /// window so popups opened from modal children (e.g. the Settings dialog)
    /// stack above their caller instead of hanging off the main window.
    /// With no active window (focus lost after a file picker or a long busy phase) it
    /// takes the newest visible one, so a prompt can't hide behind an open modal child.
    /// </summary>
    private Window? GetDialogOwner()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime
            is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var window in desktop.Windows)
            {
                if (window.IsVisible && window.IsActive)
                    return window;
            }

            // Windows lists open windows in opening order.
            for (var i = desktop.Windows.Count - 1; i >= 0; i--)
            {
                if (desktop.Windows[i].IsVisible)
                    return desktop.Windows[i];
            }
        }
        return _owner;
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (_owner == null) return null;
        var provider = TopLevel.GetTopLevel(_owner)?.StorageProvider;
        if (provider == null) return null;

        var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    public async Task<string?> OpenFileAsync(string title, string filterName, string[] extensions)
    {
        if (_owner == null) return null;
        var provider = TopLevel.GetTopLevel(_owner)?.StorageProvider;
        if (provider == null) return null;

        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName)
                {
                    Patterns = extensions.Select(e => e.StartsWith("*.") ? e : "*." + e.TrimStart('.')).ToList()
                }
            ]
        });

        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    public async Task<IReadOnlyList<string>> OpenFilesAsync(string title, string filterName, string[] extensions)
    {
        if (_owner == null) return [];
        var provider = TopLevel.GetTopLevel(_owner)?.StorageProvider;
        if (provider == null) return [];

        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName)
                {
                    Patterns = extensions.Select(e => e.StartsWith("*.") ? e : "*." + e.TrimStart('.')).ToList()
                }
            ]
        });

        return files.Select(f => f.Path.LocalPath).ToList();
    }

    public async Task<string?> SaveFileAsync(string title, string filterName, string[] extensions, string defaultName)
    {
        if (_owner == null) return null;
        var provider = TopLevel.GetTopLevel(_owner)?.StorageProvider;
        if (provider == null) return null;

        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = defaultName,
            FileTypeChoices =
            [
                new FilePickerFileType(filterName)
                {
                    Patterns = extensions.Select(e => e.StartsWith("*.") ? e : "*." + e.TrimStart('.')).ToList()
                }
            ]
        });

        return file?.Path.LocalPath;
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var owner = GetDialogOwner();
        if (owner == null) return;

        var dialog = new Window
        {
            Title = title,
            Width = 420,
            MaxHeight = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        // The OK button must actually close the dialog.
        dialog.Content = BuildMessageContent(message, dialog.Close);

        await dialog.ShowDialog(owner);
    }

    public async Task ShowErrorAsync(string title, string message)
    {
        var owner = GetDialogOwner();
        if (owner == null) return;

        var dialog = new Window
        {
            Title = title,
            Width = 420,
            MaxHeight = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var logButton = new Button { Content = _loc.GetString("dialog.button.open_log"), Padding = new Avalonia.Thickness(16, 6) };
        logButton.Click += (_, _) => OpenTodaysLog();
        var okButton = new Button { Content = _loc.GetString("dialog.button.ok"), Padding = new Avalonia.Thickness(16, 6), IsDefault = true };
        okButton.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new ScrollViewer
                {
                    MaxHeight = 280,
                    Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    Spacing = 12,
                    Children = { logButton, okButton }
                }
            }
        };

        await dialog.ShowDialog(owner);
    }

    /// <summary>Opens today's log, or the log folder when nothing was logged today.</summary>
    private static void OpenTodaysLog()
    {
        var logFile = ManagerStorage.LogFilePath(ManagerStorage.LogsDirectory, DateTime.Now);
        if (File.Exists(logFile))
            PlatformHelper.OpenOwnTextFile(logFile);
        else if (Directory.Exists(ManagerStorage.LogsDirectory))
            PlatformHelper.Open(ManagerStorage.LogsDirectory);
    }

    public async Task<bool> ConfirmAsync(string title, string message)
        => await ConfirmAsync(title, message, _loc.GetString("dialog.button.yes"), _loc.GetString("dialog.button.no"));

    public async Task<bool> ConfirmAsync(string title, string message, string confirmLabel, string cancelLabel)
    {
        var owner = GetDialogOwner();
        if (owner == null) return false;

        bool result = false;

        var dialog = new Window
        {
            Title = title,
            MinWidth = 420,
            MaxHeight = 600,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        // We'll close the dialog from the button callbacks via a TaskCompletionSource
        var tcs = new TaskCompletionSource<bool>();
        dialog.Content = BuildConfirmContent(message, confirmLabel, cancelLabel, answer =>
        {
            result = answer;
            dialog.Close();
            tcs.TrySetResult(answer);
        });

        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>
    /// Builds the message popup content. <paramref name="close"/> runs when the
    /// OK button is pressed. Internal so tests can verify the button is
    /// actually wired to close the dialog.
    /// </summary>
    internal Avalonia.Controls.Control BuildMessageContent(string message, Action close)
    {
        var btn = new Button { Content = _loc.GetString("dialog.button.ok"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        btn.Click += (_, _) => close();

        return new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new ScrollViewer
                {
                    MaxHeight = 280,
                    Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                },
                btn
            }
        };
    }

    private Avalonia.Controls.Control BuildConfirmContent(string message, string confirmLabel, string cancelLabel, Action<bool> callback)
    {
        var okBtn = new Button { Content = confirmLabel, Padding = new Avalonia.Thickness(16, 6) };
        var cancelBtn = new Button { Content = cancelLabel, Padding = new Avalonia.Thickness(16, 6) };

        okBtn.Click += (_, _) => callback(true);
        cancelBtn.Click += (_, _) => callback(false);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Children = { okBtn, cancelBtn }
        };

        return new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new ScrollViewer
                {
                    MaxHeight = 280,
                    Content = new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                },
                buttons
            }
        };
    }

    public async Task<ExportChoice> ShowExportOptionsAsync(string title, bool showMultiplayerOptions)
    {
        var owner = GetDialogOwner();
        if (owner == null) return new ExportChoice(ExportOption.Cancel, false);

        var tcs = new TaskCompletionSource<ExportOption>();

        var jsonBtn = new Button { Content = _loc.GetString("export.button.json") };
        var zipBtn = new Button { Content = _loc.GetString("export.button.zip") };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel") };

        jsonBtn.Click += (_, _) => tcs.TrySetResult(ExportOption.Json);
        zipBtn.Click += (_, _) => tcs.TrySetResult(ExportOption.Zip);
        cancelBtn.Click += (_, _) => tcs.TrySetResult(ExportOption.Cancel);

        var settingsBox = new CheckBox { Content = _loc.GetString("export.include_settings"), IsChecked = false };
        var settingsHint = new TextBlock
        {
            Text = _loc.GetString("export.include_settings_hint"),
            Foreground = new SolidColorBrush(Color.Parse("#a6adc8")),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap
        };
        var settingsOption = new StackPanel { Spacing = 2, Children = { settingsBox, settingsHint } };

        var clientBox = new CheckBox { Content = _loc.GetString("export.include_client_mods"), IsChecked = true };
        var hostBox = new CheckBox { Content = _loc.GetString("export.include_host_mods"), IsChecked = true };
        var multiplayerOptions = new StackPanel
        {
            Spacing = 2,
            IsVisible = showMultiplayerOptions,
            Children = { clientBox, hostBox }
        };

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Children = { jsonBtn, zipBtn, cancelBtn }
        };

        var dialog = new Window
        {
            Title = title,
            Width = 360,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children = { settingsOption, multiplayerOptions, buttons }
            }
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(ExportOption.Cancel);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return new ExportChoice(result, settingsBox.IsChecked == true,
            !showMultiplayerOptions || clientBox.IsChecked == true,
            !showMultiplayerOptions || hostBox.IsChecked == true);
    }

    public async Task<IReadOnlySet<string>?> ShowSettingsOverwriteAsync(IReadOnlyList<(string ModId, string DisplayName)> mods)
    {
        var owner = GetDialogOwner();
        if (owner == null) return null;

        var tcs = new TaskCompletionSource<IReadOnlySet<string>?>();
        var boxes = new List<(string ModId, CheckBox Box)>();

        var list = new StackPanel { Spacing = 4 };
        foreach (var (modId, displayName) in mods)
        {
            // Unticked keeps the user's own settings unless they opt in per mod.
            var box = new CheckBox { IsChecked = false, Content = displayName, Margin = new Avalonia.Thickness(8, 0, 0, 0) };
            boxes.Add((modId, box));
            list.Children.Add(box);
        }

        var sections = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = _loc.GetString("import.settings.message"),
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = _loc.GetString("import.settings.backup_hint"),
                    Foreground = new SolidColorBrush(Color.Parse("#a6adc8")),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                },
                list
            }
        };

        var continueBtn = new Button { Content = _loc.GetString("dialog.button.continue"), Padding = new Avalonia.Thickness(16, 6), IsDefault = true };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };
        continueBtn.Click += (_, _) => tcs.TrySetResult(boxes
            .Where(c => c.Box.IsChecked == true)
            .Select(c => c.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));
        cancelBtn.Click += (_, _) => tcs.TrySetResult(null);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Margin = new Avalonia.Thickness(0, 16, 0, 0),
            Children = { continueBtn, cancelBtn }
        };

        // Buttons dock to the bottom so a long list scrolls instead of pushing them off-screen.
        var content = new DockPanel { Margin = new Avalonia.Thickness(20) };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(new ScrollViewer { Content = sections });

        var dialog = new Window
        {
            Title = _loc.GetString("import.settings.title"),
            Width = 480,
            MaxHeight = 640,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<IReadOnlySet<string>?> ShowZipModSelectionAsync(IReadOnlyList<ZipExportCandidate> mods)
    {
        var owner = GetDialogOwner();
        if (owner == null) return null;

        var tcs = new TaskCompletionSource<IReadOnlySet<string>?>();
        var boxes = new List<(string ModId, CheckBox Box)>();
        var hintBrush = new SolidColorBrush(Color.Parse("#a6adc8"));

        var list = new StackPanel { Spacing = 6 };
        foreach (var mod in mods)
        {
            var hintKey = !mod.IsBundleable ? "export.mods.not_installed"
                : !mod.HasDownloadSource ? "export.mods.no_download"
                : mod.IsActive ? "export.mods.downloads"
                : "export.mods.inactive_not_downloaded";
            var box = new CheckBox
            {
                IsChecked = mod.SelectedByDefault,
                // A mod without local files has nothing to bundle.
                IsEnabled = mod.IsBundleable,
                Margin = new Avalonia.Thickness(8, 0, 0, 0),
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = string.IsNullOrEmpty(mod.Version) ? mod.DisplayName : $"{mod.DisplayName}  v{mod.Version}",
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = _loc.GetString(hintKey),
                            Foreground = hintBrush,
                            FontSize = 11,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            };
            boxes.Add((mod.ModId, box));
            list.Children.Add(box);
        }

        void SetAll(bool value)
        {
            foreach (var (_, box) in boxes)
                if (box.IsEnabled) box.IsChecked = value;
        }

        var selectAllBtn = new Button { Content = _loc.GetString("export.mods.select_all"), Padding = new Avalonia.Thickness(8, 2), FontSize = 11 };
        var selectNoneBtn = new Button { Content = _loc.GetString("export.mods.select_none"), Padding = new Avalonia.Thickness(8, 2), FontSize = 11 };
        selectAllBtn.Click += (_, _) => SetAll(true);
        selectNoneBtn.Click += (_, _) => SetAll(false);

        var sections = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = _loc.GetString("export.mods.message"),
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    Spacing = 8,
                    Children = { selectAllBtn, selectNoneBtn }
                },
                list
            }
        };

        var exportBtn = new Button { Content = _loc.GetString("profile.button_export"), Padding = new Avalonia.Thickness(16, 6), IsDefault = true };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };
        exportBtn.Click += (_, _) => tcs.TrySetResult(boxes
            .Where(c => c.Box.IsEnabled && c.Box.IsChecked == true)
            .Select(c => c.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));
        cancelBtn.Click += (_, _) => tcs.TrySetResult(null);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Margin = new Avalonia.Thickness(0, 16, 0, 0),
            Children = { exportBtn, cancelBtn }
        };

        // Buttons dock to the bottom so a long list scrolls instead of pushing them off-screen.
        var content = new DockPanel { Margin = new Avalonia.Thickness(20) };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(new ScrollViewer { Content = sections });

        var dialog = new Window
        {
            Title = _loc.GetString("export.mods.title"),
            Width = 480,
            MaxHeight = 640,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<bool> ShowCacheDeletionAsync(
        VersionCacheOverflow overflow, long? maxSizeBytes, Func<string, string> displayName)
    {
        var owner = GetDialogOwner();
        if (owner == null) return false;

        var tcs = new TaskCompletionSource<bool>();
        var hintBrush = new SolidColorBrush(Color.Parse("#a6adc8"));

        var list = new StackPanel { Spacing = 6 };
        foreach (var version in overflow.ToDelete)
        {
            list.Children.Add(new StackPanel
            {
                Spacing = 1,
                Margin = new Avalonia.Thickness(8, 0, 0, 0),
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{displayName(version.ModId)}  v{version.Version}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = _loc.GetString("cache_limit.entry",
                            FormatSize(version.ArchiveSizeBytes), version.ArchivedAt.ToLocalTime().ToString("d")),
                        Foreground = hintBrush,
                        FontSize = 11
                    }
                }
            });
        }

        var message = new StackPanel
        {
            Spacing = 10,
            Margin = new Avalonia.Thickness(0, 0, 0, 12),
            Children =
            {
                new TextBlock
                {
                    Text = maxSizeBytes is { } limit
                        ? _loc.GetString("cache_limit.message", FormatSize(overflow.UnusedBytes), FormatSize(limit))
                        : _loc.GetString("cache_off.message", FormatSize(overflow.UnusedBytes)),
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = _loc.GetString(maxSizeBytes == null ? "cache_off.consequence" : "cache_limit.consequence", overflow.ToDelete.Count,
                        FormatSize(overflow.ToDelete.Sum(v => v.ArchiveSizeBytes))),
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = _loc.GetString(maxSizeBytes == null ? "cache_off.hint" : "cache_limit.hint"),
                    Foreground = hintBrush,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        // No default button: Enter must not delete anything by accident
        var deleteBtn = new Button { Content = _loc.GetString("cache_limit.delete"), Padding = new Avalonia.Thickness(16, 6) };
        var ignoreBtn = new Button { Content = _loc.GetString(maxSizeBytes == null ? "cache_off.keep" : "cache_limit.ignore"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };
        deleteBtn.Click += (_, _) => tcs.TrySetResult(true);
        ignoreBtn.Click += (_, _) => tcs.TrySetResult(false);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Margin = new Avalonia.Thickness(0, 16, 0, 0),
            Children = { deleteBtn, ignoreBtn }
        };

        // Message and buttons stay in view while a long list scrolls between them.
        var content = new DockPanel { Margin = new Avalonia.Thickness(20) };
        DockPanel.SetDock(message, Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
        content.Children.Add(message);
        content.Children.Add(buttons);
        content.Children.Add(new ScrollViewer { Content = list });

        var dialog = new Window
        {
            Title = _loc.GetString(maxSizeBytes == null ? "cache_off.title" : "cache_limit.title"),
            Width = 480,
            MaxHeight = 640,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(false);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    private static string FormatSize(long bytes)
    {
        var mb = bytes / (1024.0 * 1024);
        if (mb < 1) return $"{Math.Max(1, bytes / 1024)} KB";
        return mb >= 1024 ? $"{mb / 1024:0.##} GB" : $"{mb:0.#} MB";
    }

    public async Task<ImportConflictChoice> ShowImportConflictAsync(string profileName)
    {
        var owner = GetDialogOwner();
        if (owner == null) return ImportConflictChoice.Cancel;

        var tcs = new TaskCompletionSource<ImportConflictChoice>();

        var overwriteBtn = new Button { Content = _loc.GetString("dialog.button.overwrite"), Padding = new Avalonia.Thickness(16, 6) };
        var saveAsNewBtn = new Button { Content = _loc.GetString("dialog.button.save_as_new"), Padding = new Avalonia.Thickness(16, 6) };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };

        overwriteBtn.Click += (_, _) => tcs.TrySetResult(ImportConflictChoice.Overwrite);
        saveAsNewBtn.Click += (_, _) => tcs.TrySetResult(ImportConflictChoice.SaveAsNew);
        cancelBtn.Click += (_, _) => tcs.TrySetResult(ImportConflictChoice.Cancel);

        var dialog = new Window
        {
            Title = _loc.GetString("dialog.import_conflict_title"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = _loc.GetString("dialog.import_conflict_message", profileName),
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        Spacing = 12,
                        Children = { overwriteBtn, saveAsNewBtn, cancelBtn }
                    }
                }
            }
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(ImportConflictChoice.Cancel);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<RequiredByChoice> ShowRequiredByWarningAsync(string message, bool inGame = false)
    {
        var owner = GetDialogOwner();
        if (owner == null) return RequiredByChoice.Cancel;

        var tcs = new TaskCompletionSource<RequiredByChoice>();

        var allKey = inGame ? "dialog.button.disable_all_listed_in_game" : "dialog.button.deactivate_all_listed";
        var yesBtn = new Button { Content = _loc.GetString("dialog.button.yes"), Padding = new Avalonia.Thickness(16, 6) };
        var allBtn = new Button { Content = _loc.GetString(allKey), Padding = new Avalonia.Thickness(16, 6) };
        var noBtn = new Button { Content = _loc.GetString("dialog.button.no"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };

        yesBtn.Click += (_, _) => tcs.TrySetResult(RequiredByChoice.DeactivateChosen);
        allBtn.Click += (_, _) => tcs.TrySetResult(RequiredByChoice.DeactivateAll);
        noBtn.Click += (_, _) => tcs.TrySetResult(RequiredByChoice.Cancel);

        var dialog = new Window
        {
            Title = _loc.GetString("dialog.required_by_title"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children =
                {
                    new ScrollViewer
                    {
                        MaxHeight = 280,
                        Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
                    },
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        Spacing = 12,
                        Children = { yesBtn, allBtn, noBtn }
                    }
                }
            }
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(RequiredByChoice.Cancel);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<string?> ShowNewProfileNameAsync(string initialName, string? title = null, string? message = null)
    {
        var owner = GetDialogOwner();
        if (owner == null) return null;

        var tcs = new TaskCompletionSource<string?>();

        var nameBox = new TextBox { Text = initialName };
        var okBtn = new Button { Content = _loc.GetString("dialog.button.ok"), Padding = new Avalonia.Thickness(16, 6), IsDefault = true };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };

        void UpdateOk() => okBtn.IsEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
        UpdateOk();
        nameBox.TextChanged += (_, _) => UpdateOk();
        okBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(nameBox.Text)) tcs.TrySetResult(nameBox.Text.Trim());
        };
        cancelBtn.Click += (_, _) => tcs.TrySetResult(null);

        var dialog = new Window
        {
            Title = title ?? _loc.GetString("dialog.new_profile_title"),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = message ?? _loc.GetString("dialog.new_profile_message"),
                        TextWrapping = TextWrapping.Wrap
                    },
                    nameBox,
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        Spacing = 12,
                        Children = { okBtn, cancelBtn }
                    }
                }
            }
        };

        dialog.Opened += (_, _) =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
        dialog.Closing += (_, _) => tcs.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<(SaveSession Session, SaveGameInfo Save)?> ShowSaveGamePickerAsync(IReadOnlyList<SaveSession> sessions)
    {
        var owner = GetDialogOwner();
        if (owner == null || sessions.Count == 0) return null;

        var tcs = new TaskCompletionSource<(SaveSession, SaveGameInfo)?>();
        var hintBrush = new SolidColorBrush(Color.Parse("#a6adc8"));
        var showUser = sessions.Select(s => s.UserFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

        string ModeLabel(string mode) => mode switch
        {
            "Career" => _loc.GetString("savegame.mode.career"),
            "FreeRoam" => _loc.GetString("savegame.mode.freeroam"),
            _ => mode
        };

        var sessionBox = new ComboBox { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        foreach (var session in sessions)
        {
            sessionBox.Items.Add(showUser
                ? _loc.GetString("savegame.session_with_user", session.Name, ModeLabel(session.GameMode), session.UserFolder)
                : _loc.GetString("savegame.session", session.Name, ModeLabel(session.GameMode)));
        }

        var saveList = new ListBox { Height = 280 };
        var createBtn = new Button { Content = _loc.GetString("savegame.button_create"), Padding = new Avalonia.Thickness(16, 6), IsDefault = true, IsEnabled = false };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };

        void ShowSaves(SaveSession session)
        {
            saveList.Items.Clear();
            foreach (var save in session.Saves)
            {
                var time = save.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                var type = save.Type switch
                {
                    "Auto" => _loc.GetString("savegame.type.auto"),
                    "Manual" => _loc.GetString("savegame.type.manual"),
                    _ => save.Type
                };
                // Autosaves are named after their time, which the first line already shows.
                var details = string.Join(", ", new[] { type, save.Name == time ? "" : save.Name }
                    .Where(s => !string.IsNullOrWhiteSpace(s)));
                var lines = new StackPanel { Spacing = 1, Children = { new TextBlock { Text = time } } };
                if (details.Length > 0)
                    lines.Children.Add(new TextBlock { Text = details, Foreground = hintBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                saveList.Items.Add(new ListBoxItem { Content = lines, Tag = save });
            }
            saveList.SelectedIndex = 0;
        }

        sessionBox.SelectionChanged += (_, _) =>
        {
            if (sessionBox.SelectedIndex >= 0) ShowSaves(sessions[sessionBox.SelectedIndex]);
        };
        saveList.SelectionChanged += (_, _) => createBtn.IsEnabled = saveList.SelectedItem != null;
        createBtn.Click += (_, _) =>
        {
            if (sessionBox.SelectedIndex >= 0 && (saveList.SelectedItem as ListBoxItem)?.Tag is SaveGameInfo save)
                tcs.TrySetResult((sessions[sessionBox.SelectedIndex], save));
        };
        cancelBtn.Click += (_, _) => tcs.TrySetResult(null);
        sessionBox.SelectedIndex = 0;

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Margin = new Avalonia.Thickness(0, 16, 0, 0),
            Children = { createBtn, cancelBtn }
        };

        var content = new DockPanel { Margin = new Avalonia.Thickness(20) };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = _loc.GetString("savegame.pick_message"), TextWrapping = TextWrapping.Wrap },
                sessionBox,
                saveList
            }
        });

        var dialog = new Window
        {
            Title = _loc.GetString("savegame.pick_title"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<IReadOnlySet<string>?> ShowProfileApplyOverviewAsync(string profileName, ProfileApplyOverview overview)
    {
        var owner = GetDialogOwner();
        if (owner == null) return null;

        var tcs = new TaskCompletionSource<IReadOnlySet<string>?>();
        var switchBoxes = new List<(string ModId, CheckBox Box)>();
        // The app's red and muted-text colours: the dot red (#e74c3c) is too dark for
        // text on the dark theme, and plain gray misses AA contrast at this size.
        var missingBrush = new SolidColorBrush(Color.Parse("#f38ba8"));
        var hintBrush = new SolidColorBrush(Color.Parse("#a6adc8"));

        var sections = new StackPanel { Spacing = 14 };

        StackPanel Section(string headerKey, int count, IBrush? headerBrush = null)
        {
            var section = new StackPanel { Spacing = 4 };
            var header = new TextBlock
            {
                Text = _loc.GetString(headerKey, count),
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            if (headerBrush != null) header.Foreground = headerBrush;
            section.Children.Add(header);
            sections.Children.Add(section);
            return section;
        }

        TextBlock ModLine(string name, string? version) => new()
        {
            Text = string.IsNullOrEmpty(version) ? name : $"{name}  v{version}",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(12, 0, 0, 0)
        };

        if (overview.Activate.Count > 0)
        {
            var s = Section("apply_overview.activate", overview.Activate.Count);
            foreach (var m in overview.Activate) s.Children.Add(ModLine(m.DisplayName, m.Version));
        }
        if (overview.Deactivate.Count > 0)
        {
            var s = Section("apply_overview.deactivate", overview.Deactivate.Count);
            foreach (var m in overview.Deactivate) s.Children.Add(ModLine(m.DisplayName, m.Version));
        }
        if (overview.Download.Count > 0)
        {
            var s = Section("apply_overview.download", overview.Download.Count);
            foreach (var m in overview.Download) s.Children.Add(ModLine(m.DisplayName, m.Version));
        }
        if (overview.VersionSwitches.Count > 0)
        {
            var s = Section("apply_overview.switch_version", overview.VersionSwitches.Count);
            s.Children.Add(new TextBlock
            {
                Text = _loc.GetString("apply_overview.switch_version_hint"),
                Foreground = hintBrush,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
            foreach (var v in overview.VersionSwitches)
            {
                var box = new CheckBox
                {
                    IsChecked = true,
                    Content = $"{v.DisplayName}  v{v.FromVersion} → v{v.ToVersion}",
                    Margin = new Avalonia.Thickness(8, 0, 0, 0)
                };
                switchBoxes.Add((v.ModId, box));
                s.Children.Add(box);
            }
        }
        if (overview.NotFound.Count > 0)
        {
            var s = Section("apply_overview.not_found", overview.NotFound.Count, missingBrush);
            foreach (var m in overview.NotFound)
            {
                var row = new DockPanel { Margin = new Avalonia.Thickness(12, 0, 0, 0), LastChildFill = true };
                if (m.PageUrl is { } url)
                {
                    var open = new Button
                    {
                        Content = _loc.GetString(m.IsNexusPage ? "button.open_on_nexus" : "apply_overview.open_homepage"),
                        Padding = new Avalonia.Thickness(8, 2),
                        FontSize = 11,
                        Margin = new Avalonia.Thickness(8, 0, 0, 0)
                    };
                    open.Click += (_, _) => Helpers.PlatformHelper.Open(url);
                    DockPanel.SetDock(open, Avalonia.Controls.Dock.Right);
                    row.Children.Add(open);
                }
                else
                {
                    var noLink = new TextBlock
                    {
                        Text = _loc.GetString("apply_overview.no_link"),
                        Foreground = hintBrush,
                        FontSize = 11,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        Margin = new Avalonia.Thickness(8, 0, 0, 0)
                    };
                    DockPanel.SetDock(noLink, Avalonia.Controls.Dock.Right);
                    row.Children.Add(noLink);
                }
                row.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(m.Version) ? m.DisplayName : $"{m.DisplayName}  v{m.Version}",
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                });
                s.Children.Add(row);
            }
            s.Children.Add(new TextBlock
            {
                Text = _loc.GetString("apply_overview.not_found_note"),
                Foreground = hintBrush,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var applyBtn = new Button { Content = _loc.GetString("dialog.button.apply"), Padding = new Avalonia.Thickness(16, 6), IsDefault = true };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Padding = new Avalonia.Thickness(16, 6), IsCancel = true };
        applyBtn.Click += (_, _) => tcs.TrySetResult(switchBoxes
            .Where(c => c.Box.IsChecked != true)
            .Select(c => c.ModId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));
        cancelBtn.Click += (_, _) => tcs.TrySetResult(null);

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Children = { applyBtn, cancelBtn }
        };

        // Buttons dock to the bottom so a long list scrolls instead of pushing them off-screen.
        var content = new DockPanel { Margin = new Avalonia.Thickness(20) };
        buttons.Margin = new Avalonia.Thickness(0, 16, 0, 0);
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(new ScrollViewer { Content = sections });

        var dialog = new Window
        {
            Title = _loc.GetString("dialog.apply_overview_title", profileName),
            Width = 480,
            MaxHeight = 640,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        var result = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return result;
    }

    public async Task<bool> ShowFailedDownloadsAsync(string title, IReadOnlyList<(string ModId, string? HomePageUrl)> failedMods)
    {
        var owner = GetDialogOwner();
        if (owner == null) return false;

        bool openNexus = false;
        var tcs = new TaskCompletionSource<bool>();

        var nexusBtn = new Button { Content = _loc.GetString("button.open_on_nexus"), Width = 130 };
        var cancelBtn = new Button { Content = _loc.GetString("settings.button.cancel"), Width = 80 };

        nexusBtn.Click += (_, _) => { openNexus = true; tcs.TrySetResult(true); };
        cancelBtn.Click += (_, _) => { openNexus = false; tcs.TrySetResult(false); };

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 12,
            Children = { nexusBtn, cancelBtn }
        };

        int nexusCount = failedMods.Count(m => !string.IsNullOrEmpty(m.HomePageUrl));
        nexusBtn.Content = nexusCount > 0 ? _loc.GetString("button.open_on_nexus_count", nexusCount) : _loc.GetString("button.open_on_nexus");
        nexusBtn.Width = double.NaN; // auto-width to fit content

        var lines = new System.Text.StringBuilder();
        lines.AppendLine(_loc.GetString("dialog.failed_downloads_message"));
        foreach (var (modId, homePageUrl) in failedMods)
        {
            bool hasLink = !string.IsNullOrEmpty(homePageUrl);
            lines.AppendLine(hasLink ? $"  \u2022 {modId}" : _loc.GetString("dialog.failed_download_no_link", modId));
        }
        if (nexusCount > 0)
            lines.AppendLine("\n" + _loc.GetString("dialog.failed_download_open_hint", nexusCount));
        else
            nexusBtn.IsEnabled = false;

        var content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 16,
            Children =
            {
                new ScrollViewer
                {
                    MaxHeight = 280,
                    Content = new TextBlock { Text = lines.ToString().TrimEnd(), TextWrapping = Avalonia.Media.TextWrapping.Wrap }
                },
                buttons
            }
        };

        var dialog = new Window
        {
            Title = title,
            Width = 460,
            MaxHeight = 600,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content
        };

        dialog.Closing += (_, _) => tcs.TrySetResult(false);

        _ = dialog.ShowDialog(owner);
        openNexus = await tcs.Task;
        if (dialog.IsVisible) dialog.Close();
        return openNexus;
    }
}
