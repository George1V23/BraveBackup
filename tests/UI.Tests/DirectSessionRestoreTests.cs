using BraveBackup.Application.Restore;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Processes;
using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

/// <summary>
/// Sessions restore from the Restore tab end to end: Recheck verifies the destination, the reviewed plan replaces only the newest native Session
/// file, a changed destination after review is refused, and rollback returns the exact original. Real engine and files; Brave is not run.
/// </summary>
public sealed class DirectSessionRestoreTests : IDisposable
{
    private const string Version = "1.96.61";
    private const string ArchivePassword = "synthetic-archive-key";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "DirectSession_" + Guid.NewGuid().ToString("N"));
    private static byte[] Archived => TestSupport.SyntheticFixtures.Session("Session_10");
    private static byte[] Original => TestSupport.SyntheticFixtures.Session("Session.empty-v3.bin");
    private ProcessPresence _presence = ProcessPresence.Stopped;

    private sealed record Setup(string Archive, string Recovery, BraveAppInfo App, BraveProfileInfo[] Targets, RestorePlanningViewModel Planning, RestoreSafetyOptionsViewModel Safety, RestoreExecutionViewModel Execution);

    private BraveAppInfo Installation(string name) => new(BraveAppChannel.Stable, Version, "synthetic", Path.Combine(_root, name));

    private static BraveProfileInfo Profile(BraveAppInfo app, string name, byte[] snapshot)
    {
        var profile = Path.Combine(app.UserDataDirectory, name);
        var sessions = Directory.CreateDirectory(Path.Combine(profile, "Sessions")).FullName;
        File.WriteAllBytes(Path.Combine(sessions, "Session_10"), snapshot);
        File.WriteAllText(Path.Combine(sessions, "Session_2"), "older session");
        File.WriteAllText(Path.Combine(sessions, "Tabs_30"), "closed tabs");
        return new(name, profile, Path.Combine(profile, "Bookmarks"));
    }
    private static string SessionFile(BraveProfileInfo target) => Path.Combine(target.ProfileDirectory, "Sessions", "Session_10");

    private async Task<Setup> Open(bool includeNative = true, Action<BraveProfileInfo>? prepare = null)
    {
        var source = Installation("source"); var target = Installation("target");
        var sourceProfiles = new[] { Profile(source, "Default", Archived) };
        var targets = new[] { Profile(target, "Default", Original) };
        prepare?.Invoke(targets[0]);
        var archive = Path.Combine(_root, "sessions.bravebackup");
        var recovery = Directory.CreateDirectory(Path.Combine(_root, "recovery")).FullName;
        await BraveArchiveBackup.CreateAsync([new(source, sourceProfiles)], ["sessions"], archive, ArchivePassword, "balanced", [source.UserDataDirectory],
            "synthetic", _ => Task.FromResult(false), null, default, new ExtensionBackupOptions(), new SessionBackupOptions { IncludeNativeFiles = includeNative });

        var planning = new RestorePlanningViewModel();
        planning.SetTargets([new RestoreTargetInstallation(target, targets.Select(p => new RestoreTargetProfile(p)).ToArray())]);
        planning.ObserveBrowserState = _ => _presence;
        planning.LoadInspected(BraveArchiveInspection.Read(archive, ArchivePassword));
        var safety = new RestoreSafetyOptionsViewModel { UseCustomLocation = true, Folder = recovery, Password = "synthetic-safety", Confirmation = "synthetic-safety" };
        var execution = new RestoreExecutionViewModel(planning, safety, () => ArchivePassword, () => { })
        {
            Post = action => action(),
            CreateSession = (archivePath, password, items, folder, safetyPassword, token) =>
                BraveBackup.Backup.Restore.BraveProfileRestoreSession.Create(archivePath, password, items, folder, safetyPassword, () => _presence, token)
        };
        var row = planning.Groups.Single().Profiles.Single();
        row.IsSelected = true; row.SelectedInstallation = Assert.Single(row.TargetInstallations); row.SelectedProfile = row.TargetProfiles[0];
        await planning.RecheckAsync();
        return new(archive, recovery, target, targets, planning, safety, execution);
    }

    [Fact]
    public async Task RecheckEnablesSessionsThenRestoreReplacesOnlyTheNewestSessionFileAndRollbackReturnsTheOriginal()
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(); var row = s.Planning.Groups.Single().Profiles.Single();
        var choice = Assert.Single(row.Categories);
        Assert.True(choice.IsSupported, row.SessionCheckResult); Assert.False(choice.IsSelected);       // verified, but never ticked for the user
        choice.IsSelected = true;
        Assert.Equal(RestoreSafetyOptionsViewModel.ValidText, s.Safety.Validation);
        Assert.Equal(Original, File.ReadAllBytes(SessionFile(s.Targets[0])));
        Assert.Empty(Directory.GetFiles(s.Recovery));                                                // nothing written before the user confirms

        await s.Execution.ReviewCommand.ExecuteAsync(null);
        Assert.True(s.Execution.Phase == RestorePhase.Reviewing, s.Execution.Message);
        Assert.Equal(Original, File.ReadAllBytes(SessionFile(s.Targets[0])));                        // review writes nothing
        await s.Execution.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(RestorePhase.Completed, s.Execution.Phase);
        Assert.Equal(Archived, File.ReadAllBytes(SessionFile(s.Targets[0])));
        Assert.Equal("older session", File.ReadAllText(Path.Combine(s.Targets[0].ProfileDirectory, "Sessions", "Session_2")));
        Assert.Equal("closed tabs", File.ReadAllText(Path.Combine(s.Targets[0].ProfileDirectory, "Sessions", "Tabs_30")));
        Assert.NotEmpty(Directory.GetFiles(s.Recovery, "*.restart.encrypted"));                      // encrypted safety backup: restart rollback is possible

        s.Execution.OfferRollbackCommand.Execute(null);
        await s.Execution.RollBackCommand.ExecuteAsync(null);
        Assert.Equal(RestorePhase.RolledBack, s.Execution.Phase);
        Assert.Equal(Original, File.ReadAllBytes(SessionFile(s.Targets[0])));
    }

    [Theory]
    [InlineData("portable", "portable session only")]
    [InlineData("encrypted", "encrypted session files")]
    [InlineData("malformed", "not a supported complete")]
    [InlineData("ambiguous", "unsafe or ambiguous")]
    public async Task RecheckKeepsUnsupportedArchivesOrDestinationsReadOnly(string condition, string reason)
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(includeNative: condition != "portable", prepare: target =>
        {
            if (condition == "encrypted")
            {
                var encrypted = Directory.CreateDirectory(Path.Combine(target.ProfileDirectory, "Sessions_Encrypted")).FullName;
                File.WriteAllBytes(Path.Combine(encrypted, "Session_12"), TestSupport.SyntheticFixtures.Session("Session.encrypted-header.bin"));
            }
            if (condition == "malformed") File.WriteAllText(SessionFile(target), "invalid");
            if (condition == "ambiguous") File.WriteAllBytes(Path.Combine(target.ProfileDirectory, "Sessions", "Session_010"), Original);
        });
        var row = s.Planning.Groups.Single().Profiles.Single();
        Assert.Contains(reason, row.SessionCheckResult);
        Assert.False(Assert.Single(row.Categories).IsSupported);
        Assert.False(s.Execution.ReviewCommand.CanExecute(null));
        Assert.Empty(Directory.GetFiles(s.Recovery));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmRefusesAChangedSessionFileOrANewerSlotAfterReview(bool newer)
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = await Open(); Assert.Single(s.Planning.Groups.Single().Profiles.Single().Categories).IsSelected = true;
        await s.Execution.ReviewCommand.ExecuteAsync(null);
        var current = SessionFile(s.Targets[0]);
        var edited = newer ? Path.Combine(Path.GetDirectoryName(current)!, "Session_20") : current;
        File.WriteAllBytes(edited, Archived);                                                          // the browser state moved on after review

        await s.Execution.ConfirmCommand.ExecuteAsync(null);

        Assert.NotEqual(RestorePhase.Completed, s.Execution.Phase);
        Assert.Equal(Archived, File.ReadAllBytes(edited));                                            // never overwritten or "fixed"
        if (newer) Assert.Equal(Original, File.ReadAllBytes(current));
        // A newer slot is only noticed when the write is attempted, after the (harmless) safety copy of the untouched state exists.
        if (!newer) Assert.Empty(Directory.GetFiles(s.Recovery, "*.safety.*"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp cleanup */ } }
}
