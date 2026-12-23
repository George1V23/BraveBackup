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
    /// Scans for Brave processes that run from the directory of <paramref name="programPath"/> only, so another installation (Beta, Nightly, Origin) that is open
    /// does not count. A Brave-named process whose executable cannot be read makes the result <see cref="ProcessPresence.Unknown"/> (fails closed).
    /// </summary>
    public static ProcessPresence ObserveInstallation(string programPath, CancellationToken token = default) => Scan(programPath, null, token);

    /// <summary>Scans like <see cref="ObserveInstallation"/> and adds the running processes of that installation to <paramref name="found"/> (the caller disposes them).</summary>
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