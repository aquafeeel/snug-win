using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SnugWin.Core.Support;
using SnugWin.Windows.Native;

namespace SnugWin.Windows.Windows;

/// <summary>
/// Watches system foreground window changes via <c>SetWinEventHook(EVENT_SYSTEM_FOREGROUND)</c>
/// and process exits so the App Library can rank running apps by true recent activation.
/// </summary>
public sealed class AppActivityWatch : IDisposable
{
    private readonly Action<int> _onActivate;
    private readonly Action<int> _onTerminate;
    private readonly object _gate = new();
    private readonly Dictionary<int, Process> _watched = new();
    private readonly int _selfPid = Environment.ProcessId;

    private Thread? _hookThread;
    private uint _hookThreadId;
    private IntPtr _hookHandle;
    private Win32.WinEventDelegate? _winEventProc; // keep delegate alive for GC
    private volatile bool _disposed;

    public AppActivityWatch(Action<int> onActivate, Action<int> onTerminate)
    {
        _onActivate = onActivate ?? throw new ArgumentNullException(nameof(onActivate));
        _onTerminate = onTerminate ?? throw new ArgumentNullException(nameof(onTerminate));
    }

    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_hookThread is not null) return _hookHandle != IntPtr.Zero;

            using var ready = new ManualResetEventSlim(false);
            bool startedOk = false;

            _hookThread = new Thread(() =>
            {
                // Ensure the thread message queue exists before installing the WinEvent hook.
                _ = Win32.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
                _hookThreadId = Win32.GetCurrentThreadId();
                _winEventProc = OnWinEvent;
                _hookHandle = Win32.SetWinEventHook(
                    Win32.EVENT_SYSTEM_FOREGROUND,
                    Win32.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _winEventProc,
                    0,
                    0,
                    Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
                startedOk = _hookHandle != IntPtr.Zero;
                ready.Set();

                if (!startedOk) return;

                while (Win32.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    Win32.TranslateMessage(ref msg);
                    Win32.DispatchMessageW(ref msg);
                }

                if (_hookHandle != IntPtr.Zero)
                {
                    Win32.UnhookWinEvent(_hookHandle);
                    _hookHandle = IntPtr.Zero;
                }
            })
            {
                IsBackground = true,
                Name = "SnugWin.AppActivityWatch"
            };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();
            ready.Wait();

            if (!startedOk)
            {
                int err = Marshal.GetLastWin32Error();
                Log.Warn($"前台应用激活监听启动失败（Win32 Error={err}）");
                _hookThread = null;
                _hookThreadId = 0;
                _winEventProc = null;
                return false;
            }

            return true;
        }
    }

    public void NotifyActivated(int pid)
    {
        if (_disposed || pid <= 0 || pid == _selfPid)
            return;

        try { _onActivate(pid); } catch { }
        EnsureWatchingProcess(pid);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero || eventType != Win32.EVENT_SYSTEM_FOREGROUND)
            return;

        IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;

        string cls = Win32.GetWindowClass(root);
        if (IsShellChromeClass(cls))
            return;

        _ = Win32.GetWindowThreadProcessId(root, out int pid);
        if (pid <= 0 || pid == _selfPid)
            return;

        NotifyActivated(pid);
    }

    private static bool IsShellChromeClass(string? cls) =>
        cls is "Shell_TrayWnd"
            or "Shell_SecondaryTrayWnd"
            or "Progman"
            or "WorkerW"
            or "NotifyIconOverflowWindow"
            or "TopLevelWindowForOverflowXamlIsland"
            or "Windows.UI.Core.CoreWindow";

    private void EnsureWatchingProcess(int pid)
    {
        lock (_gate)
        {
            if (_disposed || _watched.ContainsKey(pid))
                return;
        }

        Process? proc = null;
        try
        {
            proc = Process.GetProcessById(pid);
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, _) => HandleProcessExited(pid);

            if (proc.HasExited)
            {
                proc.Dispose();
                HandleProcessExited(pid);
                return;
            }

            bool stored = false;
            lock (_gate)
            {
                if (!_disposed && !_watched.ContainsKey(pid))
                {
                    _watched[pid] = proc;
                    stored = true;
                }
            }

            if (!stored)
                proc.Dispose();
        }
        catch
        {
            proc?.Dispose();
        }
    }

    private void HandleProcessExited(int pid)
    {
        Process? proc = null;
        bool wasDisposed;
        lock (_gate)
        {
            wasDisposed = _disposed;
            if (_watched.Remove(pid, out var existing))
                proc = existing;
        }
        proc?.Dispose();

        if (!wasDisposed)
        {
            try { _onTerminate(pid); } catch { }
        }
    }

    public void Dispose()
    {
        Thread? threadToJoin;
        List<Process> procsToDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            threadToJoin = _hookThread;
            _hookThread = null;
            if (_hookThreadId != 0)
            {
                Win32.PostThreadMessageW(_hookThreadId, Win32.WM_QUIT, 0, 0);
                _hookThreadId = 0;
            }
            procsToDispose = new List<Process>(_watched.Values);
            _watched.Clear();
        }

        foreach (var proc in procsToDispose)
        {
            try { proc.Dispose(); } catch { }
        }

        if (threadToJoin is not null && Thread.CurrentThread != threadToJoin)
            threadToJoin.Join(1000);
        _winEventProc = null;
    }
}
