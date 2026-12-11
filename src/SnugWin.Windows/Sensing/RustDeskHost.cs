using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace SnugWin.Windows.Sensing;

public readonly record struct RustDeskProcessState(
    IReadOnlyList<int> Pids,
    int? OldestPid,
    DateTimeOffset? OldestStartTime);

/// <summary>
/// Windows host probing, multi-directory log discovery, and read-only config reading for RustDesk.
/// Covers user-session logs (<c>%APPDATA%\RustDesk\log</c>, <c>%APPDATA%\RustDesk\log\server</c>)
/// and Windows service logs (<c>LocalService\AppData\Roaming\RustDesk\log\server</c>),
/// silently skipping missing or inaccessible directories.
/// </summary>
public static class RustDeskHost
{
    public static string DefaultLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RustDesk",
        "log");

    public static string DefaultConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RustDesk",
        "config",
        "RustDesk2.toml");

    public static IReadOnlyList<string> UserLogDirectories()
    {
        var list = new List<string>(2);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            string baseDir = Path.Combine(appData, "RustDesk", "log");
            list.Add(baseDir);
            list.Add(Path.Combine(baseDir, "server"));
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<string> CandidateLogDirectories()
    {
        var list = new List<string>(UserLogDirectories());

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir))
            winDir = @"C:\Windows";

        list.Add(Path.Combine(
            winDir,
            "ServiceProfiles",
            "LocalService",
            "AppData",
            "Roaming",
            "RustDesk",
            "log",
            "server"));

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<string> CandidateCurrentLogPaths() =>
        CandidateLogDirectories()
            .Select(dir => Path.Combine(dir, "RustDesk_rCURRENT.log"))
            .ToArray();

    public static string AbbreviatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrWhiteSpace(appData) && path.StartsWith(appData, StringComparison.OrdinalIgnoreCase))
        {
            string tail = path[appData.Length..];
            if (tail.Length == 0 || tail[0] == Path.DirectorySeparatorChar || tail[0] == Path.AltDirectorySeparatorChar)
                return "%APPDATA%" + tail;
        }
        return path;
    }

    /// <summary>
    /// Returns existing user log directories that are not writable by the current identity
    /// (missing directories are omitted because RustDesk creates them on startup).
    /// </summary>
    public static IReadOnlyList<string> FindUnwritableLogDirectories(IEnumerable<string>? directories = null)
    {
        var unwritable = new List<string>();
        foreach (string dir in directories ?? UserLogDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                continue;

            if (!IsDirectoryWritable(dir))
                unwritable.Add(AbbreviatePath(dir));
        }
        return unwritable;
    }

    internal static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            var acl = info.GetAccessControl(AccessControlSections.Access);
            var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            var userSid = identity.User;

            bool allowed = false;
            foreach (FileSystemAccessRule rule in rules)
            {
                if (rule.IdentityReference is not SecurityIdentifier sid)
                    continue;

                bool applies = (userSid is not null && sid.Equals(userSid)) || principal.IsInRole(sid);
                if (!applies)
                    continue;

                bool coversCreate = (rule.FileSystemRights & (FileSystemRights.CreateFiles | FileSystemRights.WriteData)) != 0;
                if (!coversCreate)
                    continue;

                if (rule.AccessControlType == AccessControlType.Deny)
                    return false;

                if (rule.AccessControlType == AccessControlType.Allow)
                    allowed = true;
            }

            return allowed;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or PrivilegeNotHeldException)
        {
            return false;
        }
    }

    public static IReadOnlyList<string> CandidateConfigPaths()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(DefaultConfigPath))
            list.Add(DefaultConfigPath);

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir))
            winDir = @"C:\Windows";

        list.Add(Path.Combine(
            winDir,
            "ServiceProfiles",
            "LocalService",
            "AppData",
            "Roaming",
            "RustDesk",
            "config",
            "RustDesk2.toml"));

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Reads <c>RustDesk_r*.log</c> files modified at or after <paramref name="since"/> per candidate directory,
    /// returning one chronologically ordered line list per listed directory.
    /// Returns <c>null</c> only if no candidate directory could be listed at all.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>>? ReadLogLines(DateTimeOffset since, IEnumerable<string>? directories = null)
    {
        var dirs = directories ?? CandidateLogDirectories();
        var logs = new List<IReadOnlyList<string>>();

        foreach (string dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            try
            {
                if (!Directory.Exists(dir))
                    continue;

                var entries = Directory.EnumerateFiles(dir, "RustDesk_r*.log");
                var files = new List<(string Path, DateTime ModifiedUtc)>();
                foreach (string file in entries)
                {
                    try
                    {
                        DateTime modifiedUtc = File.GetLastWriteTimeUtc(file);
                        if (modifiedUtc >= since.UtcDateTime)
                            files.Add((file, modifiedUtc));
                    }
                    catch
                    {
                        // skip inaccessible file metadata
                    }
                }

                var dirLines = new List<string>();
                foreach (var (path, _) in files.OrderBy(f => f.ModifiedUtc))
                {
                    try
                    {
                        using var stream = new FileStream(
                            path,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                        while (reader.ReadLine() is { } line)
                        {
                            if (line.Length > 0)
                                dirLines.Add(line);
                        }
                    }
                    catch
                    {
                        // skip unreadable rolling log cleanly
                    }
                }

                logs.Add(dirLines);
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or SecurityException or IOException)
            {
                // missing or permission-restricted directory must be skipped silently
            }
        }

        return logs.Count == 0 ? null : logs;
    }

    public static string? ReadConfigReadOnly(IEnumerable<string>? candidatePaths = null)
    {
        foreach (string path in candidatePaths ?? CandidateConfigPaths())
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            try
            {
                if (!File.Exists(path))
                    continue;

                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                return reader.ReadToEnd();
            }
            catch
            {
                // silently skip missing or unreadable config path
            }
        }

        return null;
    }

    public static IReadOnlyList<int> FindRunningPids() => FindHostProcessState().Pids;

    public static RustDeskProcessState FindHostProcessState()
    {
        try
        {
            var procs = Process.GetProcessesByName("rustdesk");
            try
            {
                if (procs.Length == 0)
                    return new RustDeskProcessState(Array.Empty<int>(), null, null);

                var pids = new List<int>(procs.Length);
                int bestPid = procs[0].Id;
                DateTime bestStart = SafeStartTime(procs[0]);
                bool anyStartRead = bestStart != DateTime.MaxValue;

                for (int i = 0; i < procs.Length; i++)
                {
                    var p = procs[i];
                    pids.Add(p.Id);
                    DateTime start = i == 0 ? bestStart : SafeStartTime(p);
                    if (start != DateTime.MaxValue)
                        anyStartRead = true;

                    if (start < bestStart || (start == bestStart && p.Id < bestPid))
                    {
                        bestStart = start;
                        bestPid = p.Id;
                    }
                }

                DateTimeOffset? oldestStart = anyStartRead && bestStart != DateTime.MaxValue
                    ? new DateTimeOffset(bestStart)
                    : null;

                return new RustDeskProcessState(pids, bestPid, oldestStart);
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        catch
        {
            return new RustDeskProcessState(Array.Empty<int>(), null, null);
        }
    }

    public static bool IsInstalled()
    {
        if (FindRunningPids().Count > 0)
            return true;

        return ResolveExecutablePath() is not null || HasUninstallEntry();
    }

    public static string? ResolveExecutablePath()
    {
        try
        {
            var procs = Process.GetProcessesByName("rustdesk");
            try
            {
                foreach (var p in procs)
                {
                    try
                    {
                        string? path = p.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                            return path;
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        catch
        {
        }

        var candidates = new List<string>();
        foreach (string root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                 })
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            candidates.Add(Path.Combine(root, "RustDesk", "rustdesk.exe"));
            candidates.Add(Path.Combine(root, "Programs", "RustDesk", "rustdesk.exe"));
        }

        foreach (string path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        return FindUninstallExe(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
            ?? FindUninstallExe(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
            ?? FindUninstallExe(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
    }

    private static DateTime SafeStartTime(Process p)
    {
        try
        {
            return p.StartTime;
        }
        catch (Win32Exception)
        {
            return DateTime.MaxValue;
        }
        catch (InvalidOperationException)
        {
            return DateTime.MaxValue;
        }
    }

    private static bool HasUninstallEntry() =>
        HasUninstallInRoot(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        || HasUninstallInRoot(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
        || HasUninstallInRoot(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");

    private static bool HasUninstallInRoot(RegistryKey root, string subKeyPath)
    {
        try
        {
            using var parent = root.OpenSubKey(subKeyPath);
            if (parent is null) return false;
            foreach (string name in parent.GetSubKeyNames())
            {
                if (name.Contains("RustDesk", StringComparison.OrdinalIgnoreCase))
                    return true;
                using var entry = parent.OpenSubKey(name);
                if (entry?.GetValue("DisplayName") is string dn && dn.Contains("RustDesk", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static string? FindUninstallExe(RegistryKey root, string subKeyPath)
    {
        try
        {
            using var parent = root.OpenSubKey(subKeyPath);
            if (parent is null) return null;
            foreach (string name in parent.GetSubKeyNames())
            {
                using var sub = parent.OpenSubKey(name);
                if (sub is null) continue;
                string? displayName = sub.GetValue("DisplayName") as string;
                string? installLoc = sub.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(installLoc)
                    && (name.Contains("RustDesk", StringComparison.OrdinalIgnoreCase)
                        || (displayName?.Contains("RustDesk", StringComparison.OrdinalIgnoreCase) ?? false)))
                {
                    string candidate = Path.Combine(installLoc, "rustdesk.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
        }
        catch
        {
        }
        return null;
    }
}
