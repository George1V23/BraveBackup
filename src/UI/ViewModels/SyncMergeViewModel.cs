using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BraveBackup.Backup.Categories.Bookmarks;
using BraveBackup.Backup.Discovery;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BraveBackup.UI.ViewModels;

/// <summary>A profile that can be a source or a target, labelled with its installation.</summary>
public sealed record SyncProfileChoice(BraveAppInfo Installation, BraveProfileInfo Profile, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Sync &amp; Merge, step 1: read-only comparison of two profiles' bookmarks, by address. Nothing is written; both files are only read (a running browser is fine for
/// looking). Applying a merge is a separate, explicit step with the restore safeguards.
/// </summary>
public partial class SyncMergeViewModel : ViewModelBase
{
    private const int MaximumLines = 500;
    private const long MaximumBytes = 64L * 1024 * 1024;
    public ObservableCollection<SyncProfileChoice> Profiles { get; } = [];
    public ObservableCollection<string> Differences { get; } = [];
    [ObservableProperty] private SyncProfileChoice? _source;
    [ObservableProperty] private SyncProfileChoice? _target;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _summary = string.Empty;
    public bool HasSummary => Summary.Length != 0;
    public bool HasDifferences => Differences.Count > 0;
    public string Availability => IsBusy ? "Comparing…" : Source is null || Target is null ? "Choose a source and a target profile." :
        ReferenceEquals(Source, Target) || Source.Profile.ProfileDirectory == Target.Profile.ProfileDirectory ? "Choose two different profiles." : "Ready. Comparing only reads the two Bookmarks files.";
    private bool CanCompare() => !IsBusy && Source is not null && Target is not null && Source.Profile.ProfileDirectory != Target.Profile.ProfileDirectory;
    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasSummary));
    partial void OnSourceChanged(SyncProfileChoice? value) => Notify();
    partial void OnTargetChanged(SyncProfileChoice? value) => Notify();
    partial void OnIsBusyChanged(bool value) => Notify();
    private void Notify() { OnPropertyChanged(nameof(Availability)); CompareCommand.NotifyCanExecuteChanged(); }

    /// <summary>Rebuilds the choices from the discovered installations; keeps a choice that still exists, clears the result.</summary>
    public void Load(IEnumerable<InstallationViewModel> installations)
    {
        if (IsBusy) return;
        var keepSource = Source?.Profile.ProfileDirectory; var keepTarget = Target?.Profile.ProfileDirectory;
        Profiles.Clear();
        foreach (var installation in installations)
            foreach (var profile in installation.Profiles)
                Profiles.Add(new(installation.AppInfo, profile.ProfileInfo, $"{installation.DisplayName} › {profile.DisplayName}"));
        Source = Profiles.FirstOrDefault(p => p.Profile.ProfileDirectory == keepSource); Target = Profiles.FirstOrDefault(p => p.Profile.ProfileDirectory == keepTarget);
        Differences.Clear(); Summary = string.Empty; OnPropertyChanged(nameof(HasDifferences));
    }

    /// <summary>Reads both Bookmarks files and lists what a merge of source into target would add or has to ask about.</summary>
    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        var source = Source!; var target = Target!;
        IsBusy = true; Differences.Clear(); Summary = string.Empty; OnPropertyChanged(nameof(HasDifferences));
        try
        {
            var comparison = await Task.Run(() => BraveBookmarksCompare.Compare(Read(source), Read(target)));
            var names = comparison.RootNames;
            var lines = comparison.Items.Where(i => i.Kind != BookmarkDifference.Same).Select(i => i.Kind switch
            {
                BookmarkDifference.OnlyInSource => $"Only in source — {i.Source!.Title} · {i.Source.Url} · {i.Source.Place(names)}",
                BookmarkDifference.OnlyInTarget => $"Only in target — {i.Target!.Title} · {i.Target.Url} · {i.Target.Place(names)}",
                _ => $"Differs — {i.Url()} · source: “{i.Source!.Title}” in {i.Source.Place(names)} · target: “{i.Target!.Title}” in {i.Target.Place(names)}"
            }).ToList();
            foreach (var line in lines.Take(MaximumLines)) Differences.Add(line);
            if (lines.Count > MaximumLines) Differences.Add($"… and {lines.Count - MaximumLines} more.");
            Summary = $"{comparison.Count(BookmarkDifference.Same)} the same · {comparison.Count(BookmarkDifference.Differs)} differ · " +
                      $"{comparison.Count(BookmarkDifference.OnlyInSource)} only in the source (a merge would add them) · {comparison.Count(BookmarkDifference.OnlyInTarget)} only in the target (kept).";
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        { Summary = error is IOException or UnauthorizedAccessException ? "A Bookmarks file could not be read." : "A Bookmarks file is not valid."; }
        finally { IsBusy = false; OnPropertyChanged(nameof(HasDifferences)); }
    }

    private static BraveBookmarksFile Read(SyncProfileChoice choice)
    {
        var path = choice.Profile.BookmarksPath;
        if (!File.Exists(path)) return new BraveBookmarksFile(1, []);                                  // a profile without bookmarks compares as empty
        if (new FileInfo(path).Length > MaximumBytes) throw new InvalidDataException("Bookmarks file too large.");
        return BraveBookmarksParser.Parse(File.ReadAllText(path));
    }
}

internal static class BookmarkComparisonItemExtensions
{
    public static string Url(this BookmarkComparisonItem item) => (item.Source ?? item.Target)!.Url;
}
