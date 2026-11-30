using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BraveBackup.Core;
using BraveBackup.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Host;
using BraveBackup.Platform.Processes;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;

namespace BraveBackup.UI.ViewModels;

/// <summary>Discovered target metadata only. No destination is selected by name or by sidebar/backup selection.</summary>
public sealed record RestoreTargetProfile(BraveProfileInfo Info)
{
    public string Name => Info.ProfileName;
    public string FullPath => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Info.ProfileDirectory));
}
/// <summary>One detected installation and its independently discovered target profiles.</summary>
public sealed record RestoreTargetInstallation(BraveAppInfo Info, RestoreTargetProfile[] Profiles)
{
    public string Name => $"Brave {Info.Product} {Info.Channel} — {Info.Version}";
}
/// <summary>Archived category selection. Only categories with a tested restore writer can be selected; today that is Linux bookmarks.</summary>
public partial class RestoreCategoryChoice : ViewModelBase
{
    private readonly Action? _changed;
    private bool _selected;
    public string Id { get; }
    public string Name { get; }
    public bool IsSupported { get; }
    public string SupportReason { get; }
    /// <summary>True for a Tab Manager Plus category that holds saved windows (exported through the extension's own import, not restored by the engine).</summary>
    public bool HasPayload { get; }
    /// <summary>True for a Sessions category that holds a portable session (exported as a bookmarks file, not restored by the engine).</summary>
    public bool HasSessionPayload { get; }
    /// <summary>True for a Passwords category that holds the protected portable payload (exported as a browser-import CSV, not restored by the engine).</summary>
    public bool HasPasswordPayload { get; }
    /// <summary>Selecting an unsupported category is ignored; selection never touches browser files.</summary>
    public bool IsSelected
    {
        get => _selected;
        set { value &= IsSupported; if (_selected == value) return; _selected = value; OnPropertyChanged(); _changed?.Invoke(); }
    }
    public RestoreCategoryChoice(ArchiveCategory category, Action? changed = null)
    {
        Id = category.Id; Name = category.Id + " (v" + category.Version + ")"; _changed = changed;
        (IsSupported, SupportReason) = Evaluate(category);
        HasPasswordPayload = category.Id == "passwords" && category.Version == 1 && category.Files.Any(f => f.Role == "portable-passwords");
        HasSessionPayload = category.Id == "sessions" && category.Version == 1 && category.Files.Any(f => f.Role == "portable-session");
        HasPayload = category.Version == 1 && category.Files.Any(f => f.Role == "portable-extension-windows");
    }
    /// <summary>How the backup stores passwords and what that means for restoring; never includes credential values.</summary>
    internal static string PasswordRepresentation(ArchiveCategory category) => category.Files.Any(file => file.Role == "plaintext-password-csv")
        ? "CSV passwords; readable after extraction. Destination compatibility must be verified."
        : category.Files.Any(file => file.Role == "raw-password-index")
            ? "Raw password files; portability and recoverability are not guaranteed."
            : "Portable password payload; destination encryption/provider compatibility must be verified.";
    private static (bool, string) EvaluateSettings(ArchiveCategory category)
    {
        if (!HostEnvironment.IsLinux && !HostEnvironment.IsWindows) return (false, "Settings restore is not available on this platform.");
        var file = category.Files.SingleOrDefault(f => f.Role == "portable-settings");
        if (category.Version != 1 || file is null) return (false, "This backup has no restorable settings payload.");
        return (true, BraveSettingsRestore.RestrictedPlatform
            ? "Replaces the bookmark bar settings in this profile's Preferences. Brave protects the homepage and startup settings on this platform, so they are not changed."
            : "Replaces the seven backed-up settings (homepage, startup and bookmark bar) in this profile's Preferences. Settings the backup does not have are removed; everything else is unchanged.");
    }
    private static (bool, string) EvaluateExtensions(ArchiveCategory category)
    {
        if (!BraveExtensionsRestore.IsSupportedHost) return (false, "Extension data restore is not validated on this platform yet.");
        if (category.Version != 1 || !category.Files.Any(f => f.Role == "extension-inventory")) return (false, "This backup has no restorable extension inventory.");
        return (true, "Replaces the stored data of backed-up extensions that are already installed in this profile (Local and Sync Extension Settings). Extensions that are not installed are skipped; package files are not restored.");
    }
    private static (bool, string) Evaluate(ArchiveCategory category)
    {
        if (category.Id == BraveSettingsRestore.CategoryId) return EvaluateSettings(category);
        if (category.Id == BraveExtensionsRestore.CategoryId) return EvaluateExtensions(category);
        if (category.Id == "passwords" && category.Files.Any(f => f.Role == "portable-passwords"))
            return (false, "Brave encrypts saved passwords with a key tied to the destination profile, so they are imported by Brave itself: use \"Export passwords as CSV\" and import the file in Brave's password manager.");
        if (category.Id == "sessions") return (false, "Brave's own session files cannot be written back safely. Use \"Export tabs as bookmarks file\" and import it in Brave (Bookmarks → Import) to reopen the tabs.");
        if (category.Id == "tabmanagerplus") return (false, "Saved windows are restored through Tab Manager Plus itself: use \"Export saved windows file\" and import the file in the extension (Options → Import).");
        if (category.Id != "bookmarks")
            return (false, (category.Id == "passwords" ? PasswordRepresentation(category) + " " : string.Empty) +
                           "Restore writer and compatibility checks are not enabled yet. Included data can be inspected only.");
        if (!HostEnvironment.IsLinux) return (false, "Bookmarks restore is not validated on this platform yet.");
        var file = category.Files.SingleOrDefault(f => f.Role == "native-source");
        if (category.Version != 1 || file is null) return (false, "This backup has no restorable native bookmarks snapshot.");
        if (file.Length > BraveBookmarksRestore.MaximumBytes) return (false, "The bookmarks snapshot exceeds the 64 MiB restore limit.");
        return (true, "Replaces this profile's Bookmarks file with the backed-up one. Other data is unchanged.");
    }
}
/// <summary>One archived source profile with independent selection and explicit destination mapping.</summary>
public partial class RestoreProfileChoice : ViewModelBase
{
    private readonly Action _changed;
    public Guid SourceId { get; }
    public string Name { get; }
    public RestoreCategoryChoice[] Categories { get; }
    public IReadOnlyList<RestoreTargetInstallation> TargetInstallations { get; }
    public RestoreTargetProfile[] TargetProfiles => SelectedInstallation?.Profiles ?? [];
    public string DestinationPath
    {
        get { try { return SelectedProfile?.FullPath ?? "No destination selected."; } catch { return "Invalid destination path."; } }
    }
    public bool HasSupportedCategories => Categories.Any(category => category.IsSupported);
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private RestoreTargetInstallation? _selectedInstallation;
    [ObservableProperty] private RestoreTargetProfile? _selectedProfile;
    [ObservableProperty] private string _checkResult = "Not checked. Choose a destination and use Recheck.";

