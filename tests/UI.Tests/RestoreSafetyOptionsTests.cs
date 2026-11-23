using BraveBackup.UI.ViewModels;
using Xunit;
namespace BraveBackup.UI.Tests;
public sealed class RestoreSafetyOptionsTests
{
    [Fact]
    public void IndependentPasswordsValidateAndClearWithoutWrites()
    {
        var root = Path.Combine(Path.GetTempPath(), "SafetyOptions_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var options = new RestoreSafetyOptionsViewModel(); options.UseCustomLocation = true; options.Folder = root;
            Assert.Contains("separate", options.Validation); options.Password = "synthetic";
            Assert.Contains("do not match", options.Validation); options.Confirmation = options.Password;
            Assert.True(options.IsValid); Assert.Equal(RestoreSafetyOptionsViewModel.ValidText, options.Validation); Assert.Empty(Directory.GetFiles(root));
            options.ClearSecrets(); Assert.Empty(options.Password); Assert.Empty(options.Confirmation); Assert.Equal(root, options.Folder);
            using var preview = new RestorePreviewViewModel(); preview.Safety.Password = "synthetic"; preview.Safety.Confirmation = "synthetic";
            preview.Leave(); Assert.Empty(preview.Safety.Password); Assert.Empty(preview.Safety.Confirmation);
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task LateFolderPickerResultIsIgnoredAfterClearingSecrets()
    {
        using var options = new RestoreSafetyOptionsViewModel(); var selected = new TaskCompletionSource<string?>();
        options.PickFolder = () => selected.Task; var operation = options.BrowseFolderAsync();
        options.ClearSecrets(); selected.SetResult(Path.GetTempPath()); await operation;
        Assert.Empty(options.Folder); options.Dispose(); Assert.Null(options.PickFolder);
    }

    [Fact]
    public void AutomaticModeNeedsNoFolderOrPasswordAndWritesNothing()
    {
        var folder = Path.Combine(Path.GetTempPath(), "SafetyAuto_" + Guid.NewGuid().ToString("N"));
        using var options = new RestoreSafetyOptionsViewModel(folder);
        Assert.True(options.IsAutomatic); Assert.True(options.IsValid); Assert.Equal(string.Empty, options.Validation);
        Assert.Equal(folder, options.DefaultFolder); Assert.Equal(folder, options.EffectiveFolder); Assert.Null(options.EffectivePassword);
        Assert.False(Directory.Exists(folder));                    // creating the folder is left to the restore itself
    }

    [Fact]
    public void ChoosingAnotherLocationRequiresAFolderAndAPasswordAndSwitchingBackNeedsNeither()
    {
        var root = Path.Combine(Path.GetTempPath(), "SafetyCustom_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var options = new RestoreSafetyOptionsViewModel(Path.Combine(root, "auto"));
            var changes = new List<string?>(); options.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
            options.UseCustomLocation = true;
            Assert.False(options.IsValid); Assert.Contains(nameof(options.IsValid), changes); Assert.Contains(nameof(options.IsAutomatic), changes);
            options.Folder = root; options.Password = "synthetic"; options.Confirmation = "synthetic";
            Assert.True(options.IsValid); Assert.Equal(root, options.EffectiveFolder); Assert.Equal("synthetic", options.EffectivePassword);
            options.UseCustomLocation = false;
            Assert.True(options.IsValid); Assert.Equal(options.DefaultFolder, options.EffectiveFolder); Assert.Null(options.EffectivePassword);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void TheDefaultFolderIsAppManagedInTheUsersLocalData()
    {
        using var options = new RestoreSafetyOptionsViewModel();
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), options.DefaultFolder);
        Assert.EndsWith(Path.Combine("BraveBackup", "safety"), options.DefaultFolder);
    }
}
