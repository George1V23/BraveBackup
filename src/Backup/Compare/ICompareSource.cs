namespace BraveBackup.Backup.Compare;

/// <summary>One side of a comparison: an installed Brave, a profile, a backup or an export folder, exposed as a tree of working copies.</summary>
public interface ICompareSource : IDisposable
{
    /// <summary>Gets the text shown in the root picker.</summary>
    string Title { get; }

    /// <summary>Gets whether Apply may write results back into this source.</summary>
    bool CanWrite { get; }

    /// <summary>Gets the tree; its first level is the node the user picked.</summary>
    CompareNode Root { get; }
}
