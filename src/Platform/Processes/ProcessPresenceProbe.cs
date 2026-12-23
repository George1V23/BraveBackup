using System.Diagnostics;

namespace BraveBackup.Platform.Processes;

/// <summary>Distinguishes an observed match from a complete no-match scan and an indeterminate scan.</summary>
public enum ProcessPresence
{
    Stopped,
    Running,
    Unknown
}

/// <summary>Observes process names without launching commands, reading secrets or terminating processes.</summary>
public static class ProcessPresenceProbe
{
    /// <summary>Scans visible processes for caller-supplied executable-name prefixes; errors fail closed.</summary>
    public static ProcessPresence Observe(IReadOnlyList<string> prefixes, CancellationToken token = default)
    {
        if (prefixes.Count == 0 || prefixes.Any(string.IsNullOrWhiteSpace)) return ProcessPresence.Unknown;
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return ProcessPresence.Unknown;
        }

        var unknown = false;
        try
        {
            foreach (var process in processes)
            {
                token.ThrowIfCancellationRequested();
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (Matches(process.ProcessName, prefixes)) return ProcessPresence.Running;
                }
                catch
                {
                    try
                    {
                        if (!process.HasExited) unknown = true;
                    }
                    catch
                    {
                        unknown = true;
                    }
                }
            }

            return unknown ? ProcessPresence.Unknown : ProcessPresence.Stopped;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    /// <summary>
    /// Tells whether a browser uses the user-data directory, the way Chromium itself does: on Linux the <c>SingletonLock</c> symlink (<c>host-pid</c>) names the
    /// running browser process (a stale lock whose process is gone or is not a Brave counts as stopped); on Windows the <c>lockfile</c> is held open while it runs.
    /// Other Brave installations, which have their own directory, do not count. Anything unreadable is <see cref="ProcessPresence.Unknown"/> (fails closed).
    /// </summary>
    public static ProcessPresence ObserveUserData(string userDataDirectory)
    {
        try
        {
            if (!OperatingSystem.IsLinux())
            {
                var lockFile = Path.Combine(userDataDirectory, "lockfile");
                if (!File.Exists(lockFile)) return ProcessPresence.Stopped;
                try { using var _ = new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.None); return ProcessPresence.Stopped; }
                catch (IOException) { return ProcessPresence.Running; }
            }
            var link = new FileInfo(Path.Combine(userDataDirectory, "SingletonLock"));
            if (link.LinkTarget is not { } target) return link.Exists ? ProcessPresence.Unknown : ProcessPresence.Stopped;
            if (!int.TryParse(target[(target.LastIndexOf('-') + 1)..], out var pid)) return ProcessPresence.Unknown;
            var comm = "/proc/" + pid + "/comm";
            return File.Exists(comm) && File.ReadAllText(comm).Trim().StartsWith("brave", StringComparison.OrdinalIgnoreCase) ? ProcessPresence.Running : ProcessPresence.Stopped;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ProcessPresence.Unknown; }
    }

    /// <summary>On Linux, the process id of the browser that holds the user-data directory (its <c>SingletonLock</c>), or null.</summary>
    public static int? MainProcessId(string userDataDirectory)
    {
        try
        {
            if (new FileInfo(Path.Combine(userDataDirectory, "SingletonLock")).LinkTarget is not { } target) return null;
            return int.TryParse(target[(target.LastIndexOf('-') + 1)..], out var pid) ? pid : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Scans for Brave processes that run from the folder of <paramref name="programPath"/> (Windows, where that is the real executable) and adds them to <paramref name="found"/> (the caller disposes them).</summary>
    internal static ProcessPresence Scan(string programPath, List<Process>? found, CancellationToken token)
    {
        string? directory;
        try { directory = Path.GetDirectoryName(Path.GetFullPath(programPath)); } catch (Exception) { return ProcessPresence.Unknown; }
        if (string.IsNullOrEmpty(directory)) return ProcessPresence.Unknown;
        Process[] processes;
        try { processes = Process.GetProcesses(); } catch { return ProcessPresence.Unknown; }
        bool running = false, unknown = false;
        foreach (var process in processes)
        {
            var keep = false;
            try
            {
                token.ThrowIfCancellationRequested();
                if (process.Id == Environment.ProcessId || !Matches(process.ProcessName, ["brave"])) continue;
                var path = ExecutablePath(process);
                if (path is null) { if (!Exited(process)) unknown = true; }
                else if (path.StartsWith(directory + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                { running = true; if (found is not null) { found.Add(process); keep = true; } }
            }
            catch (OperationCanceledException) { throw; }
            catch { unknown = true; }
            finally { if (!keep) process.Dispose(); }
        }
        return running ? ProcessPresence.Running : unknown ? ProcessPresence.Unknown : ProcessPresence.Stopped;
    }

    private static bool Exited(Process process) { try { return process.HasExited; } catch { return false; } }

    private static string? ExecutablePath(Process process)
    {
        try
        {
            if (OperatingSystem.IsLinux()) return File.ResolveLinkTarget("/proc/" + process.Id + "/exe", false)?.FullName.Replace(" (deleted)", "");
            return process.MainModule?.FileName;
        }
        catch { return null; }
    }

    /// <summary>Applies matching and indeterminate-name policy to a controlled process snapshot.</summary>
    public static ProcessPresence Assess(IEnumerable<string?> names, IReadOnlyList<string> prefixes)
    {
        if (prefixes.Count == 0 || prefixes.Any(string.IsNullOrWhiteSpace)) return ProcessPresence.Unknown;
        var unknown = false;
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name)) unknown = true;
            else if (Matches(name, prefixes)) return ProcessPresence.Running;
        }

        return unknown ? ProcessPresence.Unknown : ProcessPresence.Stopped;
    }

    private static bool Matches(string name, IReadOnlyList<string> prefixes) =>
        prefixes.Any(prefix => name.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                               name.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase) ||
                               name.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase) ||
                               name.Equals(prefix + ".exe", StringComparison.OrdinalIgnoreCase));
}