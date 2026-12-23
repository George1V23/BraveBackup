using System.Diagnostics;
using BraveBackup.Platform.Processes;
using Xunit;

namespace BraveBackup.Linux.Tests;

/// <summary>The per-installation process check and the graceful close, on a stand-in process named like Brave.</summary>
public sealed class BraveInstallationProcessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BraveProc_" + Guid.NewGuid().ToString("N"));
    private Process? _process;

    public void Dispose() { try { _process?.Kill(); } catch (InvalidOperationException) { } _process?.Dispose(); Directory.Delete(_root, true); }

    // A copy of sleep named "brave" in its own directory: it looks like an installation's browser to the scan.
    private string StartFakeBrave(string install)
    {
        var directory = Path.Combine(_root, install); Directory.CreateDirectory(directory);
        var program = Path.Combine(directory, "brave"); File.Copy("/bin/sleep", program);
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var start = new ProcessStartInfo(program) { UseShellExecute = false }; start.ArgumentList.Add("60");
        _process = Process.Start(start);
        return program;
    }

    [Fact]
    public void OnlyTheInstallationThatRunsCounts()
    {
        if (!OperatingSystem.IsLinux()) return;
        var running = StartFakeBrave("stable"); var other = Path.Combine(_root, "nightly", "brave");
        Assert.Equal(ProcessPresence.Running, ProcessPresenceProbe.ObserveInstallation(running));
        Assert.Equal(ProcessPresence.Stopped, ProcessPresenceProbe.ObserveInstallation(other));
    }

    [Fact]
    public async Task CloseAsksTheMainProcessToEndAndReportsStopped()
    {
        if (!OperatingSystem.IsLinux()) return;
        var program = StartFakeBrave("stable");
        var control = new BraveProcessControl();
        Assert.True(await control.CloseAsync(program, TimeSpan.FromSeconds(10)));
        Assert.Equal(ProcessPresence.Stopped, control.Observe(program));
    }
}
