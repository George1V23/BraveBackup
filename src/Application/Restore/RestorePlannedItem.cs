using BraveBackup.Backup.Discovery;

namespace BraveBackup.Application.Restore;

/// <summary>One frozen mapping from a source profile in the backup to an existing destination profile.</summary>
public sealed record RestorePlannedItem(Guid SourceId, string SourceName, string InstallationName, string ProfileName,
    BraveAppInfo Installation, BraveProfileInfo Profile);
