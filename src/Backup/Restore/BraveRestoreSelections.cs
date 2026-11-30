using BraveBackup.Backup.Categories.Extensions;
using BraveBackup.Backup.Categories.Sessions;
using BraveBackup.Backup.Categories.TabManagerPlus;
using BraveBackup.Backup.Categories.Passwords.Restore;

namespace BraveBackup.Backup.Restore;

/// <summary>
/// What the destination check verified for one source profile: the extensions whose Local stores can be replaced, the native Session file, the
/// Tab Manager Plus store and the password store. Created only by the check that reviewed the real destination; the restore refuses a category
/// that has no selection.
/// </summary>
public sealed class BraveRestoreSelections
{
    internal IReadOnlyList<ExtensionLocalRestoreSelection> Extensions { get; init; } = [];
    internal NativeSessionRestoreSelection? Session { get; init; }
    internal TabManagerPlusRestoreSelection? TabManagerPlus { get; init; }
    internal PasswordRestoreSelection? Passwords { get; init; }

    internal static BraveRestoreSelections Of(IReadOnlyList<ExtensionLocalRestoreSelection> extensions, NativeSessionRestoreSelection? session,
        TabManagerPlusRestoreSelection? tabManagerPlus, PasswordRestoreSelection? passwords) =>
        new() { Extensions = extensions, Session = session, TabManagerPlus = tabManagerPlus, Passwords = passwords };
}
