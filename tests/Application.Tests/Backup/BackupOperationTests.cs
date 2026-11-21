using BraveBackup.Application.Backup;
using BraveBackup.Backup.Archive;
using BraveBackup.Backup.Discovery;
using BraveBackup.Core.Archive;
using Xunit;

namespace BraveBackup.Application.Tests.Backup;

/// <summary>Archive creation as a use case: request in, outcome out, with the real writer and synthetic profiles.</summary>
public sealed class BackupOperationTests : IDisposable
{
    private const string Bookmarks = """{"roots":{},"version":1}""";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BackupOperation_" + Guid.NewGuid().ToString("N"));
    private readonly BraveBackupSelection[] _selections;
    private string Destination => Path.Combine(_root, "out", "backup.bravebackup");

    public BackupOperationTests()
    {
        var data = Path.Combine(_root, "browser");
        var profile = Path.Combine(data, "Default");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "Bookmarks"), Bookmarks);
        File.WriteAllText(Path.Combine(profile, "Preferences"), "{}");
        var app = new BraveAppInfo(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data);
        _selections = [new BraveBackupSelection(app, [new BraveProfileInfo("Synthetic profile", profile, Path.Combine(profile, "Bookmarks"))])];
    }

    public void Dispose() => Directory.Delete(_root, true);

    private BackupRequest Request(string[]? categories = null, string? password = null, string? destination = null) =>
        new(_selections, categories ?? ["bookmarks"], false, destination ?? Destination, password, "fast",
            [_selections[0].Installation.UserDataDirectory], "fixture", null, null);

    [Fact]
    public async Task Succeeds_PublishesTheArchiveAndReportsStages()
    {
        var stages = new List<string>();
        var outcome = await BackupOperation.RunAsync(Request(), new BackupConsents(), new InlineProgress(p => stages.Add(p.Stage)), CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Succeeded, outcome.Kind);
        Assert.Equal(Destination, outcome.Destination);
        Assert.StartsWith("Backup created and verified: " + Destination, outcome.Message);
        Assert.Contains("Status: Succeeded", outcome.Report);
        Assert.True(File.Exists(Destination));
        Assert.Contains("Reading", stages);
        Assert.DoesNotContain("Synthetic profile", outcome.Report);
    }

    [Fact]
    public async Task EncryptedArchives_NeverPutThePasswordInTheOutcome()
    {
        var outcome = await BackupOperation.RunAsync(Request(password: "synthetic-archive-key"), new BackupConsents(), null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Succeeded, outcome.Kind);
        using var archive = File.OpenRead(Destination);
        Assert.True(ArchiveEncryption.IsEncrypted(archive));
        Assert.DoesNotContain("synthetic-archive-key", outcome.Message + outcome.Report);
    }

    [Fact]
    public async Task SettingsCategoryAddsItsSummaryAndLimitNote()
    {
        var outcome = await BackupOperation.RunAsync(Request(["bookmarks", "settings"]), new BackupConsents(), null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Succeeded, outcome.Kind);
        Assert.Contains("Only the supported stored settings are included.", outcome.Message);
    }

    [Fact]
    public async Task ACancelledToken_ReturnsCancelledAndPublishesNothing()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var outcome = await BackupOperation.RunAsync(Request(), new BackupConsents(), null, cancellation.Token);
        Assert.Equal(BackupOutcomeKind.Cancelled, outcome.Kind);
        Assert.Equal("Backup cancelled. No new archive was published.", outcome.Message);
        Assert.Contains("Status: Cancelled", outcome.Report);
        Assert.Contains("Published: no", outcome.Report);
        Assert.Null(outcome.Destination);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task WithoutOverwriteConsent_AnExistingArchiveIsLeftUntouched()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Destination)!);
        File.WriteAllText(Destination, "synthetic-original");
        var outcome = await BackupOperation.RunAsync(Request(), new BackupConsents(), null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Cancelled, outcome.Kind);
        Assert.Equal("synthetic-original", File.ReadAllText(Destination));
    }

    [Fact]
    public async Task WithOverwriteConsent_TheExistingArchiveIsReplaced()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Destination)!);
        File.WriteAllText(Destination, "synthetic-original");
        string? asked = null;
        var consents = new BackupConsents { ConfirmOverwrite = path => { asked = path; return Task.FromResult(true); } };
        var outcome = await BackupOperation.RunAsync(Request(), consents, null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Succeeded, outcome.Kind);
        Assert.Equal(Destination, asked);
        Assert.NotEqual("synthetic-original", File.ReadAllText(Destination));
    }

    [Fact]
    public async Task AWrongExtension_FailsWithItsKnownMessageAndCode()
    {
        var outcome = await BackupOperation.RunAsync(Request(destination: Path.Combine(_root, "out", "backup.zip")), new BackupConsents(), null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Failed, outcome.Kind);
        Assert.Equal("Choose a destination ending in .bravebackup.", outcome.Message);
        Assert.Contains("Error: destination-extension", outcome.Report);
        Assert.Contains("Requested profiles: 1", outcome.Report);
        Assert.Contains("Requested categories: bookmarks", outcome.Report);
        Assert.Null(outcome.Destination);
    }

    [Fact]
    public async Task AMissingBookmarksFile_FailsWithTheWritersSanitizedMessage()
    {
        File.Delete(_selections[0].Profiles[0].BookmarksPath);
        var outcome = await BackupOperation.RunAsync(Request(), new BackupConsents(), null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Failed, outcome.Kind);
        Assert.StartsWith("Profile 1 of 1:", outcome.Message);
        Assert.DoesNotContain(_root, outcome.Message + outcome.Report);
        Assert.DoesNotContain("Synthetic profile", outcome.Message + outcome.Report);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task AReadOnlyDestinationFolder_FailsWithTheGenericMessageAndAnAccessCode()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(Destination)!).FullName;
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            if (TryWrite(folder)) return; // running with privileges that ignore permissions
            var outcome = await BackupOperation.RunAsync(Request(), new BackupConsents(), null, CancellationToken.None);
            Assert.Equal(BackupOutcomeKind.Failed, outcome.Kind);
            Assert.StartsWith("Backup could not be completed.", outcome.Message);
            Assert.Contains("Error: access-denied", outcome.Report);
            Assert.DoesNotContain(_root, outcome.Message + outcome.Report);
        }
        finally { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    private static bool TryWrite(string folder)
    {
        try { var probe = Path.Combine(folder, ".probe"); File.WriteAllText(probe, "x"); File.Delete(probe); return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    [Fact]
    public async Task CsvWithoutAConsentCallback_IsRefusedBeforeAnyCredentialAccess()
    {
        var request = Request(["passwords"]) with
        {
            Passwords = new BackupPasswordChoice(false, BraveBackup.Backup.Categories.Passwords.Crypto.PasswordEncryptionProvider.LinuxKeyringV11,
                () => BraveBackup.Platform.Processes.ProcessPresence.Stopped, (_, _, _) => throw new InvalidOperationException("unlock must not run"))
        };
        var outcome = await BackupOperation.RunAsync(request, new BackupConsents(), null, CancellationToken.None);
        Assert.Equal(BackupOutcomeKind.Failed, outcome.Kind);
        Assert.Contains("Error: passwords-mode-unsupported", outcome.Report);
        Assert.False(File.Exists(Destination));
    }

    private sealed class InlineProgress(Action<BackupProgress> action) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => action(value);
    }
}

public sealed class BackupRulesTests
{
    [Theory]
    [InlineData("bookmarks")]
    [InlineData("settings")]
    [InlineData("extensions")]
    [InlineData("sessions")]
    [InlineData("tabmanagerplus")]
    [InlineData("passwords")]
    public void EveryWrittenCategoryIsSupported(string id) => Assert.True(BackupRules.IsSupportedCategory(id));

    [Theory]
    [InlineData("history")]
    [InlineData("cookies")]
    [InlineData("")]
    [InlineData("Bookmarks")]
    public void OtherCategoriesAreNot(string id) => Assert.False(BackupRules.IsSupportedCategory(id));

    [Theory]
    [InlineData(null, "Choose a .bravebackup destination.")]
    [InlineData("  ", "Choose a .bravebackup destination.")]
    [InlineData("/tmp/backup.zip", "Choose a destination ending in .bravebackup.")]
    [InlineData("/tmp/backup", "Choose a destination ending in .bravebackup.")]
    public void DestinationProblem_ExplainsWhatToFix(string? path, string expected) => Assert.Equal(expected, BackupRules.DestinationProblem(path));

    [Fact]
    public void DestinationProblem_AcceptsANewFileAndRejectsAFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "BackupRules_" + Guid.NewGuid().ToString("N") + ".bravebackup");
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Equal(string.Empty, BackupRules.DestinationProblem(Path.Combine(folder, "inner.bravebackup")));
            Assert.Equal("Choose a filename, not a folder.", BackupRules.DestinationProblem(folder));
            Assert.Equal("Enter a valid .bravebackup destination path.", BackupRules.DestinationProblem("bad\0name.bravebackup"));
        }
        finally { Directory.Delete(folder); }
    }
}
