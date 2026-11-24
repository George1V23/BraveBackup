using BraveBackup.Platform;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using BraveBackup.UI.ViewModels;
using Xunit;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Categories.Passwords.Affiliation;
using BraveBackup.Backup.Categories.Passwords.Crypto;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.UI.Tests;

public sealed class ShellCsvArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ShellCsvArchive_" + Guid.NewGuid().ToString("N"));
    private int _unlocks;
    private string Destination => Path.Combine(_root, "output", "backup.bravebackup");
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private async Task<ShellViewModel> Create(string version = "1.102.13")
    {
        var data = Path.Combine(_root, "data"); var directory = Path.Combine(data, "Default");
        Directory.CreateDirectory(directory);
        var shell = new ShellViewModel(() => [new(BraveAppChannel.Stable, version, "synthetic", data)],
            _ => [new("Synthetic", directory, Path.Combine(directory, "Bookmarks"))], _ => new(0, 0));
        await shell.RefreshAsync(); shell.Activate(shell.Installations[0]);
        var source = Assert.Single(shell.Backup.Options.PasswordSources);
        var os = source.Provider == PasswordEncryptionProvider.WindowsDpapiV10 ? "windows" : "linux";
        var database = Path.Combine(directory, "Login Data");
        File.Copy(Path.Combine(Fixtures, "Passwords", $"LoginData.v43.{os}.sqlite"), database);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        { db.Open(); using var command = db.CreateCommand(); command.CommandText = "UPDATE password_notes SET key=''"; command.ExecuteNonQuery(); }
        File.Copy(Path.Combine(Fixtures, "Affiliations", "Affiliation.v7.synthetic.sqlite"), Path.Combine(directory, BraveAffiliationSnapshot.DatabaseFileName));
        if (os == "windows") File.WriteAllText(Path.Combine(data, "Local State"), "{\"os_crypt\":{\"encrypted_key\":\"" + Convert.ToBase64String("DPAPIsynthetic"u8) + "\"}}");
        // The profile is selected only after its data exists, so the passwords category is listed and checkable.
        shell.Installations[0].Profiles[0].IsSelected = true;
        foreach (var category in shell.Backup.Options.Categories) category.IsSelected = category.Id == "passwords";
        shell.Backup.Options.SelectedPasswordSource = source;
        shell.Backup.Options.BackupPath = Destination; shell.Backup.Options.ProtectPasswords = false; shell.Backup.Options.EncryptBackup = false;
        shell.Backup.PasswordBrowserState = () => ProcessPresence.Stopped;
        shell.Backup.PasswordKeyUnlocker = (_, _, _) =>
        {
            _unlocks++; using var vector = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "Passwords", "Crypto.synthetic.json")));
            return new PasswordKeyMaterial(source.Provider, Convert.FromHexString(vector.RootElement.GetProperty(os + "KeyHex").GetString()!));
        };
        return shell;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitCsvBackupConfirmsEachSaveAndShowsSafeOutcome(bool encrypted)
    {
        using var shell = await Create(); var calls = 0;
        shell.Backup.Options.EncryptBackup = encrypted;
        shell.Backup.ConfirmBackupOverwrite = _ => Task.FromResult(true);
        shell.Backup.ConfirmPasswordCsvArchiveSave = (warning, _) =>
        {
            calls++; Assert.Equal(Destination, warning.Destination); Assert.Equal(encrypted, warning.ArchiveEncrypted);
            Assert.Equal(calls == 2, warning.ReplacesExistingFile); Assert.Equal(1, warning.ProfileCount);
            Assert.True(shell.Backup.IsBackupRunning); Assert.False(shell.IsWorkspaceEnabled);
            Assert.False(shell.CanUsePasswordCsv); Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
            Assert.Equal(calls - 1, _unlocks); return Task.FromResult(true);
        };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            shell.Backup.Options.Password = "Synthetic-archive-4827"; shell.Backup.Options.PasswordConfirmation = shell.Backup.Options.Password;
            Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null)); await shell.Backup.CreateBackupAsync();
            Assert.True(shell.Backup.BackupSucceeded); Assert.Contains("CSV rows: 1", shell.Backup.BackupMessage);
            Assert.DoesNotContain("fixture-user", shell.Backup.BackupReport); Assert.DoesNotContain("example.invalid", shell.Backup.BackupReport);
            Assert.Empty(shell.Backup.Options.Password); Assert.Empty(shell.Backup.Options.PasswordConfirmation);
            using var input = File.OpenRead(Destination);
            Assert.Equal(8, BraveSettingsBackup.ValidateArchive(input, encrypted ? "Synthetic-archive-4827" : null).FormatVersion);
        }
        Assert.Equal(2, calls); Assert.Equal(2, _unlocks);
    }

    [Fact]
    public async Task MissingHostConsentOrUnsupportedVersionBlocksBeforeUnlock()
    {
        using var shell = await Create("1.103.1");
        Assert.Contains("1.102.13", shell.Backup.BackupAvailability); Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        shell.Backup.ConfirmPasswordCsvArchiveSave = (_, _) => throw new InvalidOperationException("Must not confirm");
        await shell.Backup.CreateBackupAsync(); Assert.Equal(0, _unlocks); Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task HostCallbackAvailabilityUpdatesCommandAndDeclineWritesNothing()
    {
        using var shell = await Create();
        Assert.Contains("confirmation dialog", shell.Backup.BackupAvailability); Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        var changes = 0; shell.Backup.CreateBackupCommand.CanExecuteChanged += (_, _) => changes++;
        shell.Backup.ConfirmPasswordCsvArchiveSave = (_, _) => Task.FromResult(false);
        Assert.True(changes > 0); Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        await shell.Backup.CreateBackupAsync(); Assert.False(shell.Backup.BackupSucceeded); Assert.Contains("cancelled", shell.Backup.BackupMessage);
        Assert.Equal(0, _unlocks); Assert.False(Directory.Exists(Path.GetDirectoryName(Destination)));
        shell.Backup.ConfirmPasswordCsvArchiveSave = null; Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
    }

    [Fact]
    public async Task PendingConsentCanBeCancelledAndFrozenRequestIgnoresFormEdits()
    {
        using var shell = await Create(); var entered = new TaskCompletionSource();
        shell.Backup.ConfirmPasswordCsvArchiveSave = async (warning, token) =>
        {
            Assert.Equal(Destination, warning.Destination); entered.SetResult();
            await Task.Delay(Timeout.Infinite, token); return true;
        };
        var operation = shell.Backup.CreateBackupAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        shell.Backup.Options.BackupPath = Path.Combine(_root, "changed.bravebackup"); shell.Backup.Options.ProtectPasswords = true;
        shell.Backup.CancelBackup(); await operation;
        Assert.False(shell.Backup.BackupSucceeded); Assert.Contains("cancelled", shell.Backup.BackupMessage);
        Assert.Equal(0, _unlocks); Assert.False(File.Exists(Destination)); Assert.True(shell.IsWorkspaceEnabled);
    }

    [Fact]
    public async Task ApprovedSaveUsesFrozenChoicesEvenIfFormChangesDuringConsent()
    {
        using var shell = await Create();
        shell.Backup.ConfirmPasswordCsvArchiveSave = (_, _) =>
        {
            shell.Backup.Options.BackupPath = Path.Combine(_root, "changed.bravebackup");
            shell.Backup.Options.ProtectPasswords = true; shell.Backup.Options.EncryptBackup = true;
            shell.Backup.Options.SelectedPasswordSource = null;
            foreach (var category in shell.Backup.Options.Categories) category.IsSelected = false;
            shell.Backup.ConfirmPasswordCsvArchiveSave = null;
            return Task.FromResult(true);
        };
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded); Assert.Equal(1, _unlocks);
        Assert.False(File.Exists(shell.Backup.Options.BackupPath));
        using var input = File.OpenRead(Destination);
        Assert.False(ArchiveEncryption.IsEncrypted(input));
        Assert.Equal(8, BraveSettingsBackup.ValidateArchive(input).FormatVersion);
    }

    [Fact]
    public async Task DisposingShellCancelsPendingConsentAndReleasesHostCallback()
    {
        var shell = await Create(); var entered = new TaskCompletionSource();
        shell.Backup.ConfirmPasswordCsvArchiveSave = async (_, token) =>
        { entered.SetResult(); await Task.Delay(Timeout.Infinite, token); return true; };
        var operation = shell.Backup.CreateBackupAsync(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        shell.Dispose(); await operation;
        Assert.Null(shell.Backup.ConfirmPasswordCsvArchiveSave); Assert.Equal(0, _unlocks); Assert.False(File.Exists(Destination));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
