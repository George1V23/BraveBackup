using BraveBackup.Core.Portable;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Passwords.Restore;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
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
    public bool IsSupported { get; private set; }
    public string SupportReason { get; private set; }
    /// <summary>Applies what Recheck found for the mapped destination; an unsupported category is also deselected.</summary>
    internal void SetCompatibility(bool supported, string reason)
    {
        IsSupported = supported; SupportReason = reason;
        OnPropertyChanged(nameof(IsSupported)); OnPropertyChanged(nameof(SupportReason));
        if (!supported) IsSelected = false;
    }
    /// <summary>Selecting an unsupported category is ignored; selection never touches browser files.</summary>
    public bool IsSelected
    {
        get => _selected;
        set { value &= IsSupported; if (_selected == value) return; _selected = value; OnPropertyChanged(); _changed?.Invoke(); }
    }
    public RestoreCategoryChoice(ArchiveCategory category, Action? changed = null)
    {
        Id = category.Id; _changed = changed;
        Name = category.Id switch
        {
            "bookmarks" => "Bookmarks", "settings" => "Settings", "extensions" => "Extensions", "sessions" => "Sessions",
            "tabmanagerplus" => "Tab Manager Plus", "passwords" => "Passwords", _ => category.Id + " (v" + category.Version + ")"
        };
        (IsSupported, SupportReason) = Evaluate(category);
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
    private static (bool, string) Evaluate(ArchiveCategory category)
    {
        if (category.Id == BraveSettingsRestore.CategoryId) return EvaluateSettings(category);
        // These four are verified against the real destination by Recheck; until then (and off Linux) they cannot be selected.
        if (category.Id is "extensions" or "sessions" or "tabmanagerplus" or "passwords")
        {
            if (!HostEnvironment.IsLinux) return (false, "Restoring this category is available on Linux only.");
            return (false, category.Id switch
            {
                "extensions" => "Use Recheck to find existing Local stores for matching registered extensions.",
                "sessions" => "Use Recheck to look for an existing supported native Session file.",
                "tabmanagerplus" => "Use Recheck to verify an existing Tab Manager Plus 7.0.0 Local store.",
                _ => PasswordRestorePreview.Describe(category)
            });
        }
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
    [ObservableProperty] private string _extensionCheckResult = string.Empty;
    [ObservableProperty] private string _sessionCheckResult = string.Empty;
    [ObservableProperty] private string _tabManagerPlusCheckResult = string.Empty;
    [ObservableProperty] private string _passwordVerificationInstructions = string.Empty;
    [ObservableProperty] private string _passwordCheckResult = string.Empty;
    private ArchiveInstallation? _sourceInstallation;
    internal bool _inspectedSource;
    internal PasswordRestoreChallenge? PasswordChallenge { get; private set; }
    internal PasswordRestoreSelection? PasswordTarget { get; private set; }
    internal bool HasPortableProfilePasswords { get; set; }
    internal IReadOnlyList<ExtensionLocalRestoreSelection> ExtensionTargets { get; private set; } = [];
    internal NativeSessionRestoreSelection? SessionTarget { get; private set; }
    internal TabManagerPlusRestoreSelection? TabManagerPlusTarget { get; private set; }
    /// <summary>Whether the direct restores can be checked for the chosen destination: an inspected backup on a host that supports them. Brave type and version are shown, not required.</summary>
    internal bool IsCompatibleDestination => _inspectedSource && _sourceInstallation is { } source && SelectedInstallation?.Info is { } target && BraveProfileRestorePlan.IsCompatible(source, target);
    public bool CanVerifyPasswords => HasPortableProfilePasswords && IsCompatibleDestination && SelectedProfile is not null;
    public string PasswordVerificationButton => PasswordChallenge is null ? "Generate temporary login" : "Generate a new temporary login";
    /// <summary>Remembers which backed-up installation this profile came from and preselects the installed Brave of the same type, when there is exactly one.</summary>
    internal void SetSourceCompatibility(ArchiveInstallation installation)
    {
        _sourceInstallation = installation;
        if (SelectedInstallation is null)
        {
            var same = TargetInstallations.Where(t => t.Info.Product.ToString() == installation.Product && t.Info.Channel.ToString() == installation.Channel).ToArray();
            if (same.Length == 1) SelectedInstallation = same[0];
        }
        OnPropertyChanged(nameof(InstallationNote));
    }
    /// <summary>
    /// Information (never a block) when the chosen installed Brave differs from the one the backup came from: another type (Brave / Brave Origin,
    /// Stable / Beta / Nightly) or another version. The user may restore into any installed Brave; each category verifies the files it writes.
    /// </summary>
    public string InstallationNote
    {
        get
        {
            if (_sourceInstallation is not { } source || SelectedInstallation?.Info is not { } target) return string.Empty;
            var sameType = target.Product.ToString() == source.Product && target.Channel.ToString() == source.Channel;
            if (!sameType) return $"Different Brave type: the backup is from {source.Product} {source.Channel} {source.BrowserVersion}; the destination is {target.Product} {target.Channel} {target.Version}.";
            return target.Version == source.BrowserVersion ? string.Empty : $"Different version: the backup is from {source.BrowserVersion}, the destination is {target.Version}.";
        }
    }

    /// <summary>Applies the evidence of the latest Recheck; a category without a verified destination cannot be selected.</summary>
    internal void ApplyExtensionCheck(string description, IReadOnlyList<ExtensionLocalRestoreSelection> targets)
    {
        ExtensionCheckResult = description; ExtensionTargets = targets;
        Category("extensions")?.SetCompatibility(targets.Count != 0, targets.Count != 0
            ? $"Restore the {targets.Count} compatible Local store(s) shown in Recheck. Review lists each directory."
            : "Use Recheck to find existing Local stores for matching registered extensions.");
        OnPropertyChanged(nameof(HasSupportedCategories));
    }
    internal void ApplySessionCheck(string description, NativeSessionRestoreSelection? target)
    {
        SessionCheckResult = description; SessionTarget = target;
        Category("sessions")?.SetCompatibility(target is not null, target is not null ? "Replaces the newest supported persisted native Session file." : "Use Recheck to look for an existing supported native Session file.");
        OnPropertyChanged(nameof(HasSupportedCategories));
    }
    internal void ApplyTabManagerPlusCheck(string description, TabManagerPlusRestoreSelection? target)
    {
        TabManagerPlusCheckResult = description; TabManagerPlusTarget = target;
        Category("tabmanagerplus")?.SetCompatibility(target is not null, target is not null ? "Replaces the saved-window collection in the existing Tab Manager Plus Local store." : "Use Recheck to verify an existing Tab Manager Plus 7.0.0 Local store.");
        OnPropertyChanged(nameof(HasSupportedCategories));
    }
    internal void ApplyPasswordCheck(string description, PasswordRestoreSelection? target)
    {
        PasswordCheckResult = description; PasswordTarget = target;
        if (HasPortableProfilePasswords && Category("passwords") is { } category)
            category.SetCompatibility(target is not null, target is not null ? "Replace saved logins in the verified local profile store (needs the encrypted safety backup)." : "Verify the destination with a temporary login to enable password restore.");
        OnPropertyChanged(nameof(HasSupportedCategories));
    }
    private RestoreCategoryChoice? Category(string id) => Categories.SingleOrDefault(c => c.Id == id);

    /// <summary>Creates new synthetic verification values for the mapped destination only.</summary>
    [RelayCommand]
    private void GeneratePasswordVerification()
    {
        if (!CanVerifyPasswords) return;
        var replacing = PasswordVerificationInstructions.Length != 0;
        PasswordChallenge = new();
        OnPropertyChanged(nameof(PasswordVerificationButton));
        PasswordVerificationInstructions =
            "Use a profile outside a Brave Sync chain. Open the mapped profile as usual and add this temporary login in Brave Password Manager. " +
            "Close Brave completely, then choose Recheck. If you cancel, remove the temporary login in Brave.\n\n" +
            (replacing ? "Remove the previous temporary login in Brave.\n\n" : string.Empty) +
            $"Website  {PasswordRestoreChallenge.Site}\nUsername  {PasswordChallenge.Username}\nPassword  {PasswordChallenge.Password}";
        _changed();
    }
    internal void ClearPasswordVerification(bool keepCleanupDetails)
    {
        var challenge = PasswordChallenge; PasswordChallenge = null;
        OnPropertyChanged(nameof(PasswordVerificationButton));
        if (!keepCleanupDetails) PasswordVerificationInstructions = string.Empty;
        else if (challenge is not null)
            PasswordVerificationInstructions = "Remove the temporary login that rollback restored in Brave Password Manager.\n\n" +
                $"Website  {PasswordRestoreChallenge.Site}\nUsername  {challenge.Username}";
        ApplyPasswordCheck(string.Empty, null);
    }

    /// <param name="changed">Raised when the mapping changes; it invalidates every check.</param>
    /// <param name="categoriesChanged">Raised when a category is ticked or cleared; ticking what Recheck verified must not discard that evidence.</param>
    public RestoreProfileChoice(ArchiveProfile source, IReadOnlyList<RestoreTargetInstallation> targets, Action changed, Action? categoriesChanged = null)
    {
        SourceId = source.Id; Name = source.DisplayName + " (" + source.DirectoryName + ")";
        Categories = source.Categories.Select(category => new RestoreCategoryChoice(category, categoriesChanged ?? changed)).ToArray();
        TargetInstallations = targets; _changed = changed;
        // Restore targets the installation selected in the sidebar; with one candidate there is nothing to choose.
        if (targets.Count == 1) _selectedInstallation = targets[0];
    }
    partial void OnIsSelectedChanged(bool value) => _changed();
    partial void OnSelectedInstallationChanged(RestoreTargetInstallation? value)
    {
        SelectedProfile = null; OnPropertyChanged(nameof(TargetProfiles)); OnPropertyChanged(nameof(CanVerifyPasswords)); OnPropertyChanged(nameof(InstallationNote)); _changed();
    }
    partial void OnSelectedProfileChanged(RestoreTargetProfile? value)
    {
        ClearPasswordVerification(keepCleanupDetails: false);
        OnPropertyChanged(nameof(CanVerifyPasswords)); OnPropertyChanged(nameof(DestinationPath)); _changed();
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
    private IReadOnlyDictionary<Guid, ArchivedExtensionInventory> _extensions = new Dictionary<Guid, ArchivedExtensionInventory>();
    private IReadOnlyDictionary<Guid, ArchivedSessionInventory> _sessions = new Dictionary<Guid, ArchivedSessionInventory>();
    private IReadOnlyDictionary<Guid, ArchivedPasswordInventory> _passwords = new Dictionary<Guid, ArchivedPasswordInventory>();
    private bool _inspected;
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
    public string DestinationInstallationName => _targets.Length == 1 ? _targets[0].Name
        : string.Join(", ", Profiles.Where(p => p.IsSelected && p.SelectedInstallation is not null).Select(p => p.SelectedInstallation!.Name).Distinct());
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
            if (selected.Any(p => p.Categories.Any(c => c.Id == "tabmanagerplus" && c.IsSelected) && p.Categories.Any(c => c.Id == "extensions" && c.IsSelected) &&
                                  p.ExtensionTargets.Any(e => e.Id == BraveTabManagerPlusLocalRestore.ExtensionId)))
                return "Extensions and Tab Manager Plus target the same Local store. Clear one of these categories for that profile.";
            if (!selected.Any(p => p.HasSupportedCategories))
                return "None of the selected profiles has data that can be restored yet. Use Recheck to verify the destination for Sessions, Extensions, Tab Manager Plus and Passwords.";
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
                p.SelectedInstallation.Info, p.SelectedProfile.Info, p.Categories.Where(c => c.IsSelected && c.IsSupported).Select(c => c.Id).ToArray(), SelectionsFor(p)))).ToArray();
    /// <summary>The verified destination evidence for the direct restores, or null when only Bookmarks and Settings are chosen.</summary>
    private static BraveRestoreSelections? SelectionsFor(RestoreProfileChoice p)
    {
        bool On(string id) => p.Categories.Any(c => c.Id == id && c.IsSelected && c.IsSupported);
        if (!On("extensions") && !On("sessions") && !On("tabmanagerplus") && !On("passwords")) return null;
        return BraveRestoreSelections.Of(On("extensions") ? p.ExtensionTargets : [], On("sessions") ? p.SessionTarget : null,
            On("tabmanagerplus") ? p.TabManagerPlusTarget : null, On("passwords") ? p.PasswordTarget : null);
    }
    /// <summary>Clears the temporary password-verification logins once a restore ended (kept visible after rollback so the user can remove them).</summary>
    internal void FinishPasswordVerification(IEnumerable<Guid> sources, bool restored)
    {
        var ids = sources.ToHashSet();
        foreach (var row in Profiles.Where(profile => ids.Contains(profile.SourceId))) row.ClearPasswordVerification(keepCleanupDetails: !restored);
    }
    private IEnumerable<RestoreProfileChoice> Profiles => Groups.SelectMany(g => g.Profiles);
    private static StringComparer PathComparer => HostEnvironment.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    [ObservableProperty] private bool _isChecking;

    /// <summary>Replaces discovered target metadata and clears mappings rather than silently remapping across rediscovery.</summary>
    public void SetTargets(IEnumerable<RestoreTargetInstallation> targets)
    {
        _targets = targets.ToArray();
        OnPropertyChanged(nameof(DestinationInstallationName));
        if (_manifest is { } source) LoadCore(source, _sourcePath, _extensions, _sessions, _passwords, _inspected);
    }
    /// <summary>Loads independent source choices; archive names never select a destination.</summary>
    public void Load(ArchiveManifest manifest, string sourcePath) => LoadCore(manifest, sourcePath, null, null, null, false);
    /// <summary>Loads a validated inspection, including the extension, session and password inventories the direct restores are checked against.</summary>
    internal void LoadInspected(BraveArchiveInspectionResult inspection)
    {
        if (inspection.Manifest is { } manifest) LoadCore(manifest, inspection.SourcePath, inspection.ExtensionInventories, inspection.Sessions, inspection.Passwords, true);
    }
    private void LoadCore(ArchiveManifest manifest, string sourcePath, IReadOnlyDictionary<Guid, ArchivedExtensionInventory>? extensions,
        IReadOnlyDictionary<Guid, ArchivedSessionInventory>? sessions, IReadOnlyDictionary<Guid, ArchivedPasswordInventory>? passwords, bool inspected)
    {
        Reset(); _manifest = manifest; _sourcePath = sourcePath; _inspected = inspected;
        if (extensions is not null) _extensions = extensions;
        if (sessions is not null) _sessions = sessions;
        if (passwords is not null) _passwords = passwords;
        foreach (var installation in manifest.Installations)
            Groups.Add(new($"{installation.Product} {installation.Channel} — {installation.BrowserVersion}",
                installation.Profiles.Select(p =>
                {
                    var choice = new RestoreProfileChoice(p, _targets, Changed, Notify)
                    { HasPortableProfilePasswords = _passwords.GetValueOrDefault(p.Id) is ArchivedPasswordInventory.Portable { Stores: [{ Kind: PortablePasswordStoreKind.Profile }] } };
                    choice._inspectedSource = inspected;
                    choice.SetSourceCompatibility(installation);
                    choice.ApplyPasswordCheck(string.Empty, null);
                    return choice;
                }).ToArray()));
        SelectedGroup = Groups.FirstOrDefault();
        OnPropertyChanged(nameof(HasMultipleGroups));
        Notify();
    }
    private void Changed()
    {
        ++_revision; _checking?.Cancel(); IsChecking = false;
        foreach (var profile in Profiles)
        {
            profile.CheckResult = "Not checked. Use Recheck after changing the plan.";
            profile.ApplyExtensionCheck(string.Empty, []); profile.ApplySessionCheck(string.Empty, null);
            profile.ApplyTabManagerPlusCheck(string.Empty, null); profile.ApplyPasswordCheck(string.Empty, null);
        }
        Notify();
    }
    private void Notify()
    {
        OnPropertyChanged(nameof(DestinationInstallationName)); OnPropertyChanged(nameof(HasSource)); OnPropertyChanged(nameof(Availability)); OnPropertyChanged(nameof(IsReadyForReview)); OnPropertyChanged(nameof(PlanSummary)); OnPropertyChanged(nameof(Overview));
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
        var requests = Profiles.Where(p => p.IsSelected).Select(p =>
            (Row: p, App: p.SelectedInstallation, Profile: p.SelectedProfile,
                Extensions: _extensions.GetValueOrDefault(p.SourceId), Sessions: _sessions.GetValueOrDefault(p.SourceId),
                HasTabManagerPlus: p.Categories.Any(c => c.Id == "tabmanagerplus"), PasswordChallenge: p.PasswordChallenge,
                Compatible: p.IsCompatibleDestination)).ToArray();
        IsChecking = true;
        foreach (var request in requests)
        {
            request.Row.ApplyExtensionCheck(string.Empty, []); request.Row.ApplySessionCheck(string.Empty, null);
            request.Row.ApplyTabManagerPlusCheck(string.Empty, null); request.Row.ApplyPasswordCheck(string.Empty, null);
        }
        try
        {
            var none = (Extension: RestoreCategoryChecks.ExtensionCheck.Empty, Session: RestoreCategoryChecks.SessionCheck.Empty,
                TabManagerPlus: RestoreCategoryChecks.TabManagerPlusCheck.Empty, Password: RestoreCategoryChecks.PasswordCheck.Empty);
            var results = await Task.Run(() => requests.Select(request =>
            {
                var token = cancellation.Token;
                token.ThrowIfCancellationRequested();
                if (request.App is null || request.Profile is null) return ("No destination selected.", none);
                if (!_targets.Any(t => ReferenceEquals(t, request.App)) || !request.App.Profiles.Any(p => ReferenceEquals(p, request.Profile)))
                    return ("Invalid destination mapping.", none);
                try
                {
                    var path = BraveRestoreTargetGuard.Validate(request.App.Info, request.Profile.Info, source, token);
                    ProcessPresence Observe() => observer?.Invoke(request.App.Info) ?? ProcessPresenceProbe.Observe(["brave"], token);
                    var presence = Observe();
                    if (presence == ProcessPresence.Running) return ("Running. Close Brave manually before restoration.", none);
                    if (presence != ProcessPresence.Stopped) return ("Unable to verify. Restoration must stay blocked.", none);
                    var checks = (Extension: RestoreCategoryChecks.CompareExtensions(path, request.Extensions, request.Compatible, token),
                        Session: RestoreCategoryChecks.CheckSessions(path, request.Sessions, request.Compatible, token),
                        TabManagerPlus: RestoreCategoryChecks.CheckTabManagerPlus(path, request.HasTabManagerPlus, request.Compatible, token),
                        Password: RestoreCategoryChecks.CheckPasswords(path, request.PasswordChallenge, request.Compatible, token));
                    if ((request.Extensions is not null || checks.Session.Target is not null || checks.TabManagerPlus.Target is not null || request.PasswordChallenge is not null) &&
                        request.Compatible && Observe() != ProcessPresence.Stopped)
                        return ("Unable to verify that Brave stayed closed. Run Recheck again.", none);
                    return ("Closed (no Brave process observed). Target directory is readable; write compatibility is not established.", checks);
                }
                catch (OperationCanceledException) { throw; }
                catch { return ("Unable to verify target path, access or browser status. Restoration must stay blocked.", none); }
            }).ToArray(), cancellation.Token);
            if (_disposed || revision != _revision) return;
            for (var index = 0; index < requests.Length; index++)
            {
                var (result, checks) = results[index];
                var row = requests[index].Row;
                row.CheckResult = result;
                row.ApplyExtensionCheck(checks.Extension.Description, checks.Extension.Targets);
                row.ApplySessionCheck(checks.Session.Description, checks.Session.Target);
                row.ApplyTabManagerPlusCheck(checks.TabManagerPlus.Description, checks.TabManagerPlus.Target);
                row.ApplyPasswordCheck(checks.Password.Description, checks.Password.Target);
            }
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
