using BraveBackup.Backup.Restore;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BraveBackup.Core;
using BraveBackup.Application.Restore;
using BraveBackup.Platform;
using Microsoft.Data.Sqlite;
using BraveBackup.UI;
using BraveBackup.UI.ViewModels;
using BraveBackup.UI.Views;
using BraveBackup.Core.Archive;
using BraveBackup.Platform.Processes;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Categories.Passwords.Affiliation;
using BraveBackup.Backup.Categories.Passwords.Crypto;
using BraveBackup.Backup.Discovery;

// This opt-in desktop test must never discover or unlock a real browser profile.
if (!OperatingSystem.IsLinux())
    throw new PlatformNotSupportedException("This smoke runner exercises the Linux provider UI.");
var repo = Path.GetFullPath(args.Length == 1 ? args[0] : Directory.GetCurrentDirectory());
if (!File.Exists(Path.Combine(repo, "AGENTS.md")) ||
    !Directory.Exists(Path.Combine(repo, "tests", "Fixtures")))
    throw new ArgumentException("Run from the repository root or pass its absolute path.");
var root = Path.Combine(Path.GetTempPath(), "bravebackup-password-ui-preview-" + Guid.NewGuid().ToString("N"));
var profileDirectory = Path.Combine(root, "data", "Default");
Directory.CreateDirectory(profileDirectory); Directory.CreateDirectory(Path.Combine(root, "output"));
var fixtures = Path.Combine(repo, "tests", "Fixtures");
File.Copy(Path.Combine(fixtures, "Bookmarks.sample.json"), Path.Combine(profileDirectory, "Bookmarks"));
var database = Path.Combine(profileDirectory, "Login Data");
File.Copy(Path.Combine(fixtures, "Passwords", "LoginData.v43.linux.sqlite"), database);
using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
{ db.Open(); using var command = db.CreateCommand(); command.CommandText = "UPDATE password_notes SET key=''"; command.ExecuteNonQuery(); }
File.Copy(Path.Combine(fixtures, "Affiliations", "Affiliation.v7.synthetic.sqlite"), Path.Combine(profileDirectory, BraveAffiliationSnapshot.DatabaseFileName));
var app = new BraveAppInfo(BraveAppChannel.Stable, "1.102.13", "synthetic", Path.Combine(root, "data"));
var profile = new BraveProfileInfo("Synthetic profile", profileDirectory, Path.Combine(profileDirectory, "Bookmarks"));
var before = Directory.GetFiles(profileDirectory).ToDictionary(path => path, File.ReadAllBytes);
Trace.Listeners.Add(new ConsoleTraceListener());
return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
    .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
    .LogToTrace(Avalonia.Logging.LogEventLevel.Warning)
    .AfterSetup(_ => ((IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!).Startup += (_, _) =>
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        var window = (MainWindow)desktop.MainWindow!;
        var onOpened = typeof(MainWindow).GetMethod("OnOpened", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
        window.Opened -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), window, onOpened);
        (window.DataContext as ShellViewModel)?.Dispose();
        var shell = new ShellViewModel(() => [app], _ => [profile], _ => new BraveProfileSummary(1, 0));
        window.DataContext = shell;
        window.Width = 1160; window.Height = 860;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await shell.RefreshAsync(); shell.Activate(shell.Installations[0]);
                shell.SelectedTabIndex = ShellViewModel.ExportTabIndex;
                var csv = shell.PasswordCsvExport;
                csv.Destination = Path.Combine(root, "output", "passwords.csv");
                csv.PickDestination = _ => Task.FromResult<string?>(csv.Destination);
                csv.ConfirmPlaintextSave = (warning, token) => (Task<bool>)typeof(MainWindow)
                    .GetMethod("ConfirmPasswordCsvSaveAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [warning, token])!;
                csv.ObserveBrowserState = () => ProcessPresence.Stopped;
                csv.Unlock = (_, _) =>
                {
                    using var vectors = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtures, "Passwords", "Crypto.synthetic.json")));
                    return new PasswordKeyMaterial(PasswordEncryptionProvider.LinuxKeyringV11,
                        Convert.FromHexString(vectors.RootElement.GetProperty("linuxKeyHex").GetString()!));
                };
                await Task.Delay(300);
                var section = window.GetVisualDescendants().OfType<PasswordCsvExportView>().Single();
                var source = section.GetVisualDescendants().OfType<ComboBox>().Single();
                var export = section.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Export password CSV"));
                Check(source.SelectedItem is null && !export.IsEffectivelyEnabled, "source starts unselected and export is disabled");
                source.SelectedIndex = 0; await Task.Delay(100);
                Check(csv.SelectedPasswordSource is not null && export.IsEffectivelyEnabled, "provider selector binding enables ready CSV");
                var outer = window.GetVisualDescendants().OfType<ScrollViewer>()
                    .First(s => s.Content is StackPanel panel && panel.GetVisualDescendants().Contains(section));
                outer.Offset = new Vector(0, outer.Extent.Height); await Task.Delay(200);
                Check(section.Bounds.Height > 100 && section.Bounds.Width > 300, "CSV section has real laid-out bounds");
                var denied = csv.ExportCsvAsync();
                var dialog = await WaitDialog(desktop, "Save readable passwords?");
                Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(csv.Destination) == true), "real CSV warning contains full destination");
                Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("readable by anyone with file access") == true), "real CSV warning states plaintext risk");
                Click(dialog, "Cancel"); await denied;
                Check(!File.Exists(csv.Destination) && !csv.Succeeded, "CSV dialog Cancel publishes nothing");
                var accepted = csv.ExportCsvAsync(); dialog = await WaitDialog(desktop, "Save readable passwords?");
                Click(dialog, "Save plaintext CSV"); await accepted;
                Check(csv.Succeeded && File.Exists(csv.CompletedDestination), "CSV dialog approval saves synthetic CSV");
                Check(System.Text.RegularExpressions.Regex.IsMatch(csv.Report,
                    @"\ASource logins: [0-9]+; credential groups: [0-9]+; CSV rows: [0-9]+; excluded entries: [0-9]+; bytes: [0-9]+\z"),
                    "visible report contains counts only");
                await Task.Delay(150); outer.Offset = new Vector(0, outer.Extent.Height); await Task.Delay(200);
                var screenshot = Path.Combine(repo, "docs", "screenshots", "password-csv-section.png");
                using (var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
                { bitmap.Render(window); bitmap.Save(screenshot, PngBitmapEncoderOptions.Default); }
                foreach (var file in before) Check(file.Value.AsSpan().SequenceEqual(File.ReadAllBytes(file.Key)), "synthetic source bytes unchanged");
                // Backup tab: steps 2 and below stay hidden until a profile is selected; only existing categories are offered.
                shell.SelectedTabIndex = ShellViewModel.BackupTabIndex; await Task.Delay(200);
                bool Visible(string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text && t.IsEffectivelyVisible);
                Check(Visible("1   Select profiles"), "Backup step 1 is visible without a selection");
                Check(!Visible("2   Select data to include") && !Visible("3   Backup options") && !Visible("4   Backup summary"), "Backup steps 2-4 are hidden until a profile is selected");
                Check(!window.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Create Backup") && b.IsEffectivelyVisible), "Create Backup is hidden until a profile is selected");
                shell.Installations[0].Profiles[0].IsSelected = true; await Task.Delay(200);
                Check(Visible("2   Select data to include") && Visible("3   Backup options") && Visible("4   Backup summary"), "Backup steps 2-4 appear once a profile is selected");
                var titles = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.FontWeight == Avalonia.Media.FontWeight.SemiBold)
                    .Select(t => t.Text).ToHashSet();
                Check(titles.Contains("Bookmarks") && titles.Contains("Passwords") &&
                      !new[] { "Sessions", "Extensions", "Settings", "TabManagerPlus" }.Any(titles.Contains), "only categories existing in the selected profile are listed");
                shell.Installations[0].Profiles[0].IsSelected = false; await Task.Delay(200);
                Check(!Visible("2   Select data to include"), "deselecting the profile hides steps 2-4 again");
                // Exercise real archive-CSV dialogs without native key access.
                shell.SelectedTabIndex = ShellViewModel.BackupTabIndex;
                shell.Installations[0].Profiles[0].IsSelected = true;
                foreach (var category in shell.Backup.Options.Categories) category.IsSelected = category.Id == "passwords";
                shell.Backup.Options.SelectedPasswordSource = shell.Backup.Options.PasswordSources[0];
                shell.Backup.Options.ProtectPasswords = false; shell.Backup.Options.EncryptBackup = false;
                shell.Backup.Options.BackupPath = Path.Combine(root, "output", "csv-cancel.bravebackup");
                shell.Backup.PasswordBrowserState = () => ProcessPresence.Stopped;
                shell.Backup.PasswordKeyUnlocker = (_, state, token) => csv.Unlock!(state, token);
                shell.Backup.ConfirmPasswordCsvArchiveSave = (warning, token) => (Task<bool>)typeof(MainWindow)
                    .GetMethod("ConfirmPasswordCsvArchiveSaveAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [warning, token])!;
                var declinedArchive = shell.Backup.CreateBackupAsync();
                dialog = await WaitDialog(desktop, "Save password CSV inside backup?");
                Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(shell.Backup.Options.BackupPath) == true), "archive CSV dialog shows full destination");
                Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("readable by anyone with file access") == true), "archive CSV dialog states plaintext risk");
                Click(dialog, "Cancel backup"); await declinedArchive;
                Check(!shell.Backup.BackupSucceeded && !File.Exists(shell.Backup.Options.BackupPath), "archive CSV dialog Cancel publishes nothing");
                var closedArchive = shell.Backup.CreateBackupAsync(); dialog = await WaitDialog(desktop, "Save password CSV inside backup?");
                dialog.Close(); await closedArchive;
                Check(!shell.Backup.BackupSucceeded && !File.Exists(shell.Backup.Options.BackupPath), "closing archive CSV dialog declines saving");
                foreach (var encryptedCsv in new[] { false, true })
                {
                    shell.Backup.Options.EncryptBackup = encryptedCsv;
                    shell.Backup.Options.Password = "Synthetic-archive-key-4827"; shell.Backup.Options.PasswordConfirmation = shell.Backup.Options.Password;
                    shell.Backup.Options.BackupPath = Path.Combine(root, "output", encryptedCsv ? "csv-encrypted.bravebackup" : "csv-plain.bravebackup");
                    var saveCsvArchive = shell.Backup.CreateBackupAsync(); dialog = await WaitDialog(desktop, "Save password CSV inside backup?");
                    Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(encryptedCsv ? "after decrypting" : "unencrypted archive") == true), "archive CSV dialog explains actual encryption state");
                    if (!encryptedCsv)
                    {
                        using var warningBitmap = new RenderTargetBitmap(new PixelSize((int)dialog.Bounds.Width, (int)dialog.Bounds.Height), new Vector(96, 96));
                        warningBitmap.Render(dialog);
                        warningBitmap.Save(Path.Combine(repo, "docs", "screenshots", "password-csv-archive-confirmation.png"), PngBitmapEncoderOptions.Default);
                    }
                    Click(dialog, "Save backup with CSV"); await saveCsvArchive;
                    Check(shell.Backup.BackupSucceeded, "real archive CSV approval publishes backup");
                    using var csvInput = File.OpenRead(shell.Backup.Options.BackupPath);
                    Check(BackupArchive.Validate(csvInput, encryptedCsv ? "Synthetic-archive-key-4827" : null).FormatVersion == 8, "CSV archive validates as v8");
                }
                shell.Backup.Options.BackupPath = Path.Combine(root, "output", "csv-operation-cancel.bravebackup");
                shell.Backup.Options.EncryptBackup = false;
                var cancelledArchive = shell.Backup.CreateBackupAsync(); dialog = await WaitDialog(desktop, "Save password CSV inside backup?");
                shell.Backup.CancelBackup(); await cancelledArchive;
                Check(!dialog.IsVisible && !File.Exists(shell.Backup.Options.BackupPath), "operation cancellation closes CSV archive dialog without saving");
                foreach (var file in before) Check(file.Value.AsSpan().SequenceEqual(File.ReadAllBytes(file.Key)), "CSV archive source bytes unchanged");
                shell.Backup.Options.ProtectPasswords = true; shell.Backup.Options.EncryptBackup = true;
                // Read-only Restore phase 1 against the synthetic archive created above.
                shell.SelectedTabIndex = ShellViewModel.RestoreTabIndex;
                var restore = shell.RestorePreview;
                restore.SourcePath = Path.Combine(root, "output", "csv-encrypted.bravebackup");
                var previewDeadline = DateTime.UtcNow.AddSeconds(15);
                while (restore.IsBusy && DateTime.UtcNow < previewDeadline) await Task.Delay(25);
                Check(!restore.IsBusy && restore.NeedsUnlock && restore.Installations.Count == 0, "Restore waits for explicit archive unlock");
                var restoreView = window.GetVisualDescendants().OfType<RestorePreviewView>().Single();
                Check(restoreView.GetVisualDescendants().OfType<TextBox>().Any(box => box.PasswordChar == '●'), "Restore password field is masked");
                restore.Password = "Synthetic-archive-key-4827"; await restore.UnlockAsync(); await Task.Delay(200);
                Check(restore.Installations.Count == 1 && restore.Summary.Contains("format: 8"), "Restore renders validated archive inventory");
                Check(restoreView.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("Password CSV") == true), "Restore displays password representation without credential values");
                using (var restoreBitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
                {
                    restoreBitmap.Render(window);
                    restoreBitmap.Save(Path.Combine(repo, "docs", "screenshots", "restore-phase1-preview.png"), PngBitmapEncoderOptions.Default);
                }
                var planning = restore.Planning;
                var planningView = window.GetVisualDescendants().OfType<RestorePlanningView>().Single();
                var sourceChoice = planning.Groups.Single().Profiles.Single();
                Check(!sourceChoice.IsSelected, "Restore source choices start unselected");
                var profileBox = planningView.GetVisualDescendants().OfType<ComboBox>().Single(box => box.PlaceholderText == "Choose existing profile");
                Check(profileBox.SelectedItem is null && sourceChoice.SelectedInstallation is not null && planning.DestinationInstallationName.Length > 0,
                    "Restore destination installation is preselected and the destination profile starts empty");
                var sourceCheck = planningView.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, sourceChoice.Name));
                sourceCheck.IsChecked = true; await Task.Delay(100);
                Check(sourceChoice.IsSelected, "Restore source checkbox binding selects only archived source");
                Check(planningView.GetVisualDescendants().OfType<CheckBox>().Where(box => !ReferenceEquals(box, sourceCheck)).All(box => !box.IsEffectivelyEnabled), "unsupported restore categories remain disabled");
                profileBox.SelectedIndex = 0; await Task.Delay(100);
                Check(sourceChoice.SelectedProfile is not null && sourceChoice.DestinationPath == profileDirectory, "Restore mapping bindings show exact destination path");
                planning.ObserveBrowserState = _ => ProcessPresence.Stopped;
                await planning.RecheckAsync();
                Check(sourceChoice.CheckResult.StartsWith("Closed"), "Restore Recheck reports controlled closed-browser status");
                Check(planning.Availability.Contains("None of the selected profiles"), "Restore is not offered when no selected category can be restored");
                var restoreScroll = restoreView.GetVisualDescendants().OfType<ScrollViewer>().First();
                restoreScroll.Offset = new Vector(0, restoreScroll.Extent.Height); await Task.Delay(200);
                using (var planningBitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
                {
                    planningBitmap.Render(window);
                    planningBitmap.Save(Path.Combine(repo, "docs", "screenshots", "restore-phase2-mapping.png"), PngBitmapEncoderOptions.Default);
                }
                var safetyView = window.GetVisualDescendants().OfType<RestoreSafetyOptionsView>().Single();
                Check(safetyView.GetVisualDescendants().OfType<TextBox>().Count(box => box.PasswordChar == '●') == 2,
                    "safety encryption and confirmation fields are masked");
                restore.Safety.UseCustomLocation = true; restore.Safety.Folder = Path.Combine(root, "output");
                restore.Safety.Password = "Synthetic-safety-password";
                restore.Safety.Confirmation = "different-synthetic-password";
                await Task.Delay(100);
                Check(safetyView.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("do not match") == true),
                    "safety password mismatch is visible");
                restore.Safety.Confirmation = restore.Safety.Password;
                await Task.Delay(100);
                Check(restore.Safety.IsValid, "valid safety settings alone do not start a restore");
                restoreScroll.Offset = new Vector(0, restoreScroll.Extent.Height); await Task.Delay(200);
                using (var safetyBitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
                {
                    safetyBitmap.Render(window);
                    safetyBitmap.Save(Path.Combine(repo, "docs", "screenshots", "restore-safety-settings.png"), PngBitmapEncoderOptions.Default);
                }
                restore.Password = "synthetic-not-retained";
                shell.SelectedTabIndex = ShellViewModel.BackupTabIndex;
                Check(restore.Safety.Password.Length == 0 && restore.Safety.Confirmation.Length == 0,
                    "leaving Restore clears independent safety secrets");
                Check(restore.Password.Length == 0 && restore.Installations.Count == 0, "leaving Restore clears password and preview");
                foreach (var file in before) Check(file.Value.AsSpan().SequenceEqual(File.ReadAllBytes(file.Key)), "Restore inspection leaves source profile bytes unchanged");
                // Exercise raw fallback with a deliberately corrupt synthetic database and actual UI dispatcher.
                File.WriteAllText(database, "synthetic corrupt password database");
                shell.SelectedTabIndex = ShellViewModel.BackupTabIndex;
                shell.Installations[0].Profiles[0].IsSelected = true;
                foreach (var category in shell.Backup.Options.Categories) category.IsSelected = category.Id == "passwords";
                shell.Backup.Options.SelectedPasswordSource = shell.Backup.Options.PasswordSources[0];
                shell.Backup.Options.Password = "Synthetic-archive-key-4827"; shell.Backup.Options.PasswordConfirmation = shell.Backup.Options.Password;
                shell.Backup.Options.BackupPath = Path.Combine(root, "output", "raw.bravebackup");
                shell.Backup.PasswordBrowserState = () => ProcessPresence.Stopped;
                shell.Backup.ConfirmRawPasswordPreservation = (warning, token) => (Task<bool>)typeof(MainWindow)
                    .GetMethod("ConfirmRawPasswordPreservationAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [warning, token])!;
                var raw = shell.Backup.CreateBackupAsync(); dialog = await WaitDialog(desktop, "Password capture could not complete");
                Check(dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("corrupt") == true), "raw warning explains capture issue");
                Click(dialog, "Preserve raw files"); await raw;
                Check(shell.Backup.BackupSucceeded, "real raw-preservation approval creates encrypted archive");
                using (var input = File.OpenRead(shell.Backup.Options.BackupPath)) Check(BackupArchive.Validate(input, "Synthetic-archive-key-4827").FormatVersion == 7, "raw archive validates as v7");
                // Bookmarks-only restore through the real Restore page: review, confirm, checklist, rollback.
                var sampleBytes = File.ReadAllBytes(Path.Combine(profileDirectory, "Bookmarks"));
                shell.SelectedTabIndex = ShellViewModel.BackupTabIndex; shell.Installations[0].Profiles[0].IsSelected = true;
                foreach (var category in shell.Backup.Options.Categories) category.IsSelected = category.Id == "bookmarks";
                shell.Backup.Options.EncryptBackup = false; shell.Backup.Options.BackupPath = Path.Combine(root, "output", "bookmarks.bravebackup");
                await shell.Backup.CreateBackupAsync(); Check(shell.Backup.BackupSucceeded, "bookmarks-only archive created for the restore smoke");
                File.WriteAllText(Path.Combine(profileDirectory, "Bookmarks"), "{\"roots\":{},\"version\":1,\"edited\":true}");
                var editedBytes = File.ReadAllBytes(Path.Combine(profileDirectory, "Bookmarks"));
                shell.SelectedTabIndex = ShellViewModel.RestoreTabIndex;
                var execution = restore.Execution;
                execution.CreateSession = (archive, pw, items, folder, safety, token) => BraveProfileRestoreSession.Create(archive, pw, items, folder, safety, () => ProcessPresence.Stopped, token);
                restore.SourcePath = shell.Backup.Options.BackupPath;
                for (var wait = 0; wait < 200 && !restore.Planning.HasSource; wait++) await Task.Delay(50);
                Check(restore.Planning.HasSource, "bookmarks archive validated on the Restore page");
                var row = restore.Planning.Groups.Single().Profiles.Single();
                Check(row.Categories.Single().IsSupported && !row.Categories.Single().IsSelected, "bookmarks category is enabled but starts unselected");
                var restoreButton = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Restore"));
                Check(!restoreButton.IsEffectivelyEnabled, "Restore starts disabled");
                row.IsSelected = true; row.SelectedInstallation = row.TargetInstallations[0]; row.SelectedProfile = row.TargetProfiles[0]; row.SelectAllSupportedCommand.Execute(null);
                restore.Planning.ObserveBrowserState = _ => ProcessPresence.Stopped; await restore.Planning.RecheckAsync();
                restore.Safety.UseCustomLocation = true; restore.Safety.Folder = Path.Combine(root, "output"); restore.Safety.Password = "Synthetic-safety-password"; restore.Safety.Confirmation = restore.Safety.Password;
                await Task.Delay(150); Check(restoreButton.IsEffectivelyEnabled, "Restore enables once every prerequisite is met");
                Check(window.GetVisualDescendants().OfType<SelectableTextBlock>().Any(t => t.Text?.Contains("bookmarks") == true && t.Text.Contains("→")),
                    "the summary beside the selection lists what will be replaced");
                Check(File.ReadAllBytes(Path.Combine(profileDirectory, "Bookmarks")).AsSpan().SequenceEqual(editedBytes), "nothing is written before Restore is pressed");
                await Task.Delay(250);
                using (var reviewBitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
                { reviewBitmap.Render(window); reviewBitmap.Save(Path.Combine(repo, "docs", "screenshots", "restore-execution-review.png"), PngBitmapEncoderOptions.Default); }
                Click(window, "Restore");
                for (var wait = 0; wait < 600 && execution.Phase != RestorePhase.Completed; wait++) await Task.Delay(50);
                Check(execution.Phase == RestorePhase.Completed, "confirmed restore completes");
                Check(File.ReadAllBytes(Path.Combine(profileDirectory, "Bookmarks")).AsSpan().SequenceEqual(sampleBytes), "restore writes the exact backed-up bookmarks");
                await Task.Delay(200);
                Check(window.GetVisualDescendants().OfType<CheckBox>().Any(c => c.IsChecked == true && c.Content?.ToString()?.Contains("Bookmarks") == true), "checklist shows the restored component as checked");
                Check(window.GetVisualDescendants().OfType<ProgressBar>().Any(b => b.IsVisible && b.Value == 100), "progress bar reaches 100 percent");
                restoreScroll.Offset = new Vector(0, restoreScroll.Extent.Height); await Task.Delay(250);
                using (var doneBitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
                { doneBitmap.Render(window); doneBitmap.Save(Path.Combine(repo, "docs", "screenshots", "restore-execution-completed.png"), PngBitmapEncoderOptions.Default); }
                Click(window, "Roll back this restore…"); await Task.Delay(100); Click(window, "Roll back");
                for (var wait = 0; wait < 600 && execution.Phase != RestorePhase.RolledBack; wait++) await Task.Delay(50);
                Check(execution.Phase == RestorePhase.RolledBack && File.ReadAllBytes(Path.Combine(profileDirectory, "Bookmarks")).AsSpan().SequenceEqual(editedBytes), "rollback restores the exact pre-restore bookmarks");
                Check(Directory.GetFiles(Path.Combine(root, "output"), "*.safety.encrypted").Length == 1, "encrypted safety backup is retained");
                Click(window, "Done"); await Task.Delay(100);
                Check(execution.Phase == RestorePhase.Idle && restore.Safety.Password.Length == 0, "Done clears the operation and safety secrets");
                // Sync & Merge window: two synthetic installations side by side, rendered for review.
                var otherProfile = Path.Combine(root, "data2", "Default"); Directory.CreateDirectory(otherProfile);
                File.WriteAllText(Path.Combine(otherProfile, "Bookmarks"), File.ReadAllText(Path.Combine(fixtures, "Bookmarks.sample.json")) + " ");
                File.WriteAllText(Path.Combine(otherProfile, "Preferences"), "{}");
                var extraProfile = Path.Combine(root, "data", "Profile 1"); Directory.CreateDirectory(extraProfile);
                File.WriteAllText(Path.Combine(extraProfile, "Bookmarks"), File.ReadAllText(Path.Combine(fixtures, "Bookmarks.sample.json")));
                var otherApp = new BraveAppInfo(BraveAppChannel.Beta, "1.103.1", "synthetic", Path.Combine(root, "data2"));
                var compare = new SyncMergeWindow([app, otherApp]); compare.Width = 1000; compare.Height = 520; compare.Show();
                var compareModel = (CompareWindowViewModel)compare.DataContext!;
                compareModel.LeftChoice = compareModel.RootChoices[0];
                compareModel.RightChoice = compareModel.RootChoices.First(c => c.Label.Contains("Beta") && c.Label.Contains("all profiles"));
                await Task.Delay(1500);
                static IEnumerable<CompareTreeItem> All(IEnumerable<CompareTreeItem> items) => items.SelectMany(i => new[] { i }.Concat(All(i.Children)));
                Check(All(compareModel.LeftRoots).Count() >= 4 && All(compareModel.RightRoots).Count() >= 4, "Sync & Merge window shows installation, profile and component rows on each side");
                Check(All(compareModel.LeftRoots).Any(r => r.Status == BraveBackup.Backup.Compare.CompareStatus.Differs), "differing bookmarks are flagged");
                var leftBookmarks = All(compareModel.LeftRoots).Last(r => r.Name == "Bookmarks");
                var rightBookmarks = All(compareModel.RightRoots).First(r => r.Name == "Bookmarks");
                compareModel.LeftSelected = leftBookmarks; await Task.Delay(100);
                Check(compareModel.RightSelected is null && compareModel.LeftSelected == leftBookmarks, "selecting on one side leaves the other side unselected");
                compareModel.RightSelected = rightBookmarks; await Task.Delay(100);
                Check(compareModel.LeftSelected == leftBookmarks && compareModel.AlignCommand.CanExecute(null), "each side keeps its own selection and Align is enabled for the same category");
                static List<CompareTreeItem> VisibleRows(IEnumerable<CompareTreeItem> items) => items.SelectMany(i => new[] { i }.Concat(i.IsExpanded ? VisibleRows(i.Children) : [])).ToList();
                // Without a selection Align lines up every counterpart pair.
                compareModel.LeftSelected = null; compareModel.RightSelected = null;
                compareModel.AlignCommand.Execute(null); await Task.Delay(300);
                var leftRows = VisibleRows(compareModel.LeftRoots); var rightRows = VisibleRows(compareModel.RightRoots);
                var lDefault = leftRows.First(r => r.Name == "Default"); var rDefault = rightRows.First(r => r.Name == "Default");
                var lMarks = lDefault.Children.First(c => c.Name == "Bookmarks"); var rMarks = rDefault.Children.First(c => c.Name == "Bookmarks");
                Console.WriteLine("LEFT : " + string.Join(", ", leftRows.Select(r => r.IsSpacer ? "·" : r.Name)));
                Console.WriteLine("RIGHT: " + string.Join(", ", rightRows.Select(r => r.IsSpacer ? "·" : r.Name)));
                Check(leftRows.IndexOf(lDefault) == rightRows.IndexOf(rDefault) && leftRows.IndexOf(lMarks) == rightRows.IndexOf(rMarks) && leftRows.Count == rightRows.Count,
                    "Align lines up every counterpart row and both sides end with equal length");
                Check(rightRows.FindIndex(r => r.Name == "Settings") < leftRows.FindIndex(r => r.Name == "Profile 1"), "a component of a profile is not pushed below the next profile of the other side");
                Check(rightRows.Any(r => r.IsSpacer) && leftRows.Any(r => r.IsSpacer), "blank rows were added on both sides where one side has extra rows");
                var leftDefault = All(compareModel.LeftRoots).First(r => r.Name == "Default"); var rightDefault = All(compareModel.RightRoots).First(r => r.Name == "Default");
                leftDefault.IsExpanded = false; await Task.Delay(100);
                Check(!rightDefault.IsExpanded, "while aligned, collapsing a node collapses its counterpart on the other side");
                leftDefault.IsExpanded = true; await Task.Delay(100);
                Check(rightDefault.IsExpanded && VisibleRows(compareModel.LeftRoots).Count == VisibleRows(compareModel.RightRoots).Count, "expanding it again expands the counterpart and keeps the rows aligned");
                var compareShot = Path.Combine(repo, "docs", "screenshots", "sync-merge-window.png");
                using (var compareBitmap = new RenderTargetBitmap(new PixelSize((int)compare.Bounds.Width, (int)compare.Bounds.Height), new Vector(96, 96)))
                { compareBitmap.Render(compare); compareBitmap.Save(compareShot, PngBitmapEncoderOptions.Default); }
                compare.FindControl<TreeView>("LeftTree")!.MaxHeight = 100; compare.FindControl<TreeView>("RightTree")!.MaxHeight = 100; await Task.Delay(400);
                var scrollers = compare.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.Extent.Height > v.Viewport.Height).ToList();
                Check(scrollers.Count == 2, "both trees scroll when the window is small");
                scrollers[0].Offset = new Vector(0, 40); await Task.Delay(200);
                Check(Math.Abs(scrollers[1].Offset.Y - scrollers[0].Offset.Y) < 1, "scrolling one tree scrolls the other");
                // An installation on the left against a single profile on the right: aligning a left profile with the right root must not push it past the whole left tree.
                compareModel.LeftChoice = compareModel.RootChoices.First(c => c.Label.Contains("Stable") && c.Label.Contains("all profiles"));
                compareModel.RightChoice = compareModel.RootChoices.First(c => c.Label.Contains("Beta /"));
                await Task.Delay(1500);
                var leftProfile = All(compareModel.LeftRoots).First(r => r.Name == "Profile 1"); var rightRoot = compareModel.RightRoots[0];
                compareModel.LeftSelected = leftProfile; compareModel.RightSelected = rightRoot; await Task.Delay(100);
                compareModel.AlignCommand.Execute(null); await Task.Delay(300);
                var lRows = VisibleRows(compareModel.LeftRoots); var rRows = VisibleRows(compareModel.RightRoots);
                Console.WriteLine("LEFT : " + string.Join(", ", lRows.Select(r => r.IsSpacer ? "·" : r.Name)));
                Console.WriteLine("RIGHT: " + string.Join(", ", rRows.Select(r => r.IsSpacer ? "·" : r.Name)));
                Check(lRows.IndexOf(leftProfile) == rRows.IndexOf(rightRoot), "a profile of an installation lines up with a profile root on the same row");
                Check(rRows.Count(r => r.IsSpacer) <= lRows.IndexOf(leftProfile), "only the rows above it are padded, the profile is not pushed down past the installation tree");
                // Beta on the left, Stable on the right: align the profiles, then a Bookmarks with the Bookmarks of another profile. The rest must not jump around.
                compareModel.LeftChoice = compareModel.RootChoices.First(c => c.Label.Contains("Beta") && c.Label.Contains("all profiles"));
                compareModel.RightChoice = compareModel.RootChoices.First(c => c.Label.Contains("Stable") && c.Label.Contains("all profiles"));
                await Task.Delay(1500);
                compareModel.LeftSelected = null; compareModel.RightSelected = null; compareModel.AlignCommand.Execute(null); await Task.Delay(200);
                var bLeft = All(compareModel.LeftRoots).First(r => r.Name == "Default").Children.First(c => c.Name == "Bookmarks");
                var bRight = All(compareModel.RightRoots).First(r => r.Name == "Profile 1").Children.First(c => c.Name == "Bookmarks");
                compareModel.LeftSelected = bLeft; compareModel.RightSelected = bRight; await Task.Delay(100);
                compareModel.AlignCommand.Execute(null); await Task.Delay(300);
                var xl = VisibleRows(compareModel.LeftRoots); var xr = VisibleRows(compareModel.RightRoots);
                Console.WriteLine("LEFT : " + string.Join(", ", xl.Select(r => r.IsSpacer ? "·" : r.Name)));
                Console.WriteLine("RIGHT: " + string.Join(", ", xr.Select(r => r.IsSpacer ? "·" : r.Name)));
                var anchorRow = xl.IndexOf(bLeft);
                Check(anchorRow == xr.IndexOf(bRight), "the two chosen Bookmarks are on the same row");
                Check(xl.Count > anchorRow + 1 && xl[anchorRow + 1].Name == "Settings", "the following Settings row stays right under its Bookmarks instead of jumping down");
                Check(xl.FindIndex(r => r.Name == "Default") == xr.FindIndex(r => r.Name == "Default") && xl.FindIndex(r => r.Name == "Default") == 1, "rows above the chosen pair that were already aligned (installation, profile) stay aligned");
                compare.Close();
                Console.WriteLine("SCREENSHOT " + screenshot);
                desktop.Shutdown();
            }
            catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
        });
    }).StartWithClassicDesktopLifetime([]);

/// <summary>Records a value-free assertion, failing the desktop run on mismatch.</summary>
static void Check(bool condition, string label)
{ if (!condition) throw new InvalidOperationException(label); Console.WriteLine("PASS " + label); }
/// <summary>Invokes a real dialog button through its Avalonia click handler.</summary>
static void Click(Window window, string label)
{
    var button = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
    typeof(Button).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, null);
}
/// <summary>Waits for a real owned dialog with a bounded deadline.</summary>
static async Task<Window> WaitDialog(IClassicDesktopStyleApplicationLifetime desktop, string title)
{
    var deadline = DateTime.UtcNow.AddSeconds(15);
    while (DateTime.UtcNow < deadline)
    {
        var dialog = desktop.Windows.FirstOrDefault(w => w.Title == title);
        if (dialog is not null) { await Task.Delay(100); return dialog; }
        await Task.Delay(25);
    }
    throw new TimeoutException("Expected synthetic dialog: " + title);
}
