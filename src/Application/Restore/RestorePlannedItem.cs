using BraveBackup.Backup.Discovery;
using BraveBackup.Backup.Restore;

namespace BraveBackup.Application.Restore;

/// <summary>One frozen mapping from a source profile in the backup to an existing destination profile.</summary>
public sealed record RestorePlannedItem(Guid SourceId, string SourceName, string InstallationName, string ProfileName,
    BraveAppInfo Installation, BraveProfileInfo Profile, IReadOnlyList<string>? Categories = null, BraveRestoreSelections? Selections = null)
{
    /// <summary>The categories to restore into this profile, in archive order; bookmarks only when none were given.</summary>
    public IReadOnlyList<string> EffectiveCategories => Categories is { Count: > 0 } ? Categories : ["bookmarks"];
}
