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
        int? main = null;
        try
        {
            if (OperatingSystem.IsLinux()) { if ((main = ProcessPresenceProbe.MainProcessId(installation.UserDataDirectory)) is { } pid) kill(pid, 15); }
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
            // The lock is released before Brave has finished saving its bookmarks; writing then would be overwritten by that last save, so the process itself must be gone.
            if (Observe(installation) == ProcessPresence.Stopped && !Alive(main)) return true;
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(250, token);
        }
    }

    // A process that exists and is not a zombie (a zombie has ended; only its parent has not collected it yet).
    private static bool Alive(int? pid)
    {
        if (pid is not { } id) return false;
        try { var stat = File.ReadAllText("/proc/" + id + "/stat"); return stat[(stat.LastIndexOf(')') + 2)..].FirstOrDefault() is not ('Z' or 'X'); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <inheritdoc />
    /// <remarks>The browser must not belong to this app: on Linux it starts in its own session with no terminal, so closing this app (or its terminal or IDE) leaves it running.</remarks>
    public void Launch(BrowserInstallation installation)
    {
        ProcessStartInfo start;
        if (OperatingSystem.IsLinux())
        {
            start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            foreach (var argument in new[] { "-c", "exec setsid \"$@\" </dev/null >/dev/null 2>&1 &", "sh", installation.ProgramPath, "--restore-last-session" }) start.ArgumentList.Add(argument);
        }
        else
        {
            start = new ProcessStartInfo(installation.ProgramPath, "--restore-last-session") { UseShellExecute = true }; // the shell starts it as an independent process
        }
        Process.Start(start)?.Dispose();
    }

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int kill(int pid, int signal);
}
