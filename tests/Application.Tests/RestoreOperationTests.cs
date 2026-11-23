using BraveBackup.Backup.Restore;
using BraveBackup.Application.Restore;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Application.Tests;

/// <summary>
/// The restore state machine without any user interface: real engine, real encrypted safety backup, synthetic archive and profiles.
/// Brave itself is never involved; the process observer is injected.
/// </summary>
public sealed class RestoreOperationTests : IDisposable
{
    private const string SourceJson = """{"roots":{},"version":1,"synthetic":"source-#"}""";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "RestoreOperation_" + Guid.NewGuid().ToString("N"));
    private readonly string _archive, _safetyFolder;
    private ProcessPresence _presence = ProcessPresence.Stopped;
    private int _secretsCleared;
    private RestoreOperation _operation = null!;
    private BraveProfileInfo[] _destination = [];
    private RestorePlannedItem[] _items = [];

    public RestoreOperationTests()
    {
        _archive = Path.Combine(_root, "out", "backup.bravebackup");
        _safetyFolder = Path.Combine(_root, "safety");
        Directory.CreateDirectory(_safetyFolder);
    }

    public void Dispose() { _operation?.Dispose(); Directory.Delete(_root, true); }

    private (BraveAppInfo App, BraveProfileInfo[] Profiles) Browser(string name, string bookmarks)
    {
        var data = Path.Combine(_root, name);
        var profiles = new[] { "Default", "Profile 1" }.Select(directory =>
        {
            var path = Path.Combine(data, directory);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "Bookmarks"), bookmarks.Replace("#", directory));
            File.WriteAllText(Path.Combine(path, "Preferences"), "{}");
            if (OperatingSystem.IsLinux())
                foreach (var file in new[] { "Bookmarks", "Preferences" })
                    File.SetUnixFileMode(Path.Combine(path, file), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return new BraveProfileInfo(directory, path, Path.Combine(path, "Bookmarks"));
        }).ToArray();
        return (new BraveAppInfo(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data), profiles);
    }

    /// <summary>Writes a source archive from two profiles and maps each onto the same-named destination profile.</summary>
    private async Task Setup(string? archivePassword = null, bool withSettings = false)
    {
        var source = Browser("source", SourceJson);
        Directory.CreateDirectory(Path.GetDirectoryName(_archive)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(source.App, source.Profiles)], withSettings ? ["bookmarks", "settings"] : ["bookmarks"], _archive, archivePassword,
            "fast", [source.App.UserDataDirectory], "fixture", _ => Task.FromResult(false), null, default);
        var destination = Browser("destination", """{"roots":{},"version":1,"original":"#"}""");
        _destination = destination.Profiles;
        var manifest = BraveArchiveInspection.Read(_archive, archivePassword).Manifest!;
        var sourceProfiles = manifest.Installations.Single().Profiles;
        _items = sourceProfiles.Select((profile, index) => new RestorePlannedItem(profile.Id, profile.DisplayName, "Brave Stable",
            destination.Profiles[index].ProfileName, destination.App, destination.Profiles[index], withSettings ? ["bookmarks", "settings"] : null)).ToArray();
        _operation = new RestoreOperation(
            (archive, password, items, folder, safety, token) => BraveProfileRestoreSession.Create(archive, password, items, folder, safety, () => _presence, token),
            action => action(), () => _secretsCleared++);
    }

    private Task Review(string? archivePassword = null) => _operation.ReviewAsync(_archive, archivePassword, _items, _safetyFolder, "synthetic-safety");
    private string[] Destinations => _destination.Select(p => File.ReadAllText(p.BookmarksPath)).ToArray();
    private static string Original(string profile) => "{\"roots\":{},\"version\":1,\"original\":\"" + profile + "\"}";
    private void AssertOriginals() => Assert.Equal(new[] { Original("Default"), Original("Profile 1") }, Destinations);

    [Fact]
    public async Task ReviewWritesNothingAndCancellingReturnsToIdle()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        var changes = 0;
        _operation.Changed += () => changes++;
        await Review();
        Assert.Equal(RestorePhase.Reviewing, _operation.Phase);
        Assert.Contains("REPLACES", _operation.ReviewText);
        Assert.Contains(_archive, _operation.ReviewText);
        Assert.Equal(2, _operation.Checklist.Count);
        Assert.All(_operation.Checklist, entry => Assert.False(entry.IsDone));
        Assert.True(changes >= 2, "Creating and Reviewing are both announced.");
        AssertOriginals();
        Assert.Empty(Directory.GetFiles(_safetyFolder));
        _operation.CancelReview();
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
        Assert.Empty(_operation.Checklist);
        Assert.Equal(string.Empty, _operation.ReviewText);
        AssertOriginals();
        Assert.Empty(Directory.GetFiles(_safetyFolder));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("synthetic-archive-key")]
    public async Task ConfirmRestoresThenRollbackRecoversTheOriginalsAndDoneClearsSecrets(string? archivePassword)
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup(archivePassword);
        await Review(archivePassword);
        await _operation.ConfirmAsync();
        Assert.Equal(RestorePhase.Completed, _operation.Phase);
        Assert.Equal(100, _operation.Progress);
        Assert.All(_operation.Checklist, entry => Assert.True(entry.IsDone));
        Assert.All(Destinations, text => Assert.Contains("\"synthetic\":\"source-", text));
        Assert.Contains("Outcome: Completed", _operation.Report);
        Assert.Contains("Files restored: 2 of 2", _operation.Report);
        Assert.DoesNotContain("synthetic-safety", _operation.Report);
        Assert.True(_secretsCleared >= 1, "Secrets are cleared once the result is final.");
        Assert.True(_operation.CanOfferRollback);
        Assert.NotEmpty(Directory.GetFiles(_safetyFolder, "*.safety.encrypted"));

        await _operation.RollBackAsync();
        Assert.Equal(RestorePhase.RolledBack, _operation.Phase);
        AssertOriginals();
        Assert.All(_operation.Checklist, entry => Assert.True(entry.IsDone)); // while rolling back, done means recovered
        Assert.Contains("Outcome: RolledBack", _operation.Report);
        Assert.Null(_operation.SafetyFolder); // a rolled-back run releases its session; the artifacts stay on disk

        _operation.Done();
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
        Assert.Empty(_operation.Checklist);
        Assert.Equal(string.Empty, _operation.Report);
        Assert.NotEmpty(Directory.GetFiles(_safetyFolder, "*.safety.encrypted"));
    }

    private Task ReviewUnprotected() => _operation.ReviewAsync(_archive, null, _items, _safetyFolder, safetyPassword: null);

    [Fact]
    public async Task AutomaticSafetyBackupNeedsNoPasswordAndDoneKeepsItByDefault()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await ReviewUnprotected();
        await _operation.ConfirmAsync();
        Assert.Equal(RestorePhase.Completed, _operation.Phase);
        Assert.All(Destinations, text => Assert.Contains("\"synthetic\":\"source-", text));
        Assert.Single(Directory.GetFiles(_safetyFolder, "*.safety.backup")); Assert.Single(Directory.GetFiles(_safetyFolder, "*.journal.backup"));
        Assert.Empty(Directory.GetFiles(_safetyFolder, "*.encrypted"));
        Assert.True(_operation.CanDeleteSafetyBackup);
        _operation.Done();
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
        Assert.Single(Directory.GetFiles(_safetyFolder, "*.safety.backup"));   // kept unless the user says otherwise
    }

    [Fact]
    public async Task DoneCanDeleteTheAutomaticSafetyBackupAfterACompletedRestore()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await ReviewUnprotected(); await _operation.ConfirmAsync();
        _operation.Done(deleteSafetyBackup: true);
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
        Assert.Empty(Directory.GetFiles(_safetyFolder));
        Assert.Equal(string.Empty, _operation.Message);
        Assert.All(Destinations, text => Assert.Contains("\"synthetic\":\"source-", text));   // the restored data stays
    }

    [Fact]
    public async Task ARolledBackRestoreCanAlsoHaveItsSafetyBackupDeleted()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await ReviewUnprotected(); await _operation.ConfirmAsync(); await _operation.RollBackAsync();
        Assert.Equal(RestorePhase.RolledBack, _operation.Phase); AssertOriginals();
        Assert.True(_operation.CanDeleteSafetyBackup);
        _operation.Done(deleteSafetyBackup: true);
        Assert.Empty(Directory.GetFiles(_safetyFolder)); AssertOriginals();
    }

    [Fact]
    public async Task AFailedRestoreNeverDeletesTheSafetyBackup()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await ReviewUnprotected();
        _presence = ProcessPresence.Running;                       // Brave started before the safety backup could be written
        await _operation.ConfirmAsync();
        Assert.Equal(RestorePhase.Failed, _operation.Phase);
        Assert.False(_operation.CanDeleteSafetyBackup);
        _operation.Done(deleteSafetyBackup: true);                  // the request is ignored
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
    }

    [Fact]
    public async Task APasswordProtectedSafetyBackupStillUsesTheEncryptedNames()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await Review(); await _operation.ConfirmAsync();
        Assert.Single(Directory.GetFiles(_safetyFolder, "*.safety.encrypted")); Assert.Empty(Directory.GetFiles(_safetyFolder, "*.backup"));
    }

    [Fact]
    public async Task EachCategoryOfEachProfileGetsItsOwnChecklistEntryReviewLineAndReportLine()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup(withSettings: true);
        await ReviewUnprotected();
        Assert.Equal(4, _operation.Checklist.Count);                                    // two profiles, two categories each
        Assert.Equal(["Bookmarks", "Settings", "Bookmarks", "Settings"], _operation.Checklist.Select(entry => entry.Category));
        Assert.Contains("Bookmarks: REPLACES", _operation.ReviewText); Assert.Contains("Settings: REPLACES", _operation.ReviewText);
        await _operation.ConfirmAsync();
        Assert.Equal(RestorePhase.Completed, _operation.Phase); Assert.Equal(100, _operation.Progress);
        Assert.All(_operation.Checklist, entry => Assert.True(entry.IsDone));
        Assert.Contains("Files restored: 4 of 4", _operation.Report);
        Assert.Contains("› Settings: Applied", _operation.Report); Assert.Contains("› Bookmarks: Applied", _operation.Report);
        await _operation.RollBackAsync();
        Assert.Equal(RestorePhase.RolledBack, _operation.Phase); AssertOriginals();
    }

    [Fact]
    public async Task ARunningBrowserBlocksReviewWithoutAnyChange()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        _presence = ProcessPresence.Running;
        await Review();
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
        Assert.Contains("Brave appears to be running", _operation.Message);
        Assert.Empty(_operation.Checklist);
        AssertOriginals();
        Assert.Empty(Directory.GetFiles(_safetyFolder));
    }

    [Fact]
    public async Task ABrowserStartedBeforeConfirmationFailsPreparationAndKeepsOriginals()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await Review();
        _presence = ProcessPresence.Running;
        await _operation.ConfirmAsync();
        Assert.Equal(RestorePhase.Failed, _operation.Phase);
        AssertOriginals();
        Assert.False(_operation.CanOfferRollback, "Nothing was written, so there is nothing to roll back.");
        Assert.Contains("Outcome: Failed", _operation.Report);
    }

    [Fact]
    public async Task EmptyMappingsAreIgnored()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await _operation.ReviewAsync(_archive, null, [], _safetyFolder, "synthetic-safety");
        Assert.Equal(RestorePhase.Idle, _operation.Phase);
        Assert.Equal(string.Empty, _operation.Message);
    }

    [Fact]
    public async Task ReportIsSavedToANewFileAndNeverOverwrites()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await Review();
        await _operation.ConfirmAsync();
        var report = Path.Combine(_root, "reports", "restore-report.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        await _operation.SaveReportAsync(() => Task.FromResult<string?>(report));
        Assert.Equal("Report saved.", _operation.Message);
        Assert.Equal(_operation.Report, File.ReadAllText(report));
        await _operation.SaveReportAsync(() => Task.FromResult<string?>(report));
        Assert.StartsWith("The report could not be saved", _operation.Message);
        Assert.Equal(_operation.Report, File.ReadAllText(report));
        await _operation.SaveReportAsync(() => Task.FromResult<string?>(null));
        Assert.StartsWith("The report could not be saved", _operation.Message); // a cancelled pick changes nothing
    }

    [Fact]
    public async Task OpenSafetyFolderPassesTheRetainedFolderAndReportsFailure()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await Review();
        string? opened = null;
        _operation.OpenSafetyFolder(folder => opened = folder);
        Assert.Equal(Path.GetFullPath(_safetyFolder), Path.GetFullPath(opened!));
        _operation.OpenSafetyFolder(_ => throw new IOException("no file manager"));
        Assert.Equal("The safety-backup folder could not be opened.", _operation.Message);
    }

    [Fact]
    public async Task DisposeReleasesTheSessionAndKeepsRecoveryArtifacts()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Setup();
        await Review();
        await _operation.ConfirmAsync();
        var artifacts = Directory.GetFiles(_safetyFolder).Length;
        _operation.Dispose();
        Assert.Null(_operation.SafetyFolder);
        Assert.Equal(artifacts, Directory.GetFiles(_safetyFolder).Length);
        Assert.True(_secretsCleared >= 1);
    }
}