    public RestoreProfileChoice(ArchiveProfile source, IReadOnlyList<RestoreTargetInstallation> targets, Action changed)
    {
        SourceId = source.Id; Name = source.DisplayName + " (" + source.DirectoryName + ")";
        Categories = source.Categories.Select(category => new RestoreCategoryChoice(category, changed)).ToArray();
        TargetInstallations = targets; _changed = changed;
        // Restore targets the installation selected in the sidebar; with one candidate there is nothing to choose.
        if (targets.Count == 1) _selectedInstallation = targets[0];
    }
    partial void OnIsSelectedChanged(bool value) => _changed();
    partial void OnSelectedInstallationChanged(RestoreTargetInstallation? value)
    {
        SelectedProfile = null; OnPropertyChanged(nameof(TargetProfiles)); _changed();
    }
    partial void OnSelectedProfileChanged(RestoreTargetProfile? value)
    {
        OnPropertyChanged(nameof(DestinationPath)); _changed();
    }
    /// <summary>Selects every category that has a tested restore writer; unsupported categories stay unselected.</summary>
    [RelayCommand] private void SelectAllSupported() { foreach (var category in Categories) category.IsSelected = category.IsSupported; }
    /// <summary>Clears this profile's category choices.</summary>
    [RelayCommand] private void ClearCategories() { foreach (var category in Categories) category.IsSelected = false; }
}
/// <summary>Frozen restore selection: archive profile identity, display labels and the exact destination metadata.</summary>
/// <summary>Groups source profiles by archived installation, preserving archive-local identity.</summary>
public sealed record RestoreSourceGroup(string Name, RestoreProfileChoice[] Profiles);

