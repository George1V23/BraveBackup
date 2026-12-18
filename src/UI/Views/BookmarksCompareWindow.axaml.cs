using Avalonia.Controls;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>The bookmarks leaf of Sync &amp; Merge: differences of two Bookmarks working copies, per-difference choices, Apply and Abort.</summary>
public partial class BookmarksCompareWindow : Window
{
    /// <summary>Creates the designer instance (not usable).</summary>
    public BookmarksCompareWindow() => InitializeComponent();

    /// <summary>Creates the window for a prepared comparison.</summary>
    public BookmarksCompareWindow(BookmarksCompareViewModel model) : this()
    {
        DataContext = model;
        model.Close = Close;
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape && model.IsCarrying) model.CancelCarryCommand.Execute(null); };
        Closing += (_, e) => e.Cancel = model.IsCloseBlocked; // never interrupt a running write
        Closed += (_, _) => model.Dispose();
    }
}
