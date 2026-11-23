using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using BraveBackup.UI.ViewModels;

namespace BraveBackup.UI.Views;

/// <summary>
/// The Restore tab. The backup-file box is locked so a path is not changed by accident: a double-click unlocks it for typing,
/// the context menu pastes a path, and Browse… picks one. Native picking belongs to the owning window.
/// </summary>
public partial class RestorePreviewView : UserControl
{
    public RestorePreviewView() => InitializeComponent();

    /// <summary>Unlocks the box for typing.</summary>
    private void OnSourceDoubleTapped(object? sender, TappedEventArgs e)
    {
        SourceBox.IsReadOnly = false;
        SourceBox.Focus();
        SourceBox.CaretIndex = SourceBox.Text?.Length ?? 0;
    }

    /// <summary>Locks the box again once editing ends; the bound path is validated at this point.</summary>
    private void OnSourceLostFocus(object? sender, RoutedEventArgs e) => SourceBox.IsReadOnly = true;

    /// <summary>Enter finishes typing by moving focus on, which validates the path.</summary>
    private void OnSourceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TopLevel.GetTopLevel(this)?.FocusManager?.TryMoveFocus(NavigationDirection.Next);
    }

    /// <summary>Replaces the path with the clipboard text (quotes and surrounding spaces removed) and validates it.</summary>
    private async void OnPasteClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null || DataContext is not RestorePreviewViewModel model) return;
        var text = (await clipboard.TryGetTextAsync())?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(text)) model.SourcePath = text;
    }

    /// <summary>Copies the path; the box is read-only most of the time, so this is the only way to reuse it.</summary>
    private async void OnCopyClicked(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null && !string.IsNullOrEmpty(SourceBox.Text)) await clipboard.SetTextAsync(SourceBox.Text);
    }
}
