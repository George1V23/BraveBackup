using Avalonia.Controls;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>The detail window of Sync &amp; Merge for one component other than Bookmarks: two item trees, and for Settings the pending copies with Apply.</summary>
public partial class LeafCompareWindow : Window
{
    /// <summary>Creates the designer instance (not usable).</summary>
    public LeafCompareWindow() => InitializeComponent();

    /// <summary>Creates the window for a prepared comparison.</summary>
    public LeafCompareWindow(LeafCompareViewModel model) : this()
    {
        DataContext = model;
        Title = "Compare " + model.ComponentName;
        model.Close = Close;
        Closing += (_, e) => e.Cancel = model.IsCloseBlocked; // never interrupt a running write
        Closed += (_, _) => model.Dispose();
    }
}
