using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Input;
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
        model.Browsers = new BraveBackup.Platform.Processes.BraveProcessControl();
        KeyDown += (_, e) => // on the window, not the trees: a change rebuilds the rows and can leave nothing focused
        {
            if (e.Key == Key.Escape && model.IsCarrying) model.CancelCarryCommand.Execute(null);
            else if (e.Key == Key.Delete) model.Delete(model.KeyLeft);
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X) model.Begin(model.KeyLeft, e.Key == Key.X);
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.V && (model.ActiveLeft ? model.LeftSelected : model.RightSelected) is { } place) model.Paste(model.ActiveLeft, place);
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) model.UndoCommand.Execute(null);
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) model.RedoCommand.Execute(null);
            else return;
            e.Handled = true;
        };
        // A click anywhere that is not a row clears the highlighted rows; with Ctrl (also on the scroll bars) it clears the Ctrl+click picks instead.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source) return;
            if (source.FindAncestorOfType<TreeViewItem>(includeSelf: true) is not null || source.FindAncestorOfType<Button>(includeSelf: true) is not null
                || source.FindAncestorOfType<TextBox>(includeSelf: true) is not null || source.FindAncestorOfType<ComboBox>(includeSelf: true) is not null) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) model.ClearPicks();
            else if (source.FindAncestorOfType<ScrollBar>(includeSelf: true) is null) { model.ClearSelection(true); model.ClearSelection(false); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        Closing += (_, e) => e.Cancel = model.IsCloseBlocked; // never interrupt a running write
        Closed += (_, _) => model.Dispose();
    }
}
