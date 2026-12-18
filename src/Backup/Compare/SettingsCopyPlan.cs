using System.Text.Json;
using BraveBackup.Backup.Categories.Settings;
using BraveBackup.Backup.Restore;
using BraveBackup.Core.Archive;
using BraveBackup.Core.Portable;
using BraveBackup.Platform.Processes;

namespace BraveBackup.Backup.Compare;

/// <summary>
/// Copying chosen settings from one compared Settings component to another. The result is the target's own seven settings with the chosen ones taken from the
/// source. Into an installed profile it is written by <see cref="CreateSession"/>, through the restore engine (Brave closed, automatic safety backup first,
/// exact rollback), and only after the live profile's settings still match the copy that was compared; every preference that is not one of the seven stays
/// as it is. Into a backup it is written by <see cref="WriteBack"/> (the old file is kept as <c>.previous</c>).
/// </summary>
public static class SettingsCopyPlan
{
    /// <summary>Gets whether the node is an installed profile's Settings (written through the restore engine).</summary>
    public static bool IsLive(CompareNode target) => target is { Category: "settings", Staged: not null, App: not null, Profile: not null, LivePath: not null };

    /// <summary>Gets whether the node is a Settings component that a copy can write into: an installed profile or a backup.</summary>
    public static bool CanWrite(CompareNode target) => IsLive(target) || target is { Category: "settings", Staged: not null, WriteBack: ArchiveTarget };

    /// <summary>The keys of the seven supported settings shown for a Settings component, in display order.</summary>
    public static IReadOnlyList<string> Keys(CompareNode component) =>
        component.Leaves?.Children.Select(c => c.Key).ToList() ?? [];

    /// <summary>
    /// Builds the new settings of <paramref name="target"/>: its own seven settings, with each key of <paramref name="keys"/> set to the source's value, or
    /// recorded as absent (so it is removed) when the source does not have it.
    /// </summary>
    /// <exception cref="InvalidDataException">The target already has all of the chosen values ("nothing").</exception>
    public static byte[] Build(CompareNode source, CompareNode target, IEnumerable<string> keys)
    {
        var from = Read(source);
        var to = Read(target);
        var values = new Dictionary<string, JsonElement>(to.Values, StringComparer.Ordinal);
        var absent = new HashSet<string>(to.AbsentKeys, StringComparer.Ordinal);
        var changed = false;
        foreach (var key in keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var has = to.Values.TryGetValue(key, out var current);
            if (from.Values.TryGetValue(key, out var value)) { if (!has || current.GetRawText() != value.GetRawText()) { values[key] = value; absent.Remove(key); changed = true; } }
            else if (has) { values.Remove(key); absent.Add(key); changed = true; }
        }
        if (!changed) throw new InvalidDataException("nothing");
        var payload = JsonSerializer.SerializeToUtf8Bytes(new PortableSettings(1, values, absent.Order(StringComparer.Ordinal).ToArray()), ArchiveManifest.JsonOptions);
        BraveSettingsBackup.ValidatePayload(payload);
        return payload;
    }

    /// <summary>Re-reads the live profile's supported settings and refuses when they differ from the working copy that was compared.</summary>
    /// <exception cref="InvalidOperationException">The settings changed since the comparison ("Changed since compared").</exception>
    public static void EnsureTargetUnchanged(CompareNode target)
    {
        var profile = target.Profile ?? throw new InvalidOperationException("The target is not a live profile.");
        var now = ComponentLeaves.Digest(ComponentLeaves.Settings(BraveSettingsBackup.ParsePayload(BraveSettingsBackup.Capture(profile.ProfileDirectory), CancellationToken.None)));
        if (now != target.Digest) throw new InvalidOperationException("Changed since compared");
    }

    /// <summary>Opens the guarded write of <paramref name="payload"/> into the target profile; the caller runs it through a <c>RestoreOperation</c>.</summary>
    public static BraveProfileRestoreSession CreateSession(CompareNode target, byte[] payload, string recoveryDirectory, string? safetyPassword,
        Func<ProcessPresence>? observe, CancellationToken token) =>
        BraveFileWriteSession.Create(target.App ?? throw new InvalidOperationException("The target is not a live profile."),
            target.Profile ?? throw new InvalidOperationException("The target is not a live profile."),
            BraveSettingsRestore.CategoryId, BraveSettingsRestore.FileName, payload,
            directory => BraveSettingsRestore.BuildReviewedImage(payload, directory), recoveryDirectory, safetyPassword, observe, token);

    /// <summary>Writes the new settings (from <see cref="Build"/>) into the backup the target comes from; the old file is kept as <c>.previous</c>.</summary>
    /// <param name="password">The password of an encrypted backup; null otherwise. Not kept.</param>
    /// <exception cref="InvalidOperationException">The backup changed since it was compared ("Changed since compared"), or the target is not a backup.</exception>
    public static void WriteBack(CompareNode target, byte[] payload, string? password, CancellationToken token = default)
    {
        if (target.WriteBack is not ArchiveTarget archive) throw new InvalidOperationException("The target is not a backup.");
        ArchiveWriteBack.Replace(archive, new Dictionary<string, byte[]> { ["portable-settings"] = payload }, password, token);
    }

    private static PortableSettings Read(CompareNode node) =>
        BraveSettingsBackup.ParsePayload(File.ReadAllBytes((node.Staged ?? throw new InvalidOperationException("No working copy of the settings.")).Path), CancellationToken.None);
}
