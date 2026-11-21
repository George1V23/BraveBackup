using System;
using System.Collections.Generic;

using BraveBackup.Application.Export;

namespace BraveBackup.UI.ViewModels;

/// <summary>Describes an export choice and the matching filename/filter metadata.</summary>
public sealed record BookmarkExportFormatOption(
    BookmarkExportFormat Format,
    string DisplayName,
    string Extension,
    string MimeType)
{
    /// <summary>Gets the primary/default browser-compatible HTML option.</summary>
    public static BookmarkExportFormatOption BrowserHtml { get; } =
        new(BookmarkExportFormat.BrowserHtml, "HTML — Brave browser format (.html)", "html", "text/html");

    /// <summary>Gets the existing application JSON option.</summary>
    public static BookmarkExportFormatOption Json { get; } =
        new(BookmarkExportFormat.Json, "JSON — BraveBackup format (.json)", "json", "application/json");

    /// <summary>Gets choices in priority order with browser HTML first.</summary>
    public static IReadOnlyList<BookmarkExportFormatOption> All { get; } =
        Array.AsReadOnly(new[] { BrowserHtml, Json });

    /// <inheritdoc />
    public override string ToString() => DisplayName;
}