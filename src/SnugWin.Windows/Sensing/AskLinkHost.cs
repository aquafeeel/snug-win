using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SnugWin.Windows.Native;

namespace SnugWin.Windows.Sensing;

internal readonly record struct AskLinkWindowInfo(
    string ClassName,
    string Title,
    int Width,
    int Height,
    bool Visible,
    bool Minimized,
    bool Topmost,
    bool Cloaked);

/// <summary>
/// Windows host probing for AskLink (连连控): process detection, installation checks,
/// and topmost floating overlay window detection without touching private container data.
/// </summary>
public static class AskLinkHost
{
    private static readonly string[] ProcessLookupNames =
    [
        "AskLink",
        "AskLinkService",
        "AskLinkServer",
        "AskLinkHost",
        "AskLinkDaemon"
    ];

    internal static bool IsOverlayCandidate(AskLinkWindowInfo w)
    {
        if (!w.Visible || w.Minimized || w.Cloaked || !w.Topmost)
            return false;

        // Compact floating ball/bar during controlled sessions (e.g. 270x108 -> 36x36 at 100%-250% DPI),
        // rejecting full-size main windows and remote viewer windows.
        if (w.Width < 24 || w.Height < 24 || w.Width > 760 || w.Height > 320)
            return false;

        if (w.ClassName.Equals("#32768", StringComparison.Ordinal)
            || w.ClassName.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase)
            || w.ClassName.Equals("SysShadow", StringComparison.OrdinalIgnoreCase)
            || w.ClassName.Equals("MSCTFIME UI", StringComparison.OrdinalIgnoreCase)
            || w.ClassName.Equals("IME", StringComparison.OrdinalIgnoreCase)
            || w.ClassName.Contains("Tooltip", StringComparison.OrdinalIgnoreCase)
            || w.ClassName.Contains("Menu", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static IReadOnlyList<int> FindRunningPids()
    {
        var pids = new List<int>();
        var seen = new HashSet<int>();

        foreach (string name in ProcessLookupNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                try
                {
                    foreach (var p in procs)
                    {
                        if (seen.Add(p.Id))
                            pids.Add(p.Id);
                    }
                }
                finally
                {
                    foreach (var p in procs) p.Dispose();
                }
            }
            catch
            {
                // ignore enumeration failures
            }
        }

        return pids;
    }

    public static bool IsOverlayVisible(IReadOnlyCollection<int> pids)
    {
        if (pids.Count == 0)
            return false;

        var pidSet = pids as HashSet<int> ?? new HashSet<int>(pids);
        bool found = false;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd))
                return true;

            Win32.GetWindowThreadProcessId(hwnd, out int wPid);
            if (!pidSet.Contains(wPid))
                return true;

            long exStyle = Win32.GetWindowLongPtrW(hwnd, Win32.GWL_EXSTYLE);
            bool topmost = (exStyle & Win32.WS_EX_TOPMOST) != 0;
            if (!topmost)
                return true;

            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, Marshal.SizeOf<int>()) == 0
                && cloaked != 0)
            {
                return true;
            }

            if (!Win32.GetWindowRect(hwnd, out var rc))
                return true;

            var info = new AskLinkWindowInfo(
                ClassName: Win32.GetWindowClass(hwnd),
                Title: Win32.GetWindowTitle(hwnd),
                Width: rc.Width,
                Height: rc.Height,
                Visible: true,
                Minimized: false,
                Topmost: true,
                Cloaked: false);

            if (IsOverlayCandidate(info))
            {
                found = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return found;
    }

    public static bool IsInstalled()
    {
        if (FindRunningPids().Count > 0)
            return true;

        return ResolveExecutablePath() is not null || HasRegistryInstallEntry();
    }

    public static string? ResolveExecutablePath()
    {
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
            candidates.Add(Path.Combine(root, "AskLink", "AskLink.exe"));
            candidates.Add(Path.Combine(root, "Programs", "AskLink", "AskLink.exe"));
        }

        foreach (string path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    private static bool HasRegistryInstallEntry()
    {
        try
        {
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (string subPath in new[] { @"SOFTWARE\AskLink", @"SOFTWARE\WOW6432Node\AskLink" })
                {
                    using var key = root.OpenSubKey(subPath);
                    if (key is not null)
                        return true;
                }

                foreach (string uninstallPath in new[]
                {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                })
                {
                    using var uninstall = root.OpenSubKey(uninstallPath);
                    if (uninstall is null) continue;

                    foreach (string name in uninstall.GetSubKeyNames())
                    {
                        if (name.Contains("AskLink", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("连连控", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        using var entry = uninstall.OpenSubKey(name);
                        string? displayName = entry?.GetValue("DisplayName") as string;
                        if (!string.IsNullOrEmpty(displayName)
                            && (displayName.Contains("AskLink", StringComparison.OrdinalIgnoreCase)
                                || displayName.Contains("连连控", StringComparison.OrdinalIgnoreCase)))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch
        {
            // ignore registry access errors
        }

        return false;
    }
}
