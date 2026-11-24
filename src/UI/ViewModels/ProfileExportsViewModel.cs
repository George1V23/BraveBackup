using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// Export tab section for what Brave has no export of its own: the selected profile's Tab Manager Plus saved windows (the extension's own sessions file) and its
/// installed extensions (a plain list, or an unpacked ZIP for Load unpacked). Everything is read-only for the profile and goes to a new file chosen by the user.
/// </summary>
public partial class ProfileExportsViewModel : ViewModelBase
{
    private BraveAppInfo? _installation;
    private BraveProfileInfo? _profile;
    /// <summary>Chooses a new file (suggested name, extension without dot); set by the window. Without it nothing can be saved.</summary>
    public Func<string, string, Task<string?>>? PickDestination { get; set; }
    /// <summary>Test/host process observation for the Tab Manager Plus export; null uses the actual host.</summary>
    public Func<BraveBackup.Platform.Processes.ProcessPresence>? ObserveBrowserState { get; set; }

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = string.Empty;
    public bool HasProfile => _profile is not null;
    public bool HasStatus => Status.Length != 0;
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnIsBusyChanged(bool value) => NotifyCommands();

    /// <summary>Points the section at the profile selected in the Export tab; clears the previous result.</summary>
    public void SetContext(BraveAppInfo? installation, BraveProfileInfo? profile)
    {
        if (IsBusy || Equals(_installation, installation) && Equals(_profile, profile)) return;
        _installation = installation; _profile = profile; Status = string.Empty;
        OnPropertyChanged(nameof(HasProfile)); NotifyCommands();
    }

    private bool CanRun() => !IsBusy && _profile is not null && PickDestination is not null;
    private void NotifyCommands() { ExportTabManagerPlusCommand.NotifyCanExecuteChanged(); ExportExtensionsListCommand.NotifyCanExecuteChanged(); ExportExtensionsZipCommand.NotifyCanExecuteChanged(); }

    private IEnumerable<string> Protected => _installation is null ? [] : [_installation.UserDataDirectory];

    private async Task RunAsync(string name, string extension, Func<string, string> work)
    {
        if (!CanRun()) return;
        IsBusy = true;
        try
        {
            var path = await PickDestination!(name, extension); if (string.IsNullOrWhiteSpace(path)) return;
            Status = await Task.Run(() => work(path));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Our own messages are content-free; anything else gets a generic line.
            Status = error is BraveBackup.Backup.Archive.BackupOperationException or InvalidDataException || error.Message.StartsWith("Close", StringComparison.Ordinal) || error.Message.Contains("already exists", StringComparison.Ordinal) || error.Message.Contains("outside browser", StringComparison.Ordinal)
                ? error.Message : "The export could not be created. Close Brave if it is running, and choose a new file outside browser data.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>Saves the profile's saved windows in the file Tab Manager Plus imports (Options → Import). Needs Brave closed.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ExportTabManagerPlusAsync() => RunAsync(BraveBackup.Extensions.TabManagerPlus.SavedWindowsExport.FileName(DateTime.Now), "json", path =>
    {
        var result = BraveTabManagerPlusExport.Export(_profile!.ProfileDirectory, path, Protected, ObserveBrowserState);
        return $"Saved {result.Windows} window(s) with {result.Tabs} tab(s) to {result.Path}. In Brave open Tab Manager Plus → Options → Import. The file lists your tabs' addresses and titles in readable text.";
    });

    /// <summary>Saves a plain list of the installed extensions with Web Store links.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ExportExtensionsListAsync() => RunAsync($"brave-extensions-{DateTime.Now:yyyy-MM-dd}.txt", "txt", path =>
    {
        var list = BraveExtensionsExport.Read(_profile!.ProfileDirectory, out var skipped);
        if (list.Count == 0) throw new InvalidDataException("This profile has no installed extensions to list.");
        var result = BraveExtensionsExport.WriteList(list, skipped, _profile.ProfileDirectory, path, Protected);
        return $"Listed {result.Extensions} extension(s) in {result.Path}" + (skipped > 0 ? $" ({skipped} unreadable, left out)." : ".");
    });

    /// <summary>Saves each installed extension's package folder in one ZIP for Load unpacked.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task ExportExtensionsZipAsync() => RunAsync($"brave-extensions-unpacked-{DateTime.Now:yyyy-MM-dd}.zip", "zip", path =>
    {
        var list = BraveExtensionsExport.Read(_profile!.ProfileDirectory, out var skipped);
        if (list.Count == 0) throw new InvalidDataException("This profile has no installed extensions to export.");
        var result = BraveExtensionsExport.WriteUnpackedZip(list, skipped, _profile.ProfileDirectory, path, Protected);
        return $"Saved {result.Extensions} unpacked extension(s) to {result.Path}. Extract it, then in brave://extensions turn on Developer mode and choose Load unpacked for each folder. Unpacked extensions get a new ID and none of the original's data.";
    });
}
