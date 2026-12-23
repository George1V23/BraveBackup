using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BraveBackup.Platform.Processes;

/// <summary>One Brave installation as the process control needs it: its user-data directory (identifies a running browser) and its launcher (starts it).</summary>
public sealed record BrowserInstallation(string UserDataDirectory, string ProgramPath);

/// <summary>Looks at, asks to close and starts one Brave installation; lets a window close Brave for a write and open it again.</summary>
public interface IBrowserProcessControl
{
    /// <summary>Tells whether the installation is running; other installations are not counted.</summary>
    ProcessPresence Observe(BrowserInstallation installation);

    /// <summary>Asks the installation to close like the user would (its session is saved) and waits; never kills it. Returns true when it is no longer running.</summary>
    Task<bool> CloseAsync(BrowserInstallation installation, TimeSpan timeout, CancellationToken token = default);

    /// <summary>Starts the installation again, detached, restoring the windows it had.</summary>
    void Launch(BrowserInstallation installation);
}

/// <summary>The real <see cref="IBrowserProcessControl"/>: SIGTERM to the browser process named by the lock on Linux (Chromium shuts down cleanly on it), CloseMainWindow on Windows.</summary>
public sealed class BraveProcessControl : IBrowserProcessControl
{
    /// <inheritdoc />
    public ProcessPresence Observe(BrowserInstallation installation) => ProcessPresenceProbe.ObserveUserData(installation.UserDataDirectory);

    /// <inheritdoc />
    public async Task<bool> CloseAsync(BrowserInstallation installation, TimeSpan timeout, CancellationToken token = default)
    {
        try
        {
            if (OperatingSystem.IsLinux()) { if (ProcessPresenceProbe.MainProcessId(installation.UserDataDirectory) is { } pid) kill(pid, 15); }
            else
            {
                var found = new List<Process>();
                try { ProcessPresenceProbe.Scan(installation.ProgramPath, found, token); foreach (var process in found) process.CloseMainWindow(); }
                finally { foreach (var process in found) process.Dispose(); }
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            var presence = Observe(installation);
            if (presence == ProcessPresence.Stopped) return true;
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(250, token);
        }
    }

    /// <inheritdoc />
    public void Launch(BrowserInstallation installation)
    {
        var start = new ProcessStartInfo(installation.ProgramPath) { UseShellExecute = false };
        start.ArgumentList.Add("--restore-last-session");
        Process.Start(start)?.Dispose();
    }

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int kill(int pid, int signal);
}
