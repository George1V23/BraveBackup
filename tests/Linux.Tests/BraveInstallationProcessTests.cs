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

    [Fact]
    public async Task LaunchStartsTheBrowserOutsideThisProcessAndItsSession()
    {
        if (!OperatingSystem.IsLinux()) return;
        Directory.CreateDirectory(_root);
        var pidFile = Path.Combine(_root, "pid"); var program = Path.Combine(_root, "fake-brave");
        File.WriteAllText(program, "#!/bin/sh\necho $$ > '" + pidFile + "'\nexec sleep 30\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        new BraveProcessControl().Launch(new BrowserInstallation(_root, program));
        for (var i = 0; i < 100 && !File.Exists(pidFile); i++) await Task.Delay(50);
        await Task.Delay(100);
        var pid = int.Parse(File.ReadAllText(pidFile).Trim());
        try
        {
            string[] Fields(int id) { var stat = File.ReadAllText("/proc/" + id + "/stat"); return stat[(stat.LastIndexOf(')') + 2)..].Split(' '); }
            var (child, self) = (Fields(pid), Fields(Environment.ProcessId));
            Assert.NotEqual(Environment.ProcessId.ToString(), child[1]);   // not our child (field 1 after the name is the parent id)
            Assert.NotEqual(self[3], child[3]);                            // not in our session (field 3 is the session id)
        }
        finally { using var process = Process.GetProcessById(pid); process.Kill(); }
    }
}
