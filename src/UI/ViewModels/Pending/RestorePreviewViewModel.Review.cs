using BraveBackup.Backup.Restore;
using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Passwords.Restore;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Discovery;
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BraveBackup.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UI.ViewModels;

/// <summary>One selected category with independently captured destination metadata.</summary>
public sealed record RestoreReviewedTarget(Guid SourceProfileId, BraveAppInfo Installation, BraveProfileInfo Profile, string Category)
{
    /// <summary>Gets the displayed name of the reviewed category.</summary>
    public string CategoryName => Category switch
    {
        "bookmarks" => "Bookmarks",
        "settings" => "Settings",
        "passwords" => "Saved passwords",
        "sessions" => "Persisted Sessions",
        "tabmanagerplus" => "Tab Manager Plus saved windows",
        _ => "Extension local storage"
    };

    internal ExtensionLocalRestoreSelection? Extension { get; init; }
    internal NativeSessionRestoreSelection? Session { get; init; }
    internal TabManagerPlusRestoreSelection? TabManagerPlus { get; init; }
    internal PasswordRestoreSelection? Passwords { get; init; }

    /// <summary>Gets the exact file or directory that the confirmed restore can replace.</summary>
    public string DestinationPath => Category switch
    {
        "extensions" when Extension is { } extension =>
            Path.Combine(Profile.ProfileDirectory, BraveExtensionLocalRestore.ParentName, extension.Id),
        "tabmanagerplus" when TabManagerPlus is not null =>
            Path.Combine(Profile.ProfileDirectory, BraveExtensionLocalRestore.ParentName, BraveTabManagerPlusLocalRestore.ExtensionId),
        "sessions" when Session is { } session =>
            Path.Combine(Profile.ProfileDirectory, BraveNativeSessionRestore.ParentName, session.FileName),
        _ => Path.Combine(Profile.ProfileDirectory, BraveProfileRestorePlan.TargetFileName(Category))
    };
}

/// <summary>A write-free review of the exact archive, destinations and encrypted artifact paths.</summary>
public sealed record RestoreReview(string ArchivePath, Guid ArchiveId, string SourceSha256, Guid OperationId,
    string SafetyPath, string JournalPath, string RestartRecordPath,
    IReadOnlyList<RestoreReviewedTarget> Targets, string DestinationSummary);

