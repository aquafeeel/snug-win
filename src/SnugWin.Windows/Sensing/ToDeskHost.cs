using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using SnugWin.Core.Remotes.ToDesk;
using SnugWin.Windows.Native;

namespace SnugWin.Windows.Sensing;

/// <summary>
/// Windows host probing for ToDesk: session-process discovery and installation detection.
/// Windows ToDesk 5.2.3.0 launches a unified <c>ToDesk.exe</c> subprocess with <c>--isVideoSession=true</c>
/// when a remote desktop session is active (alongside <c>ToDesk_Service</c> with <c>--runservice</c>,
/// idle GUI <c>ToDesk.exe</c>, or <c>--isCameraSession</c>/<c>--isMcpToolsSession</c> helpers), while legacy 4.x
/// builds may spawn <c>ToDesk_Session.exe</c>. Binary <c>.xlog</c> files under <c>Logs\</c> are not parsed;
/// real-hardware Windows session lifecycle behavior remains to be verified.
/// </summary>
public static class ToDeskHost
{
    public static int? FindSessionPid()
    {
        if (FindDedicatedSessionPid() is { } dedicated)
            return dedicated;

        return FindVideoSessionHostPid();
    }

    private static int? FindDedicatedSessionPid()
    {
        try
        {
            var procs = Process.GetProcessesByName(ToDeskRemote.SessionProcess);
            try
            {
                foreach (var p in procs)
                {
                    string? cmdLine = Win32.GetProcessCommandLine(p.Id);
                    if (cmdLine is null || !cmdLine.Contains("--isVideoSession=false", StringComparison.OrdinalIgnoreCase))
                        return p.Id;
                }
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        catch
        {
            // ignore process enumeration errors
        }

        return null;
    }

    private static int? FindVideoSessionHostPid()
    {
        try
        {
            var procs = Process.GetProcessesByName(ToDeskRemote.MainProcess);
            try
            {
                foreach (var p in procs)
                {
                    string? cmdLine = Win32.GetProcessCommandLine(p.Id);
                    if (ToDeskRemote.IsVideoSessionCommandLine(cmdLine))
                        return p.Id;
                }
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        catch
        {
            // ignore process enumeration errors
        }

        return null;
    }

    public static bool IsInstalled()
    {
        if (FindSessionPid() is not null || HasAnyMainProcess())
            return true;

        return ResolveExecutablePath() is not null || HasUninstallEntry();
    }

    public static string? ResolveExecutablePath()
    {
        try
        {
            var procs = Process.GetProcessesByName(ToDeskRemote.MainProcess);
            try
            {
                foreach (var p in procs)
                {
                    string? path = Win32.GetProcessImagePath(p.Id);
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        return path;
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

        foreach (string? dir in new[]
                 {
                     ReadRegistryInstallDir(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\ToDesk", "InstPath"),
                     ReadRegistryInstallDir(Registry.LocalMachine, @"SOFTWARE\ToDesk", "InstPath"),
                     ReadRegistryInstallDir(Registry.CurrentUser, @"SOFTWARE\ToDesk", "InstPath")
                 })
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string candidate = Path.Combine(dir, "ToDesk.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (string root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                 })
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            foreach (string sub in new[]
                     {
                         Path.Combine(root, "ToDesk", "ToDesk.exe"),
                         Path.Combine(root, "Programs", "ToDesk", "ToDesk.exe")
                     })
            {
                if (File.Exists(sub))
                    return sub;
            }
        }

        return FindUninstallExe(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
               ?? FindUninstallExe(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
               ?? FindUninstallExe(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
    }

    public static string? GetVersion()
    {
        if (ResolveExecutablePath() is { } exe)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(info.FileVersion))
                    return info.FileVersion.Trim();
                if (!string.IsNullOrWhiteSpace(info.ProductVersion))
                    return info.ProductVersion.Trim();
            }
            catch
            {
            }
        }

        return FindUninstallValue(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "DisplayVersion")
               ?? FindUninstallValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "DisplayVersion")
               ?? FindUninstallValue(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "DisplayVersion");
    }

    private static bool HasAnyMainProcess()
    {
        try
        {
            var procs = Process.GetProcessesByName(ToDeskRemote.MainProcess);
            try
            {
                return procs.Length > 0;
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadRegistryInstallDir(RegistryKey root, string subKeyPath, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath);
            return key?.GetValue(valueName) as string;
        }
        catch
        {
            return null;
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
                if (name.Contains("ToDesk", StringComparison.OrdinalIgnoreCase))
                    return true;
                using var entry = parent.OpenSubKey(name);
                if (entry?.GetValue("DisplayName") is string dn && dn.Contains("ToDesk", StringComparison.OrdinalIgnoreCase))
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
        if (FindUninstallValue(root, subKeyPath, "InstallLocation") is { } loc && !string.IsNullOrWhiteSpace(loc))
        {
            string candidate = Path.Combine(loc, "ToDesk.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static string? FindUninstallValue(RegistryKey root, string subKeyPath, string valueName)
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
                if (name.Contains("ToDesk", StringComparison.OrdinalIgnoreCase)
                    || (displayName?.Contains("ToDesk", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    if (sub.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                        return value.Trim();
                }
            }
        }
        catch
        {
        }
        return null;
    }
}
