using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BraveBackup.Platform.Processes;

/// <summary>Looks at, asks to close and starts one Brave installation (identified by its program path); lets a window close Brave for a write and open it again.</summary>
public interface IBrowserProcessControl
{
    /// <summary>Tells whether the installation is running; other installations are not counted.</summary>
    ProcessPresence Observe(string programPath);

    /// <summary>Asks the installation to close like the user would (its session is saved) and waits; never kills it. Returns true when it is no longer running.</summary>
    Task<bool> CloseAsync(string programPath, TimeSpan timeout, CancellationToken token = default);

    /// <summary>Starts the installation again, detached, restoring the windows it had.</summary>
    void Launch(string programPath);
}

/// <summary>The real <see cref="IBrowserProcessControl"/>: SIGTERM to the main browser process on Linux (Chromium shuts down cleanly on it), CloseMainWindow on Windows.</summary>
public sealed class BraveProcessControl : IBrowserProcessControl
{
    /// <inheritdoc />
    public ProcessPresence Observe(string programPath) => ProcessPresenceProbe.ObserveInstallation(programPath);

    /// <inheritdoc />
    public async Task<bool> CloseAsync(string programPath, TimeSpan timeout, CancellationToken token = default)
    {
        var found = new List<Process>();
        try
        {
            ProcessPresenceProbe.Scan(programPath, found, token);
            foreach (var process in found) RequestClose(process);
        }
        finally { foreach (var process in found) process.Dispose(); }
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            var presence = Observe(programPath);
            if (presence == ProcessPresence.Stopped) return true;
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(250, token);
        }
    }

    /// <inheritdoc />
    public void Launch(string programPath)
    {
        var start = new ProcessStartInfo(programPath) { UseShellExecute = false };
        start.ArgumentList.Add("--restore-last-session");
        Process.Start(start)?.Dispose();
    }

    // Helper processes (--type=...) end with the main one; only the main process is asked.
    private static void RequestClose(Process process)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                if (File.ReadAllText("/proc/" + process.Id + "/cmdline").Contains("--type=", StringComparison.Ordinal)) return;
                kill(process.Id, 15);
            }
            else process.CloseMainWindow();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int kill(int pid, int signal);
}
