using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace BraveBackup.UI.Views;

/// <summary>Turns the depth of a tree item into its left margin (16 pixels per level), the indentation of the Sync &amp; Merge trees.</summary>
public sealed class LevelMargin : IValueConverter
{
    /// <summary>Gets the shared converter.</summary>
    public static LevelMargin Instance { get; } = new();

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => new Thickness(value is int level ? level * 16 : 0, 0, 0, 0);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
