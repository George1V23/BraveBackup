using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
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
            new BookmarksCompareWindow(new BookmarksCompareViewModel(left, right, leftTitle, rightTitle)).Show(this);
        Closed += (_, _) => model.Dispose();
    }
}
