using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BraveBackup.Application.Export;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>One profile row on the global Export page.</summary>
public partial class GlobalExportRow(GlobalExportProfile profile, Action changed) : ObservableObject
{
    public GlobalExportProfile Profile { get; } = profile;
    public string InstallationName => Profile.InstallationName;
    public string Name => Profile.Profile.ProfileName;
    [ObservableProperty] private bool _isSelected;
    partial void OnIsSelectedChanged(bool value) => changed();
}

/// <summary>
/// The app-wide Export page: pick profiles from any installation, the kinds of file and one folder; one file per profile and kind is written there.
/// It owns its own selection (independent of the Backup page) and never changes a profile.
/// </summary>
public partial class GlobalExportViewModel : ViewModelBase
{
    public ObservableCollection<GlobalExportRow> Rows { get; } = [];
    public ObservableCollection<string> Results { get; } = [];
    /// <summary>Chooses the destination folder; set by the window. Without it the folder must be typed.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }
    /// <summary>Test/host process observation for the Tab Manager Plus items; null uses the actual host.</summary>
    public Func<ProcessPresence>? ObserveBrowserState { get; set; }

    [ObservableProperty] private bool _bookmarksHtml = true;
    [ObservableProperty] private bool _bookmarksJson;
    [ObservableProperty] private bool _extensionsList;
    [ObservableProperty] private bool _tabManagerPlus;
    [ObservableProperty] private string _folder = DefaultFolder();
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = string.Empty;
    public bool HasInstallations => Rows.Count > 0;
    public bool HasStatus => Status.Length != 0;
    public bool HasResults => Results.Count > 0;

    private static string DefaultFolder()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(documents) ? string.Empty : Path.Combine(documents, "BraveBackup exports");
    }

    private GlobalExportKinds Kinds => (BookmarksHtml ? GlobalExportKinds.BookmarksHtml : 0) | (BookmarksJson ? GlobalExportKinds.BookmarksJson : 0) |
                                       (ExtensionsList ? GlobalExportKinds.ExtensionsList : 0) | (TabManagerPlus ? GlobalExportKinds.TabManagerPlus : 0);
    public string Availability => IsBusy ? "Export in progress." :
        !Rows.Any(r => r.IsSelected) ? "Choose at least one profile." :
        Kinds == GlobalExportKinds.None ? "Choose at least one kind of export." :
        string.IsNullOrWhiteSpace(Folder) ? "Choose a destination folder." : "Ready. Files are written to the folder; existing files are never replaced.";
    private bool CanExport() => !IsBusy && Rows.Any(r => r.IsSelected) && Kinds != GlobalExportKinds.None && !string.IsNullOrWhiteSpace(Folder);
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsBusyChanged(bool value) => Notify();
    partial void OnBookmarksHtmlChanged(bool value) => Notify();
    partial void OnBookmarksJsonChanged(bool value) => Notify();
    partial void OnExtensionsListChanged(bool value) => Notify();
    partial void OnTabManagerPlusChanged(bool value) => Notify();
    partial void OnFolderChanged(string value) => Notify();
    private void Notify() { OnPropertyChanged(nameof(Availability)); ExportCommand.NotifyCanExecuteChanged(); }

    /// <summary>Rebuilds the profile rows from the discovered installations, keeping the choices of profiles that still exist.</summary>
    public void Load(IEnumerable<InstallationViewModel> installations)
    {
        if (IsBusy) return;
        var keep = Rows.Where(r => r.IsSelected).Select(r => Path.GetFullPath(r.Profile.Profile.ProfileDirectory)).ToHashSet(HostEnvironment.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Rows.Clear();
        foreach (var installation in installations)
            foreach (var profile in installation.Profiles)
                Rows.Add(new(new(installation.AppInfo, profile.ProfileInfo, installation.DisplayName), Notify) { IsSelected = keep.Contains(Path.GetFullPath(profile.ProfileInfo.ProfileDirectory)) });
        OnPropertyChanged(nameof(HasInstallations)); Notify();
    }

    [RelayCommand] private void SelectAll() { foreach (var row in Rows) row.IsSelected = true; }
    [RelayCommand] private void ClearAll() { foreach (var row in Rows) row.IsSelected = false; }

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        if (IsBusy || PickFolder is null) return;
        var path = await PickFolder(); if (!string.IsNullOrWhiteSpace(path)) Folder = path;
    }

    /// <summary>Runs the chosen exports; item failures are listed and do not stop the rest.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        var profiles = Rows.Where(r => r.IsSelected).Select(r => r.Profile).ToArray(); var kinds = Kinds; var folder = Folder.Trim(); var observe = ObserveBrowserState;
        IsBusy = true; Results.Clear(); Status = "Exporting…"; OnPropertyChanged(nameof(HasResults));
        try
        {
            var lines = await Task.Run(() => GlobalExport.Run(profiles, kinds, folder, observe));
            foreach (var line in lines) Results.Add($"{line.Installation} › {line.Profile} › {Describe(line.Kind)}: {line.Outcome} — {line.Detail}");
            Status = $"{lines.Count(l => l.Outcome == GlobalExportOutcome.Saved)} saved, {lines.Count(l => l.Outcome == GlobalExportOutcome.Skipped)} skipped, {lines.Count(l => l.Outcome == GlobalExportOutcome.Failed)} failed.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        { Status = error is InvalidOperationException ? "The folder must be outside Brave's data folders." : error is InvalidDataException or BraveBackup.Backup.Archive.BackupOperationException ? error.Message : "The export folder could not be used."; }
        finally { IsBusy = false; OnPropertyChanged(nameof(HasResults)); }
    }

    private static string Describe(GlobalExportKinds kind) => kind switch
    {
        GlobalExportKinds.BookmarksHtml => "Bookmarks (HTML)", GlobalExportKinds.BookmarksJson => "Bookmarks (JSON)",
        GlobalExportKinds.ExtensionsList => "Extensions list", _ => "Tab Manager Plus"
    };
}
