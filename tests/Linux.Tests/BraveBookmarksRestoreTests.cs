using BraveBackup.Backup.Restore;
using BraveBackup.Platform;
using Xunit;
using BraveBackup.Core.Restore;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.Linux.Tests;

/// <summary>End-to-end bookmarks-only restore from a real synthetic archive into synthetic destination profiles.</summary>
public sealed class BraveBookmarksRestoreTests : IDisposable
{
    private const string SourceJson = """{"checksum":"","roots":{"bookmark_bar":{"children":[{"date_added":"1","guid":"11111111-1111-4111-8111-111111111111","id":"5","name":"Synthetic","type":"url","url":"https://example.invalid/"}],"date_added":"1","date_modified":"1","guid":"00000000-4000-4000-a000-000000000002","id":"1","name":"Bookmarks bar","type":"folder"}},"version":1}""";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BookmarksRestore_" + Guid.NewGuid().ToString("N"));
    private readonly string _recovery, _archive;
    private const string FullRoots = """{"checksum":"","roots":{"bookmark_bar":{"children":[{"date_added":"1","guid":"11111111-1111-4111-8111-111111111111","id":"5","name":"Synthetic","type":"url","url":"https://example.invalid/"}],"date_added":"1","date_modified":"1","guid":"00000000-4000-4000-a000-000000000002","id":"1","name":"Bookmarks bar","type":"folder"},"other":{"children":[],"date_added":"1","date_modified":"0","guid":"00000000-4000-4000-a000-000000000003","id":"2","name":"Other bookmarks","type":"folder"},"synced":{"children":[],"date_added":"1","date_modified":"0","guid":"00000000-4000-4000-a000-000000000004","id":"3","name":"Mobile bookmarks","type":"folder"}},"version":1}""";
    private string _sourceJson = SourceJson;
    private byte[] _sourceBytes => System.Text.Encoding.UTF8.GetBytes(_sourceJson);
    private Guid _sourceProfile;
    private string _version = "fixture";   // the guarded engine requires a real, matching browser version

