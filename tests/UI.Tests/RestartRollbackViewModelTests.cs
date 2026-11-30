using BraveBackup.UI.ViewModels;
using Xunit;

namespace BraveBackup.UI.Tests;

public sealed class RestartRollbackViewModelTests
{
    [Fact]
    public async Task ReviewNeedsAFileAndPasswordAndReportsABadRecordWithoutDetails()
    {
        if (!OperatingSystem.IsLinux()) return;
        var vm = new RestartRollbackViewModel(() => []);
        Assert.False(vm.ReviewCommand.CanExecute(null));
        vm.RecordPath = "/tmp/not-a-restart-record.txt"; Assert.False(vm.ReviewCommand.CanExecute(null));
        vm.Password = "anything"; Assert.True(vm.ReviewCommand.CanExecute(null));
        await vm.ReviewCommand.ExecuteAsync(null);
        Assert.False(vm.HasReview); Assert.False(vm.CanConfirmNow);
        Assert.Contains("could not be verified", vm.Status); Assert.DoesNotContain("/tmp", vm.Status);
        vm.CancelCommand.Execute(null); Assert.Equal(string.Empty, vm.Password);
    }
}
