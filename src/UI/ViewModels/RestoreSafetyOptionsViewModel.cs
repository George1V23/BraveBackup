using System;
using System.IO;
using System.Threading.Tasks;
using BraveBackup.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BraveBackup.Backup.Export;

namespace BraveBackup.UI.ViewModels;

/// <summary>
/// Where the safety backup (a copy of the data a restore replaces) is kept. By default it is automatic: saved in an app-managed folder
/// without a password, and the user decides afterwards whether to keep or delete it. Optionally the user saves it elsewhere, encrypted
/// with a password of their own. Editing or browsing performs no filesystem writes.
/// </summary>
public partial class RestoreSafetyOptionsViewModel : ViewModelBase, IDisposable
{
    private bool _disposed;
    private long _generation;
    public Func<Task<string?>>? PickFolder { get; set; }
    /// <summary>The user's own safety folder; used only while <see cref="UseCustomLocation"/> is on.</summary>
    [ObservableProperty] private string _folder = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _confirmation = string.Empty;
    /// <summary>When on, the safety backup goes to <see cref="Folder"/> encrypted with <see cref="Password"/> instead of the automatic folder.</summary>
    [ObservableProperty] private bool _useCustomLocation;
    public const string ValidText = "Safety settings are valid. The encrypted safety backup is created only after you confirm a restore.";

    /// <param name="defaultFolder">The app-managed folder for automatic safety backups; defaults to a BraveBackup folder in the user's local data.</param>
    public RestoreSafetyOptionsViewModel(string? defaultFolder = null) =>
        DefaultFolder = defaultFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BraveBackup", "safety");

    /// <summary>The app-managed folder used for automatic safety backups; created (owner-only) when a restore starts.</summary>
    public string DefaultFolder { get; }
    /// <summary>True when the safety backup is automatic (no folder or password to provide).</summary>
    public bool IsAutomatic => !UseCustomLocation;
    /// <summary>The folder the restore will write its safety backup to.</summary>
    public string EffectiveFolder => UseCustomLocation ? FullFolder : DefaultFolder;
    /// <summary>The password protecting the safety backup, or null for the automatic, unprotected one.</summary>
    public string? EffectivePassword => UseCustomLocation ? Password : null;

    /// <summary>True when a restore may start: always for the automatic mode, otherwise the folder is usable and both passwords are present and equal.</summary>
    public bool IsValid => IsAutomatic || Validation == ValidText;
    public string FullFolder { get { try { return string.IsNullOrWhiteSpace(Folder) ? string.Empty : Path.GetFullPath(Folder); } catch { return Folder; } } }
    /// <summary>What is wrong with the custom location, or an empty string for the automatic mode.</summary>
    public string Validation
    {
        get
        {
            if (IsAutomatic) return string.Empty;
            if (string.IsNullOrWhiteSpace(Folder)) return "Choose an existing safety-backup folder outside browser data.";
            try
            {
                if (!Directory.Exists(FullFolder)) return "Choose an existing safety-backup folder.";
                ExportDestinationGuard.Validate(Path.Combine(FullFolder, "safety-destination-check"));
            }
            catch { return "The safety-backup folder is invalid, linked or inside recognized browser data."; }
            return Password.Length == 0 ? "Enter a separate safety-backup encryption password."
                : Password != Confirmation ? "Safety-backup passwords do not match."
                : ValidText;
        }
    }
    /// <summary>The problem with a custom location, or null when the settings are usable (automatic mode is always usable).</summary>
    internal string? ValidationError => IsValid ? null : Validation;
    private void NotifyValidity()
    {
        OnPropertyChanged(nameof(Validation)); OnPropertyChanged(nameof(IsValid)); OnPropertyChanged(nameof(EffectiveFolder)); OnPropertyChanged(nameof(EffectivePassword));
    }
    partial void OnFolderChanged(string value) { _generation++; OnPropertyChanged(nameof(FullFolder)); NotifyValidity(); }
    partial void OnPasswordChanged(string value) => NotifyValidity();
    partial void OnConfirmationChanged(string value) => NotifyValidity();
    partial void OnUseCustomLocationChanged(bool value) { OnPropertyChanged(nameof(IsAutomatic)); NotifyValidity(); }
    /// <summary>Selects an existing folder; ignores picker results after source/lifetime changes.</summary>
    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        if (_disposed || PickFolder is null) return;
        var generation = _generation;
        try
        {
            var selected = await PickFolder();
            if (!_disposed && generation == _generation && !string.IsNullOrWhiteSpace(selected)) Folder = selected;
        }
        catch { /* Existing folder remains available for correction; no writes or secrets are logged. */ }
    }
    /// <summary>Clears secret text and invalidates pending folder selections; retains the nonsecret folder preference.</summary>
    public void ClearSecrets() { _generation++; Password = string.Empty; Confirmation = string.Empty; }
    public void Dispose() { if (_disposed) return; ClearSecrets(); _disposed = true; PickFolder = null; }
}
