using BraveBackup.Core;
using BraveBackup.UI.ViewModels;
using BraveBackup.Platform;
using BraveBackup.TestSupport;
using Xunit;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Categories.Passwords.Crypto;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Discovery;

namespace BraveBackup.UI.Tests;

public sealed class ShellBackupTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "ShellBackupTests_" + Guid.NewGuid().ToString("N"));

    private readonly BraveAppInfo _app;
    private readonly BraveProfileInfo _profile;

    public ShellBackupTests()
    {
        var data = Path.Combine(_root, "browser-data");
        var directory = Path.Combine(data, "Default");
        Directory.CreateDirectory(directory);
        _app = new BraveAppInfo(BraveAppChannel.Stable, "fixture", Path.Combine(_root, "brave"), data);
        _profile = new BraveProfileInfo("Private fixture profile", directory, Path.Combine(directory, "Bookmarks"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bookmarks.sample.json"), _profile.BookmarksPath);
    }

    /// <summary>Gives the fixture profile minimal data so the category is listed and checkable (existence only).</summary>
    private void AddData(params string[] categories)
    {
        foreach (var category in categories)
            switch (category)
            {
                case "passwords": File.WriteAllText(Path.Combine(_profile.ProfileDirectory, "Login Data"), "synthetic"); break;
                case "extensions":
                    var storage = Path.Combine(_profile.ProfileDirectory, "Local Extension Settings", "abcdefghijklmnopabcdefghijklmnop");
                    Directory.CreateDirectory(storage); File.WriteAllBytes(Path.Combine(storage, "opaque-test.bin"), [1, 2, 3]); break;
            }
    }

    private async Task<ShellViewModel> Create()
    {
        var shell = new ShellViewModel(() => new[] { _app }, _ => new[] { _profile },
            _ => new BraveProfileSummary(3, 0));
        await shell.RefreshAsync();
        shell.Activate(shell.Installations[0]);
        shell.Backup.Options.BackupPath = Path.Combine(_root, "result.bravebackup");
        return shell;
    }

    [Fact]
    public async Task CreateValidation_RequiresProfileSupportedCategoryAndMatchingPassword()
    {
        AddData("passwords");
        using var shell = await Create();
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        shell.Installations[0].Profiles[0].IsSelected = true;
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        shell.Backup.Options.Password = "Fixture-secret-4812";
        shell.Backup.Options.PasswordConfirmation = shell.Backup.Options.Password;
        Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        var validDestination = shell.Backup.Options.BackupPath;
        shell.Backup.Options.BackupPath = "bad.json";
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        Assert.Contains("ending in .bravebackup", shell.Backup.BackupAvailability);
        shell.Backup.Options.BackupPath = "\0.bravebackup";
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        shell.Backup.Options.BackupPath = validDestination;
        shell.Backup.Options.Categories.Single(item => item.Id == "passwords").IsSelected = true;
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        Assert.Contains("Password source", shell.Backup.BackupAvailability);
        await shell.Backup.CreateBackupAsync();
        Assert.False(File.Exists(shell.Backup.Options.BackupPath));
    }

    [Fact]
    public async Task CreateEncryptedBackup_ShowsRealOutcomeAndClearsPasswordFields()
    {
        using var shell = await Create();
        shell.Installations[0].Profiles[0].IsSelected = true;
        const string password = "Fixture-secret-4812";
        shell.Backup.Options.Password = password;
        shell.Backup.Options.PasswordConfirmation = password;
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded);
        Assert.False(shell.Backup.IsBackupRunning);
        Assert.True(shell.Backup.HasBackupFeedback);
        Assert.True(shell.Backup.HasBackupReport);
        Assert.Contains(Path.GetFullPath(shell.Backup.Options.BackupPath), shell.Backup.BackupMessage);
        Assert.DoesNotContain(password, shell.Backup.BackupReport);
        Assert.DoesNotContain(_profile.ProfileName, shell.Backup.BackupReport);
        Assert.DoesNotContain(_root, shell.Backup.BackupReport);
        Assert.Empty(shell.Backup.Options.Password);
        Assert.Empty(shell.Backup.Options.PasswordConfirmation);
        shell.Backup.ToggleBackupReport();
        Assert.True(shell.Backup.ShowBackupReport);
        using var archive = File.OpenRead(shell.Backup.Options.BackupPath);
        BackupArchive.Validate(archive, password);
    }

    [Fact]
    public async Task PendingOverwrite_FreezesRequestAndCancelPreservesExistingFile()
    {
        using var shell = await Create();
        var target = shell.Backup.Options.BackupPath;
        await File.WriteAllTextAsync(target, "original");
        shell.Backup.Options.EncryptBackup = false;
        shell.Installations[0].Profiles[0].IsSelected = true;
        var choice = new TaskCompletionSource<bool>();
        shell.Backup.ConfirmBackupOverwrite = _ => choice.Task;
        var pending = shell.Backup.CreateBackupAsync();
        // Fingerprinting is asynchronous; yield until confirmation is pending.
        for (var i = 0; i < 100 && !shell.Backup.IsBackupRunning; i++) await Task.Delay(5);
        Assert.True(shell.Backup.IsBackupRunning);
        Assert.False(shell.IsWorkspaceEnabled);
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        shell.Backup.ResetBackupForm();
        Assert.True(shell.Installations[0].Profiles[0].IsSelected);
        shell.Backup.CancelBackup();
        choice.SetResult(true);
        await pending;
        Assert.Equal("original", File.ReadAllText(target));
        Assert.False(shell.Backup.BackupSucceeded);
        Assert.Contains("cancelled", shell.Backup.BackupMessage);
        Assert.Contains("Published: no", shell.Backup.BackupReport);
    }

    [Fact]
    public async Task DefaultOverwriteDecline_AndSourceFailuresHaveNoFalseSuccess()
    {
        using var shell = await Create();
        shell.Backup.Options.EncryptBackup = false;
        shell.Installations[0].Profiles[0].IsSelected = true;
        await File.WriteAllTextAsync(shell.Backup.Options.BackupPath, "original");
        await shell.Backup.CreateBackupAsync();
        Assert.False(shell.Backup.BackupSucceeded);
        Assert.Equal("original", File.ReadAllText(shell.Backup.Options.BackupPath));
        shell.Backup.ConfirmBackupOverwrite = _ => Task.FromResult(true);
        File.WriteAllText(_profile.BookmarksPath, "{broken}");
        await shell.Backup.CreateBackupAsync();
        Assert.False(shell.Backup.BackupSucceeded);
        Assert.Contains("Profile 1 of 1", shell.Backup.BackupMessage);
        Assert.Contains("source-unreadable", shell.Backup.BackupReport);
        Assert.Equal("original", File.ReadAllText(shell.Backup.Options.BackupPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingsSelection_CreatesRequestedCategoriesAndShowsStoredCounts(bool bookmarks)
    {
        using var shell = await Create();
        File.Delete(_profile.BookmarksPath);
        if (bookmarks)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Bookmarks.sample.json"),
                _profile.BookmarksPath);
        File.WriteAllText(Path.Combine(_profile.ProfileDirectory, "Preferences"), "{}");
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.EncryptBackup = false;
        shell.Backup.Options.Categories.Single(item => item.Id == "bookmarks").IsSelected = bookmarks;
        shell.Backup.Options.Categories.Single(item => item.Id == "settings").IsSelected = true;
        Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded);
        Assert.Contains("Stored supported settings: 0; absent keys: 7", shell.Backup.BackupMessage);
        Assert.Contains("settings", shell.Backup.BackupReport);
        Assert.DoesNotContain("Private fixture profile", shell.Backup.BackupReport);
        using var file = File.OpenRead(shell.Backup.Options.BackupPath);
        Assert.Equal(2, BraveSettingsBackup.ValidateArchive(file).FormatVersion);
    }

    [Fact]
    public async Task ExtensionUi_RequiresConsentForPlaintextAndShowsActualOutcome()
    {
        AddData("extensions");
        using var shell = await Create();
        shell.Backup.ExtensionBrowserState = () => ProcessPresence.Stopped;
        shell.Backup.Options.EncryptBackup = false;
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.Categories.Single(item => item.Id == "bookmarks").IsSelected = false;
        shell.Backup.Options.Categories.Single(item => item.Id == "extensions").IsSelected = true;
        Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        await shell.Backup.CreateBackupAsync();
        Assert.False(shell.Backup.BackupSucceeded);
        Assert.False(File.Exists(shell.Backup.Options.BackupPath));
        var confirmations = 0;
        shell.Backup.ConfirmUnencryptedExtensionData = path =>
        {
            confirmations++;
            Assert.Equal(shell.Backup.Options.FullBackupPath, path);
            return Task.FromResult(true);
        };
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded);
        Assert.Equal(1, confirmations);
        Assert.Contains("Extension packages: 0; versions: 0", shell.Backup.BackupMessage);
        Assert.Contains("extensions (completed)", shell.Backup.BackupReport);
        using var source = File.OpenRead(shell.Backup.Options.BackupPath);
        Assert.Equal(3, BraveSettingsBackup.ValidateArchive(source).FormatVersion);
    }

    [Theory]
    [InlineData(ProcessPresence.Running)]
    [InlineData(ProcessPresence.Unknown)]
    public async Task ExtensionUi_BlocksLiveOrIndeterminateBrowserWithSafeFeedback(
        ProcessPresence state)
    {
        AddData("extensions");
        using var shell = await Create();
        shell.Backup.ExtensionBrowserState = () => state;
        shell.Backup.Options.EncryptBackup = false;
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.Categories.Single(item => item.Id == "bookmarks").IsSelected = false;
        shell.Backup.Options.Categories.Single(item => item.Id == "extensions").IsSelected = true;
        shell.Backup.ConfirmUnencryptedExtensionData =
            _ => throw new InvalidOperationException("Must not prompt before process check.");
        await shell.Backup.CreateBackupAsync();
        Assert.False(shell.Backup.BackupSucceeded);
        Assert.Contains("Brave", shell.Backup.BackupMessage);
        Assert.Contains("extensions-browser-", shell.Backup.BackupReport);
        Assert.DoesNotContain(_root, shell.Backup.BackupReport);
        Assert.False(File.Exists(shell.Backup.Options.BackupPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionsUi_FreezesNativeChoiceAndDisplaysPersistedCounts(bool native)
    {
        using var shell = await Create();
        var directory = Path.Combine(_profile.ProfileDirectory, "Sessions");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Session_10"), SyntheticFixtures.Session());
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.EncryptBackup = false;
        shell.Backup.Options.Categories.Single(item => item.Id == "bookmarks").IsSelected = false;
        shell.Backup.Options.Categories.Single(item => item.Id == "sessions").IsSelected = true;
        shell.Backup.Options.IncludeNativeSessionFiles = native;
        if (native)
        {
            await shell.Backup.CreateBackupAsync();
            Assert.False(shell.Backup.BackupSucceeded);
            Assert.False(File.Exists(shell.Backup.Options.BackupPath));
            shell.Backup.ConfirmUnencryptedNativeSessions = _ => Task.FromResult(true);
        }

        Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded);
        Assert.Contains("windows: 2; tabs: 3; groups: 1", shell.Backup.BackupMessage);
        Assert.Contains("persisted", shell.Backup.BackupMessage);
        Assert.DoesNotContain("selected.example", shell.Backup.BackupReport);
        using var source = File.OpenRead(shell.Backup.Options.BackupPath);
        Assert.Equal(4, BraveSettingsBackup.ValidateArchive(source).FormatVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TabManagerPlusUi_UsesConsentAndReportsActualStoredCounts(bool encrypted)
    {
        SyntheticFixtures.PrepareTabManagerPlusProfile(_profile.ProfileDirectory);
        using var shell = await Create();
        shell.Backup.ExtensionBrowserState = () => ProcessPresence.Stopped;
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.Categories.Single(item => item.Id == "bookmarks").IsSelected = false;
        shell.Backup.Options.Categories.Single(item => item.Id == "tabmanagerplus").IsSelected = true;
        shell.Backup.Options.EncryptBackup = encrypted;
        if (encrypted)
        {
            shell.Backup.Options.Password = "fixture";
            shell.Backup.Options.PasswordConfirmation = "fixture";
        }

        Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        Assert.DoesNotContain("Deselect other", shell.Backup.BackupAvailability);
        if (!encrypted)
        {
            await shell.Backup.CreateBackupAsync();
            Assert.False(shell.Backup.BackupSucceeded);
            Assert.False(File.Exists(shell.Backup.Options.BackupPath));
        }

        var prompts = 0;
        shell.Backup.ConfirmUnencryptedTabManagerPlus = path =>
        {
            prompts++;
            Assert.Equal(shell.Backup.Options.FullBackupPath, path);
            Assert.True(shell.Backup.IsBackupRunning);
            Assert.False(shell.IsWorkspaceEnabled);
            return Task.FromResult(true);
        };
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded);
        Assert.Equal(encrypted ? 0 : 1, prompts);
        Assert.Contains("profiles: 1; windows: 1; tabs: 1", shell.Backup.BackupMessage);
        Assert.DoesNotContain("Synthetic work", shell.Backup.BackupReport);
        Assert.DoesNotContain("example.invalid", shell.Backup.BackupReport);
        Assert.Empty(shell.Backup.Options.Password);
        using var source = File.OpenRead(shell.Backup.Options.BackupPath);
        Assert.Equal(5, BraveSettingsBackup.ValidateArchive(source, encrypted ? "fixture" : null).FormatVersion);
    }

    [Fact]
    public async Task TabManagerPlusUi_FreezesRequestAndDoesNotReuseConsent()
    {
        SyntheticFixtures.PrepareTabManagerPlusProfile(_profile.ProfileDirectory);
        using var shell = await Create();
        shell.Backup.ExtensionBrowserState = () => ProcessPresence.Stopped;
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.EncryptBackup = false;
        var category = shell.Backup.Options.Categories.Single(item => item.Id == "tabmanagerplus");
        shell.Backup.Options.Categories.Single(item => item.Id == "bookmarks").IsSelected = false;
        category.IsSelected = true;
        shell.Backup.ConfirmUnencryptedTabManagerPlus = _ =>
        {
            category.IsSelected = false;
            return Task.FromResult(true);
        };
        await shell.Backup.CreateBackupAsync();
        Assert.True(shell.Backup.BackupSucceeded);
        Assert.Contains("tabmanagerplus (completed)", shell.Backup.BackupReport);
        var original = File.ReadAllBytes(shell.Backup.Options.BackupPath);
        category.IsSelected = true;
        shell.Backup.ConfirmUnencryptedTabManagerPlus = _ => Task.FromResult(false);
        await shell.Backup.CreateBackupAsync();
        Assert.False(shell.Backup.BackupSucceeded);
        Assert.Equal(original, File.ReadAllBytes(shell.Backup.Options.BackupPath));
    }

    public void Dispose() => Directory.Delete(_root, true);
    [Fact]
    public async Task PasswordProtectionValidationExplainsTheActualChoiceWithoutCreatingFiles()
    {
        AddData("passwords");
        using var shell = await Create();
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.Categories.Single(item => item.Id == "passwords").IsSelected = true;
        shell.Backup.Options.EncryptBackup = false;
        Assert.True(shell.Backup.Options.ProtectPasswords);
        Assert.Contains("require archive encryption", shell.Backup.BackupAvailability);
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        shell.Backup.Options.ProtectPasswords = false;
        Assert.Contains("Password source", shell.Backup.BackupAvailability);
        Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        Assert.False(File.Exists(shell.Backup.Options.BackupPath));
    }

    [Fact]
    public async Task ExplicitPasswordSourceEnablesProtectedArchiveAndUsesHostAdapterOnlyOnStart()
    {
        AddData("passwords");
        using var shell = await Create();
        shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.Categories.Single(item => item.Id == "passwords").IsSelected = true;
        shell.Backup.Options.Password = "Synthetic-archive-4827"; shell.Backup.Options.PasswordConfirmation = shell.Backup.Options.Password;
        Assert.Null(shell.Backup.Options.SelectedPasswordSource); Assert.False(shell.Backup.CreateBackupCommand.CanExecute(null));
        var source = Assert.Single(shell.Backup.Options.PasswordSources); shell.Backup.Options.SelectedPasswordSource = source;
        var fixtureOs = source.Provider == PasswordEncryptionProvider.WindowsDpapiV10 ? "windows" : "linux";
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Passwords", "LoginData.v43." + fixtureOs + ".sqlite"), Path.Combine(_profile.ProfileDirectory, "Login Data"), true);
        if (fixtureOs == "windows") File.WriteAllText(Path.Combine(_app.UserDataDirectory, "Local State"), "{\"os_crypt\":{\"encrypted_key\":\"" + Convert.ToBase64String("DPAPIsynthetic"u8) + "\"}}");
        var calls = 0;
        shell.Backup.PasswordBrowserState = () => ProcessPresence.Stopped;
        shell.Backup.PasswordKeyUnlocker = (_, _, _) =>
        {
            calls++; using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Passwords", "Crypto.synthetic.json")));
            return new PasswordKeyMaterial(source.Provider, Convert.FromHexString(json.RootElement.GetProperty(fixtureOs + "KeyHex").GetString()!));
        };
        Assert.Equal(0, calls); Assert.True(shell.Backup.CreateBackupCommand.CanExecute(null));
        await shell.Backup.CreateBackupAsync(); Assert.Equal(1, calls); Assert.True(shell.Backup.BackupSucceeded);
        Assert.Contains("Protected password profiles: 1", shell.Backup.BackupReport); Assert.DoesNotContain("fixture-user", shell.Backup.BackupReport);
        using var file = File.OpenRead(shell.Backup.Options.BackupPath);
        Assert.Equal(6, BackupArchive.Validate(file, "Synthetic-archive-4827").FormatVersion);
    }

    [Fact]
    public async Task PasswordRawFallbackIsExplicitThroughHostCallback()
    {
        AddData("passwords");
        using var shell = await Create(); shell.Installations[0].Profiles[0].IsSelected = true;
        shell.Backup.Options.Categories.Single(item => item.Id == "passwords").IsSelected = true;
        shell.Backup.Options.SelectedPasswordSource = Assert.Single(shell.Backup.Options.PasswordSources);
        shell.Backup.Options.Password = "Synthetic-archive-4827"; shell.Backup.Options.PasswordConfirmation = shell.Backup.Options.Password;
        shell.Backup.PasswordBrowserState = () => ProcessPresence.Stopped;
        File.WriteAllText(Path.Combine(_profile.ProfileDirectory, "Login Data"), "synthetic corrupt database");
        var choices = 0;
        shell.Backup.ConfirmRawPasswordPreservation = (warning, _) =>
        { choices++; Assert.Contains("corrupt", warning.ReasonDescription); return Task.FromResult(true); };
        await shell.Backup.CreateBackupAsync(); Assert.Equal(1, choices); Assert.True(shell.Backup.BackupSucceeded);
        Assert.Contains("Raw credential counts are unknown", shell.Backup.BackupReport);
        using var file = File.OpenRead(shell.Backup.Options.BackupPath);
        Assert.Equal(7, BackupArchive.Validate(file, "Synthetic-archive-4827").FormatVersion);
    }

    [Fact]
    public async Task PasswordSourceSurvivesSameScopeButIsClearedByRediscovery()
    {
        using var shell = await Create();
        var source = Assert.Single(shell.Backup.Options.PasswordSources); shell.Backup.Options.SelectedPasswordSource = source;
        shell.Activate(shell.Installations[0]); Assert.Same(source, shell.Backup.Options.SelectedPasswordSource);
        await shell.RefreshAsync(); Assert.Null(shell.Backup.Options.SelectedPasswordSource);
    }

}