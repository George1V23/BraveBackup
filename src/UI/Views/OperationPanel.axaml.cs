using Avalonia.Controls;

namespace BraveBackup.UI.Views;

/// <summary>The running write of a compare window (progress, undo offer, report); its data context is an <see cref="ViewModels.ApplyingCompareViewModel"/>.</summary>
public partial class OperationPanel : UserControl
{
    /// <summary>Creates the panel.</summary>
    public OperationPanel() => InitializeComponent();
}
