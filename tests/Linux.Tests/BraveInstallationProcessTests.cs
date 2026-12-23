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

    // A copy of sleep named "brave" and a user-data directory whose SingletonLock names it, like a running Brave does.
    private BrowserInstallation StartFakeBrave(string install)
    {
        var directory = Path.Combine(_root, install); Directory.CreateDirectory(directory);
        var program = Path.Combine(directory, "brave"); File.Copy("/bin/sleep", program);
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var start = new ProcessStartInfo(program) { UseShellExecute = false }; start.ArgumentList.Add("60");
        _process = Process.Start(start);
        var data = Path.Combine(_root, install + "-data"); Directory.CreateDirectory(data);
        File.CreateSymbolicLink(Path.Combine(data, "SingletonLock"), "host-" + _process!.Id);
        return new BrowserInstallation(data, program);
    }

    [Fact]
    public void OnlyTheInstallationWhoseDirectoryIsLockedCounts()
    {
        if (!OperatingSystem.IsLinux()) return;
        var running = StartFakeBrave("stable");
        var other = Path.Combine(_root, "nightly-data"); Directory.CreateDirectory(other);
        Assert.Equal(ProcessPresence.Running, ProcessPresenceProbe.ObserveUserData(running.UserDataDirectory));
        Assert.Equal(ProcessPresence.Stopped, ProcessPresenceProbe.ObserveUserData(other));
        File.CreateSymbolicLink(Path.Combine(other, "SingletonLock"), "host-999999999");              // a stale lock: its process is gone
        Assert.Equal(ProcessPresence.Stopped, ProcessPresenceProbe.ObserveUserData(other));
    }

    [Fact]
    public async Task CloseAsksTheBrowserProcessToEndAndReportsStopped()
    {
        if (!OperatingSystem.IsLinux()) return;
        var installation = StartFakeBrave("stable");
        var control = new BraveProcessControl();
        Assert.True(await control.CloseAsync(installation, TimeSpan.FromSeconds(10)));
        Assert.Equal(ProcessPresence.Stopped, control.Observe(installation));
    }
}