public partial class RestorePreviewViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReview), nameof(ReviewSummary))]
    private RestoreReview? _review;

    [ObservableProperty] private string _reviewError = string.Empty;
    public bool HasReview => Review is not null;
    public string ReviewSummary => Review is { } review
        ? $"Source backup\n{review.ArchivePath}\n\n{review.DestinationSummary}\n\n" +
          $"Encrypted safety backup\n{review.SafetyPath}\n\nRecovery journal\n{review.JournalPath}\n\n" +
          $"Encrypted restart record\n{review.RestartRecordPath}"
        : string.Empty;

    private bool CanReviewRestore() => !_disposed && !IsRestoreActive && !IsBusy && Planning.ReadyForReview && Safety.ValidationError is null;

    private void OnSafetySettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RestoreSafetyOptionsViewModel.Folder)
            or nameof(RestoreSafetyOptionsViewModel.Password) or nameof(RestoreSafetyOptionsViewModel.Confirmation))
            InvalidateReview();
    }

    partial void OnReviewChanged(RestoreReview? value) => ConfirmRestoreCommand.NotifyCanExecuteChanged();

    private void InvalidateReview()
    {
        Review = null;
        ReviewError = string.Empty;
        ReviewRestoreCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Freezes the reviewed source identity and the exact paths for this proposed operation.</summary>
    [RelayCommand(CanExecute = nameof(CanReviewRestore))]
    private void ReviewRestore()
    {
        if (!CanReviewRestore() || Planning.ReviewedSource is not { } source) return;
        InvalidateReview();
        try
        {
            var operationId = Guid.NewGuid();
            var artifacts = new RestoreArtifactScope(operationId, Safety.FullFolder, source.Path, Planning.KnownBrowserRoots);
            var profiles = Planning.Groups.SelectMany(group => group.Profiles.Where(profile => profile.IsSelected)
                .Select(profile => (group.Name, Profile: profile))).ToArray();
            var targets = profiles.SelectMany(row =>
            {
                var installation = row.Profile.SelectedInstallation!.Info with
                {
                    UserDataDirectory = Path.GetFullPath(row.Profile.SelectedInstallation.Info.UserDataDirectory)
                };
                var profile = row.Profile.SelectedProfile!.Info with { ProfileDirectory = row.Profile.DestinationPath };
                return row.Profile.Categories.Where(category => category.IsSelected && category.IsSupported)
                    .SelectMany(category => category.Id == "extensions"
                        ? row.Profile.ExtensionTargets.Select(extension =>
                            new RestoreReviewedTarget(row.Profile.SourceId, installation, profile, category.Id)
                                { Extension = extension })
                        : [new RestoreReviewedTarget(row.Profile.SourceId, installation, profile, category.Id)
                            {
                                Session = category.Id == "sessions" ? row.Profile.SessionTarget : null,
                                TabManagerPlus = category.Id == "tabmanagerplus" ? row.Profile.TabManagerPlusTarget : null,
                                Passwords = category.Id == "passwords" ? row.Profile.PasswordTarget : null
                            }]);
            }).ToArray();

            var targetsBySource = targets.ToLookup(target => target.SourceProfileId);
            var summary = profiles.Select(row =>
            {
                var files = targetsBySource[row.Profile.SourceId].Select(target =>
                {
                    return target.Category switch
                    {
                        "bookmarks" => $"Replace Bookmarks at {target.DestinationPath}",
                        "settings" => $"Apply stored Settings to {target.DestinationPath}",
                        "passwords" => $"Replace saved logins in {target.DestinationPath}",
                        "sessions" => $"Replace the persisted Session file at {target.DestinationPath}",
                        "tabmanagerplus" => $"Replace Tab Manager Plus saved windows in {target.DestinationPath}",
                        _ => $"Replace Local store for extension {target.Extension!.Id} (version {target.Extension.Version}) at {target.DestinationPath}"
                    };
                });
                return $"{row.Name} / {row.Profile.Name} → {row.Profile.SelectedInstallation!.Name} / {row.Profile.SelectedProfile!.Name}\n" +
                       string.Join("\n", files);
            });
            var description = string.Join("\n\n", summary);
            if (targets.Any(target => target.Category == "settings"))
                description += "\n\nSettings applies the choices stored in the archive. A choice absent from the archive keeps its destination value.";
            if (targets.Any(target => target.Extension is not null))
                description += "\n\nExtension selection replaces only the listed existing Local stores with the archived snapshots.";
            if (targets.Any(target => target.Session is not null))
                description += "\n\nSessions replaces the listed last-persisted window and tab snapshot. Brave's startup settings control whether those windows reopen.";
            if (targets.Any(target => target.TabManagerPlus is not null))
                description += "\n\nTab Manager Plus replaces the entire saved-window collection and keeps other Local settings. An empty backup collection clears the saved windows.";
            if (targets.Any(target => target.Passwords is not null))
                description += "\n\nPasswords replaces saved logins in the listed local stores, including password notes. " +
                               "An empty store clears saved logins. Blocked and federated entries are kept. " +
                               "Rollback restores the original database, including the temporary login.";
            Review = new(source.Path, source.Id, source.Hash, operationId, artifacts.SafetyPath, artifacts.JournalPath, artifacts.RestartRecordPath,
                Array.AsReadOnly(targets), description);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            ReviewError = "Choose an accessible safety-backup folder outside all detected Brave data.";
        }
    }

    /// <summary>Discards prepared review details without changing the form or creating files.</summary>
    [RelayCommand]
    private void CancelReview() => InvalidateReview();
}