    public BraveBookmarksRestoreTests()
    {
        _recovery = Path.Combine(_root, "recovery"); Directory.CreateDirectory(_recovery);
        _archive = Path.Combine(_root, "out", "backup.bravebackup");
    }
    private (BraveAppInfo App, BraveProfileInfo Profile) Browser(string name, string? bookmarks, bool preferences)
    {
        var data = Path.Combine(_root, name); var profile = Path.Combine(data, "Default"); Directory.CreateDirectory(profile);
        var path = Path.Combine(profile, "Bookmarks");
        if (bookmarks is not null) File.WriteAllText(path, bookmarks);
        if (preferences && OperatingSystem.IsLinux()) { File.WriteAllText(Path.Combine(profile, "Preferences"), "{}"); File.SetUnixFileMode(Path.Combine(profile, "Preferences"), UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        return (new(BraveAppChannel.Stable, _version, Path.Combine(_root, "brave"), data), new("Destination", profile, path));
    }
    private async Task CreateArchive(string? password)
    {
        var source = Browser("source", _sourceJson, true);
        Directory.CreateDirectory(Path.GetDirectoryName(_archive)!);
        await BraveArchiveBackup.CreateAsync([new BraveBackupSelection(source.App, [source.Profile])], ["bookmarks"], _archive, password, "fast",
            [source.App.UserDataDirectory], "fixture", _ => Task.FromResult(false), null, default);
        var inspected = BraveArchiveInspection.Read(_archive, password);
        _sourceProfile = inspected.Manifest!.Installations[0].Profiles[0].Id;
    }
    private BraveProfileRestoreSession Session(string? password, (BraveAppInfo App, BraveProfileInfo Profile) destination, Func<ProcessPresence>? observe = null) =>
        BraveProfileRestoreSession.Create(_archive, password, [new(_sourceProfile, destination.App, destination.Profile)], _recovery, "synthetic-safety", observe ?? (() => ProcessPresence.Stopped));

    [Theory]
    [InlineData(null)]
    [InlineData("synthetic-archive-key")]
    public async Task RestoresExactNativeBytesPreservesOthersAndRollsBack(string? password)
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(password);
        var destination = Browser("destination", """{"roots":{},"version":1,"original":true}""", true);
        var other = Path.Combine(destination.Profile.ProfileDirectory, "Preferences"); var otherBytes = File.ReadAllBytes(other);
        var originalBytes = File.ReadAllBytes(destination.Profile.BookmarksPath);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var session = Session(password, destination);
        Assert.False(File.Exists(session.SafetyPath));
        session.Transaction.Prepare(); session.Transaction.Run();
        Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(destination.Profile.BookmarksPath));
        Assert.Equal(otherBytes, File.ReadAllBytes(other));
        Assert.True(File.Exists(session.SafetyPath)); Assert.DoesNotContain("example.invalid", File.ReadAllText(session.SafetyPath, System.Text.Encoding.Latin1));
        session.Transaction.Rollback(true);
        Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
        Assert.Equal(originalBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
        Assert.Equal(otherBytes, File.ReadAllBytes(other));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("synthetic-archive-key")]
    public async Task UnprotectedSafetyBackupNeedsNoPasswordIsPlainOwnerOnlyAndRollsBackExactly(string? password)
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(password);
        var destination = Browser("destination", """{"roots":{},"version":1,"original":true}""", true);
        var originalBytes = File.ReadAllBytes(destination.Profile.BookmarksPath);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var session = BraveProfileRestoreSession.Create(_archive, password, [new(_sourceProfile, destination.App, destination.Profile)], _recovery,
            safetyPassword: null, () => ProcessPresence.Stopped);
        Assert.EndsWith(".safety.backup", session.SafetyPath); Assert.EndsWith(".journal.backup", session.JournalPath);
        Assert.False(File.Exists(session.SafetyPath));
        session.Transaction.Prepare();
        // The copy is plain by design: it holds the original bytes exactly as they were, and only its owner can read it.
        var safety = File.ReadAllBytes(session.SafetyPath);
        Assert.True(RestoreArtifactFraming.IsPlain(safety)); Assert.False(RestoreArtifactFraming.IsEncrypted(safety));
        Assert.Contains("\"original\":true", System.Text.Encoding.UTF8.GetString(safety));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(session.SafetyPath));
        session.Transaction.Run();
        Assert.Equal(RestoreTransactionState.Completed, session.Transaction.State);
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
        Assert.True(RestoreArtifactFraming.IsPlain(File.ReadAllBytes(session.JournalPath)));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(session.JournalPath));
        Assert.Empty(Directory.GetFiles(_recovery, "*.encrypted"));
        session.Transaction.Rollback(true);
        Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
        Assert.Equal(originalBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task RollbackWorksAfterTheSourceArchiveIsDeleted()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(null);
        var destination = Browser("destination", """{"roots":{},"version":1,"original":true}""", true);
        var originalBytes = File.ReadAllBytes(destination.Profile.BookmarksPath);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var session = Session(null, destination);
        session.Transaction.Prepare(); session.Transaction.Run();
        File.Delete(_archive);                                     // the user moved or deleted the backup file afterwards
        session.Transaction.Rollback(true);
        Assert.Equal(RestoreTransactionState.RolledBack, session.Transaction.State);
        Assert.Equal(originalBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task RestartRecordRollsBackAfterTheSessionIsGoneWithoutTheArchive()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(null);
        var destination = Browser("destination", """{"roots":{},"version":1,"original":true}""", true);
        var originalBytes = File.ReadAllBytes(destination.Profile.BookmarksPath);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        string record;
        using (var session = Session(null, destination))
        {
            record = session.RestartRecordPath!;
            session.Transaction.Prepare(); session.Transaction.Run();
        }                                                           // the app "closes": nothing in memory survives
        File.Delete(_archive);
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
        (BraveAppInfo, BraveProfileInfo)[] known = [(destination.App, destination.Profile)];
        Func<ProcessPresence> stopped = () => ProcessPresence.Stopped;

        Assert.ThrowsAny<Exception>(() => BraveRestartRollback.Review(record, "wrong-password", known, stopped));
        var plan = BraveRestartRollback.Review(record, "synthetic-safety", known, stopped);
        Assert.True(plan.CanRollBack); Assert.Equal("Recover original", Assert.Single(plan.Lines).Action);
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));   // review wrote nothing
        var result = BraveRestartRollback.Roll(record, "synthetic-safety", known, plan, stopped);
        Assert.True(result.Complete);
        Assert.Equal(originalBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task ReviewedSelectionsUseTheGuardedEngineWithAPlainSafetyBackupAndRollBackExactly()
    {
        if (!OperatingSystem.IsLinux()) return;
        _version = "154.1.2";
        _sourceJson = FullRoots;   // the guarded engine requires the three standard roots
        await CreateArchive(null);
        var destination = Browser("destination", FullRoots.Replace("Synthetic", "Original"), true);
        var originalBytes = File.ReadAllBytes(destination.Profile.BookmarksPath);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        // An empty selection set still routes the whole operation through the guarded Linux engine (directory lock, recovery checks).
        using var session = BraveProfileRestoreSession.Create(_archive, null,
            [new(_sourceProfile, destination.App, destination.Profile, ["bookmarks"], new BraveRestoreSelections())], _recovery, safetyPassword: null, () => ProcessPresence.Stopped);
        Assert.EndsWith(".safety.backup", session.SafetyPath); Assert.Null(session.RestartRecordPath);
        Assert.Equal([0], session.MutationSteps);
        session.Transaction.Prepare(); session.Transaction.Run();
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
        File.Delete(_archive);
        session.Transaction.Rollback(true);
        Assert.Equal(originalBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task ADestinationWithAnotherBraveVersionIsAccepted()
    {
        if (!OperatingSystem.IsLinux()) return;
        _version = "154.1.2"; _sourceJson = FullRoots;
        await CreateArchive(null);
        _version = "155.0.9";                                       // the destination Brave was updated since the backup
        var destination = Browser("destination", FullRoots.Replace("Synthetic", "Original"), true);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var session = BraveProfileRestoreSession.Create(_archive, null,
            [new(_sourceProfile, destination.App, destination.Profile, ["bookmarks"], new BraveRestoreSelections())], _recovery, safetyPassword: null, () => ProcessPresence.Stopped);
        session.Transaction.Prepare(); session.Transaction.Run();
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task OnlyAnEncryptedSafetyBackupPublishesARestartRecord()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(null);
        var destination = Browser("destination", """{"roots":{},"version":1,"original":true}""", true);
        File.SetUnixFileMode(destination.Profile.BookmarksPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using (var encrypted = Session(null, destination))
        {
            Assert.NotNull(encrypted.RestartRecordPath); Assert.EndsWith(".restart.encrypted", encrypted.RestartRecordPath);
            Assert.False(File.Exists(encrypted.RestartRecordPath));
            encrypted.Transaction.Prepare();
            Assert.True(File.Exists(encrypted.RestartRecordPath));  // published and verified before any profile write
            Assert.Equal(File.ReadAllBytes(destination.Profile.BookmarksPath), System.Text.Encoding.UTF8.GetBytes("""{"roots":{},"version":1,"original":true}"""));
        }
        using var plain = BraveProfileRestoreSession.Create(_archive, null, [new(_sourceProfile, destination.App, destination.Profile)], _recovery, safetyPassword: null, () => ProcessPresence.Stopped);
        Assert.Null(plain.RestartRecordPath);
    }

    [Fact]
    public async Task AbsentDestinationIsCreatedFromPreferencesPermissionsAndRemovedOnRollback()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(null);
        var destination = Browser("fresh", null, true);
        using var session = Session(null, destination);
        session.Transaction.Prepare(); session.Transaction.Run();
        Assert.Equal(_sourceBytes, File.ReadAllBytes(destination.Profile.BookmarksPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(destination.Profile.BookmarksPath));
        session.Transaction.Rollback(true);
        Assert.False(File.Exists(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task NeverUsedProfileBlockedWithActionableReasonAndNothingWritten()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(null);
        var destination = Browser("never", null, false);
        var error = Assert.Throws<InvalidDataException>(() => Session(null, destination));
        Assert.Contains("open it in Brave", error.Message);
        Assert.Empty(Directory.GetFiles(destination.Profile.ProfileDirectory)); Assert.Empty(Directory.GetFiles(_recovery));
    }

    [Fact]
    public async Task RunningBrowserBlocksSessionCreationAndExecution()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive(null);
        var destination = Browser("running", "{\"roots\":{},\"version\":1}", true);
        Assert.Throws<IOException>(() => Session(null, destination, () => ProcessPresence.Running));
        var state = ProcessPresence.Stopped;
        using var session = Session(null, destination, () => state);
        session.Transaction.Prepare(); state = ProcessPresence.Running;
        Assert.Throws<IOException>(() => session.Transaction.Run());
        Assert.Equal("{\"roots\":{},\"version\":1}", File.ReadAllText(destination.Profile.BookmarksPath));
    }

    [Fact]
    public async Task WrongPasswordAndUnknownSourceProfileAreRejected()
    {
        if (!OperatingSystem.IsLinux()) return;
        await CreateArchive("synthetic-archive-key");
        var destination = Browser("wrong", "{\"roots\":{},\"version\":1}", true);
        Assert.ThrowsAny<Exception>(() => Session("incorrect", destination));
        var good = Session("synthetic-archive-key", destination); good.Dispose();
        Assert.Throws<InvalidDataException>(() => BraveProfileRestoreSession.Create(_archive, "synthetic-archive-key",
            [new(Guid.NewGuid(), destination.App, destination.Profile)], _recovery, "synthetic-safety", () => ProcessPresence.Stopped));
    }

    [Fact]
    public void UnsupportedSnapshotsAreRejected()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => BraveBookmarksRestore.CheckSupported("not json"u8));
        Assert.Throws<InvalidDataException>(() => BraveBookmarksRestore.CheckSupported("""{"version":2,"roots":{}}"""u8));
        BraveBookmarksRestore.CheckSupported("""{"version":1,"roots":{}}"""u8);
        Assert.ThrowsAny<Exception>(() => BraveBookmarksRestore.CheckSupported(new byte[] { 0xff, 0xfe }));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
