using System.Collections.Generic;
using Avalonia;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using System.Linq;
using BraveBackup.Backup.Discovery;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>The Sync &amp; Merge window: two Brave sources compared as one aligned tree. Closing it deletes the working copies.</summary>
public partial class SyncMergeWindow : Window
{
    /// <summary>Creates the designer instance with no installations.</summary>
    public SyncMergeWindow() : this([]) { }

    /// <summary>Creates the window for the discovered installations.</summary>
    public SyncMergeWindow(IReadOnlyList<BraveAppInfo> installations)
    {
        InitializeComponent();
        var model = new CompareWindowViewModel(installations);
        DataContext = model;
        model.OpenBookmarks = (left, right, leftTitle, rightTitle) =>
            _ = new BookmarksCompareWindow(new BookmarksCompareViewModel(left, right, leftTitle, rightTitle)).ShowDialog(this); // modal: the Sync & Merge window waits until it is closed
        model.OpenComponent = (left, right, leftTitle, rightTitle) =>
            _ = (left.Category == "sessions"
                ? (Window)new SessionsCompareWindow(new SessionsCompareViewModel(left, right, leftTitle, rightTitle))
                : new LeafCompareWindow(new LeafCompareViewModel(left, right, leftTitle, rightTitle))).ShowDialog(this);
        // Enter on the highlighted pair opens its comparison (not while a button, box or list has the key for itself)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter || e.Source is Button or TextBox or ComboBox or ComboBoxItem || !model.CompareCommand.CanExecute(null)) return;
            model.CompareCommand.Execute(null); e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) => model.Dispose();
    }

    private CompareWindowViewModel Model => (CompareWindowViewModel)DataContext!;

    private void LeftBackup(object? sender, RoutedEventArgs e) => _ = PickBackup(true);
    private void RightBackup(object? sender, RoutedEventArgs e) => _ = PickBackup(false);
    private void LeftFolder(object? sender, RoutedEventArgs e) => _ = PickFolder(true);
    private void RightFolder(object? sender, RoutedEventArgs e) => _ = PickFolder(false);

    private async Task PickBackup(bool left)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a .bravebackup file", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Brave backup") { Patterns = ["*.bravebackup"] }]
        });
        if (files.Count == 1 && files[0].TryGetLocalPath() is { } path) Model.UseBackup(left, path);
    }

    private async Task PickFolder(bool left)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder of exports", AllowMultiple = false });
        if (folders.Count == 1 && folders[0].TryGetLocalPath() is { } path) Model.UseExportFolder(left, path);
    }
}