/// <summary>Builds a write-free restore plan and rechecks target metadata/process state without enabling execution.</summary>
public partial class RestorePlanningViewModel : ViewModelBase, IDisposable
{
    private RestoreTargetInstallation[] _targets = [];
    private ArchiveManifest? _manifest;
    private string _sourcePath = string.Empty;
    private CancellationTokenSource? _checking;
    private long _revision;
    private bool _disposed;
    public ObservableCollection<RestoreSourceGroup> Groups { get; } = [];
    public Func<BraveAppInfo, ProcessPresence>? ObserveBrowserState { get; set; }
    /// <summary>Every detected destination profile, for recognising the targets of a persisted restore.</summary>
    internal IReadOnlyList<(BraveAppInfo, BraveProfileInfo)> DetectedProfiles => _targets.SelectMany(i => i.Profiles.Select(p => (i.Info, p.Info))).ToArray();
    /// <summary>One probe covering every detected installation: running if any is, stopped only if all are.</summary>
    internal Func<ProcessPresence>? CombinedObserver()
    {
        var observer = ObserveBrowserState; if (observer is null) return null;
        var installations = _targets.Select(t => t.Info).ToArray();
        return () => { var states = installations.Select(observer).ToArray();
            return states.Contains(ProcessPresence.Running) ? ProcessPresence.Running : states.All(s => s == ProcessPresence.Stopped) ? ProcessPresence.Stopped : ProcessPresence.Unknown; };
    }
    public bool HasSource => _manifest is not null;
    /// <summary>Name of the destination installation (the one selected in the sidebar), or empty when none is available.</summary>
    public string DestinationInstallationName => _targets.Length == 1 ? _targets[0].Name : string.Empty;
    /// <summary>True when the backup holds several installations and the user must choose which one to restore from.</summary>
    public bool HasMultipleGroups => Groups.Count > 1;
    /// <summary>The backed-up installation whose profiles are shown; deselects profiles of the others when it changes.</summary>
    [ObservableProperty] private RestoreSourceGroup? _selectedGroup;
    /// <summary>The groups the plan currently shows: only the chosen backed-up installation.</summary>
    public IReadOnlyList<RestoreSourceGroup> VisibleGroups => SelectedGroup is null ? [] : [SelectedGroup];
    partial void OnSelectedGroupChanged(RestoreSourceGroup? value)
    {
        foreach (var group in Groups.Where(g => !ReferenceEquals(g, value))) foreach (var profile in group.Profiles) profile.IsSelected = false;
        OnPropertyChanged(nameof(VisibleGroups)); Notify();
    }
    /// <summary>Full path of the validated source archive, or empty when none is loaded.</summary>
    public string SourcePath => _sourcePath;
    /// <summary>What a restore will replace: each selected backed-up profile, its destination profile and the categories chosen.</summary>
    public string Overview => string.Join("\n", Profiles.Where(p => p.IsSelected).Select(p =>
        p.Name + " → " + (p.SelectedProfile?.Name ?? "choose a profile") + ": " +
        (p.Categories.Any(c => c.IsSelected) ? string.Join(", ", p.Categories.Where(c => c.IsSelected).Select(c => c.Id)) : "no data selected")));
    public string PlanSummary => string.Join("\n", Profiles.Where(p => p.IsSelected).Select(p =>
        p.Name + " → " + p.DestinationPath + "\n" + p.CheckResult));
    public string Availability
    {
        get
        {
            var selected = Profiles.Where(p => p.IsSelected).ToArray();
            if (!HasSource) return "Validate a backup to choose sources and destinations.";
            if (selected.Length == 0) return "Select at least one backed-up profile. Nothing is selected automatically.";
            if (selected.Any(p => p.SelectedInstallation is null || p.SelectedProfile is null)) return "Choose a destination installation and profile for every selected source.";
            if (selected.Any(p => !p.TargetInstallations.Any(t => ReferenceEquals(t, p.SelectedInstallation)) ||
                                  !p.TargetProfiles.Any(t => ReferenceEquals(t, p.SelectedProfile)))) return "A destination is no longer part of the discovered profile inventory. Choose it again.";
            try
            {
                if (selected.Select(p => p.SelectedProfile!.FullPath).Distinct(PathComparer).Count() != selected.Length)
                    return "Two source profiles cannot use the same destination. Choose different profiles.";
            }
            catch { return "A destination path is invalid."; }
            if (!selected.Any(p => p.HasSupportedCategories))
                return "None of the selected profiles has data that can be restored yet. Only Bookmarks, Settings and Extensions data can be restored today.";
            if (selected.Any(p => !p.Categories.Any(c => c.IsSelected)))
                return "Select at least one supported data category for every selected profile. Unsupported categories cannot be restored yet.";
            if (IsChecking || selected.Any(p => !p.CheckResult.StartsWith("Closed", StringComparison.Ordinal)))
                return "Use Recheck: every destination must be Closed before restoring.";
            return ReadyText;
        }
    }
    public const string ReadyText = "Ready to restore.";
    /// <summary>True when selection, mapping, categories and the latest browser check allow a restore review.</summary>
    public bool IsReadyForReview => Availability == ReadyText;
    /// <summary>Freezes selected, supported, mapped bookmark restores for review; later UI changes do not alter the result.</summary>
    public IReadOnlyList<RestorePlannedItem> FreezeSelection() => !IsReadyForReview ? [] :
        Groups.SelectMany(group => group.Profiles.Where(p => p.IsSelected && p.Categories.Any(c => c.IsSelected && c.IsSupported))
            .Select(p => new RestorePlannedItem(p.SourceId, p.Name, p.SelectedInstallation!.Name, p.SelectedProfile!.Name,
                p.SelectedInstallation.Info, p.SelectedProfile.Info, p.Categories.Where(c => c.IsSelected && c.IsSupported).Select(c => c.Id).ToArray()))).ToArray();
    /// <summary>The selected archived profiles whose backup holds Tab Manager Plus saved windows (they are exported, not restored by the engine).</summary>
    public IReadOnlyList<RestoreProfileChoice> SavedWindowSources => Profiles.Where(p => p.IsSelected && p.Categories.Any(c => c.Id == "tabmanagerplus" && c.HasPayload)).ToArray();
    /// <summary>The selected archived profiles whose backup holds a portable session.</summary>
    public IReadOnlyList<RestoreProfileChoice> SessionSources => Profiles.Where(p => p.IsSelected && p.Categories.Any(c => c.HasSessionPayload)).ToArray();
    /// <summary>The selected archived profiles whose backup holds the protected portable password payload.</summary>
    public IReadOnlyList<RestoreProfileChoice> PasswordSources => Profiles.Where(p => p.IsSelected && p.Categories.Any(c => c.HasPasswordPayload)).ToArray();
    private IEnumerable<RestoreProfileChoice> Profiles => Groups.SelectMany(g => g.Profiles);
    private static StringComparer PathComparer => HostEnvironment.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    [ObservableProperty] private bool _isChecking;

    /// <summary>Replaces discovered target metadata and clears mappings rather than silently remapping across rediscovery.</summary>
    public void SetTargets(IEnumerable<RestoreTargetInstallation> targets)
    {
        _targets = targets.ToArray();
        OnPropertyChanged(nameof(DestinationInstallationName));
        if (_manifest is { } source) Load(source, _sourcePath);
    }
    /// <summary>Loads independent source choices; archive names never select a destination.</summary>
    public void Load(ArchiveManifest manifest, string sourcePath)
    {
        Reset(); _manifest = manifest; _sourcePath = sourcePath;
        foreach (var installation in manifest.Installations)
            Groups.Add(new($"{installation.Product} {installation.Channel} — {installation.BrowserVersion}",
                installation.Profiles.Select(p => new RestoreProfileChoice(p, _targets, Changed)).ToArray()));
        SelectedGroup = Groups.FirstOrDefault();
        OnPropertyChanged(nameof(HasMultipleGroups));
        Notify();
    }
    private void Changed()
    {
        ++_revision; _checking?.Cancel(); IsChecking = false;
        foreach (var profile in Profiles) profile.CheckResult = "Not checked. Use Recheck after changing the plan.";
        Notify();
    }
    private void Notify()
    {
        OnPropertyChanged(nameof(HasSource)); OnPropertyChanged(nameof(Availability)); OnPropertyChanged(nameof(IsReadyForReview)); OnPropertyChanged(nameof(PlanSummary)); OnPropertyChanged(nameof(Overview));
        RecheckCommand.NotifyCanExecuteChanged();
    }
    partial void OnIsCheckingChanged(bool value) => RecheckCommand.NotifyCanExecuteChanged();
    private bool CanRecheck() => !_disposed && !IsChecking && Profiles.Any(p => p.IsSelected && p.SelectedProfile is not null);
    /// <summary>Checks frozen mapping identities, directory access and conservative host-wide Brave status off the UI thread.</summary>
    [RelayCommand(CanExecute = nameof(CanRecheck))]
    public async Task RecheckAsync()
    {
        if (!CanRecheck()) return;
        _checking?.Cancel(); using var cancellation = new CancellationTokenSource(); _checking = cancellation;
        var revision = ++_revision; var source = _sourcePath; var observer = ObserveBrowserState;
        var requests = Profiles.Where(p => p.IsSelected).Select(p => (Row: p, App: p.SelectedInstallation, Profile: p.SelectedProfile)).ToArray();
        IsChecking = true;
        try
        {
            var results = await Task.Run(() => requests.Select(request =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (request.App is null || request.Profile is null) return "No destination selected.";
                if (!_targets.Any(t => ReferenceEquals(t, request.App)) || !request.App.Profiles.Any(p => ReferenceEquals(p, request.Profile)))
                    return "Invalid destination mapping.";
                try
                {
                    BraveRestoreTargetGuard.Validate(request.App.Info, request.Profile.Info, source, cancellation.Token);
                    var presence = observer?.Invoke(request.App.Info) ?? ProcessPresenceProbe.Observe(["brave"], cancellation.Token);
                    return presence switch
                    {
                        ProcessPresence.Stopped => "Closed (no Brave process observed). Target directory is readable; write compatibility is not established.",
                        ProcessPresence.Running => "Running. Close Brave manually before restoration.",
                        _ => "Unable to verify. Restoration must stay blocked."
                    };
                }
                catch (OperationCanceledException) { throw; }
                catch { return "Unable to verify target path, access or browser status. Restoration must stay blocked."; }
            }).ToArray(), cancellation.Token);
            if (_disposed || revision != _revision) return;
            for (var index = 0; index < requests.Length; index++) requests[index].Row.CheckResult = results[index];
            Notify();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_checking, cancellation)) _checking = null;
            if (!_disposed && revision == _revision) IsChecking = false;
        }
    }
    /// <summary>Selects only archived source profiles, independently of all live backup selections.</summary>
    [RelayCommand] private void SelectAllProfiles() { foreach (var profile in Profiles) profile.IsSelected = true; }
    /// <summary>Clears archived source selection without modifying browser data.</summary>
    [RelayCommand] private void ClearProfiles() { foreach (var profile in Profiles) profile.IsSelected = false; }
    /// <summary>Invalidates pending checks and releases the inspected source and all mappings.</summary>
    public void Reset()
    {
        ++_revision; _checking?.Cancel(); _checking = null; IsChecking = false;
        Groups.Clear(); _manifest = null; _sourcePath = string.Empty; Notify();
    }
    public void Dispose() { if (_disposed) return; Reset(); _disposed = true; ObserveBrowserState = null; _targets = []; }
}
