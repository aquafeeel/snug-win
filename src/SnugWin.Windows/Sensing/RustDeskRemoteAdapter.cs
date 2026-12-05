using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Support;
using SnugWin.Windows.Display;

namespace SnugWin.Windows.Sensing;

/// <summary>
/// RustDesk remote adapter for Windows:
/// 1. Checks <c>rustdesk.exe</c> process liveness first (exiting clears streams and resets IPC state).
/// 2. Queries <c>\\.\pipe\RustDesk\query</c> (<c>VideoConnCount</c>) when compatible; backs off via
///    <see cref="RustDeskBackoff"/> on timeouts/errors.
/// 3. When RustDesk 1.5.3+ rejects external client executables via peer-exe validation
///    (<see cref="RustDeskIpcResult.AuthRejected"/>), suppresses further IPC probes for that host PID
///    generation and derives remote-desktop presence and streamed display from <see cref="RustDeskStreams"/>
///    by tailing <c>RustDesk_rCURRENT.log</c> across user and service directories.
/// </summary>
public sealed class RustDeskRemoteAdapter : IRemoteAdapter
{
    private readonly LogTail[] _tails;
    private readonly Func<RustDeskProcessState> _findHostState;
    private readonly Func<RustDeskIpcResult> _queryIpc;
    private readonly Func<bool> _isInstalled;
    private readonly Func<IReadOnlyList<MonitorSnapshot>> _activeMonitors;

    private readonly RustDeskBackoff _backoff = new();
    private readonly RustDeskStreams _streams = new();

    private bool _hasObservedProcess;
    private int? _anchorPid;
    private DateTimeOffset? _anchorStartTime;
    private bool _ipcSuppressed;
    private string? _ipcFailure;
    private string? _logFailure;
    private uint? _lastStreamedLogged;

    public RustDeskRemoteAdapter()
        : this(
            logPaths: RustDeskHost.CandidateCurrentLogPaths(),
            findHostState: RustDeskHost.FindHostProcessState,
            queryIpc: static () => RustDeskIpc.Query(),
            isInstalled: RustDeskHost.IsInstalled,
            activeMonitors: DisplayConfigService.GetActiveMonitors)
    {
    }

    internal RustDeskRemoteAdapter(
        IEnumerable<string> logPaths,
        Func<RustDeskProcessState> findHostState,
        Func<RustDeskIpcResult> queryIpc,
        Func<bool> isInstalled,
        Func<IReadOnlyList<MonitorSnapshot>>? activeMonitors = null)
    {
        _tails = logPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => new LogTail(p))
            .ToArray();
        _findHostState = findHostState;
        _queryIpc = queryIpc;
        _isInstalled = isInstalled;
        _activeMonitors = activeMonitors ?? (static () => Array.Empty<MonitorSnapshot>());
    }

    public RemoteIdentity Identity => RustDeskRemote.Identity;

    public bool IsInstalled() => _isInstalled();

    public RemoteReading Sample(
        DateTimeOffset wallClock,
        bool wasConnected,
        IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        var state = _findHostState();
        if (state.Pids.Count == 0)
        {
            if (!_hasObservedProcess || _anchorPid is not null)
            {
                if (_hasObservedProcess)
                    Log.Info("RustDesk 进程：没在运行");
                ResetHostSessionState();
            }

            _hasObservedProcess = true;
            _anchorPid = null;
            _anchorStartTime = null;
            return new RemoteReading(Identity, RustDeskRemote.Observation(connections: 0, streamed: null), wallClock);
        }

        if (!_hasObservedProcess || _anchorPid is null || !state.Pids.Contains(_anchorPid.Value))
        {
            ResetHostSessionState();
            _hasObservedProcess = true;
            _anchorPid = state.OldestPid ?? state.Pids[0];
            _anchorStartTime = state.OldestStartTime;
            Log.Info($"RustDesk 进程：{_anchorPid}");
        }

        PollLogs();
        uint? streamed = ResolveStreamed(snugDisplays);

        if (!_ipcSuppressed)
        {
            if (!_backoff.ShouldAsk())
                return new RemoteReading(Identity, RustDeskRemote.Observation(connections: null, streamed: null), wallClock);

            var ipc = _queryIpc();
            switch (ipc)
            {
                case RustDeskIpcResult.Connected c:
                    _backoff.Record(succeeded: true);
                    if (_ipcFailure is not null)
                    {
                        Log.Info("RustDesk 的连接数又问得到了");
                        _ipcFailure = null;
                    }
                    if (c.Count == 0)
                    {
                        _streams.Reset();
                        _lastStreamedLogged = null;
                        return new RemoteReading(Identity, RustDeskRemote.Observation(0, null), wallClock);
                    }
                    NoteStreamedDisplay(streamed);
                    return new RemoteReading(Identity, RustDeskRemote.Observation(c.Count, streamed), wallClock);

                case RustDeskIpcResult.NotListening:
                    _backoff.Record(succeeded: true);
                    if (_ipcFailure is not null)
                    {
                        Log.Info("RustDesk 的连接数又问得到了");
                        _ipcFailure = null;
                    }
                    _streams.Reset();
                    _lastStreamedLogged = null;
                    return new RemoteReading(Identity, RustDeskRemote.Observation(0, null), wallClock);

                case RustDeskIpcResult.AuthRejected ar:
                    _ipcSuppressed = true;
                    _ipcFailure = null;
                    Log.Info($"RustDesk 本机 IPC 校验拒绝外部进程（{ar.Reason}），当前进程周期内暂停 IPC 探测并改用日志推流判在场");
                    break;

                default:
                    string reason = DescribeIpcFailure(ipc);
                    _backoff.Record(succeeded: false);
                    if (!string.Equals(reason, _ipcFailure, StringComparison.Ordinal))
                    {
                        Log.Error($"问不到 RustDesk 的连接数（{reason}）：认不出它的远程，之后隔几拍再问，最长约 16 秒");
                        _ipcFailure = reason;
                    }
                    return new RemoteReading(Identity, RustDeskRemote.Observation(connections: null, streamed: null), wallClock);
            }
        }

        if (_streams.Active.Count > 0)
            NoteStreamedDisplay(streamed);
        else
            _lastStreamedLogged = null;

        return new RemoteReading(
            Identity,
            RustDeskRemote.ObservationFromStreams(_streams.Active.Count, streamed),
            wallClock);
    }

    private void ResetHostSessionState()
    {
        _streams.Reset();
        _backoff.Reset();
        _ipcSuppressed = false;
        _ipcFailure = null;
        _logFailure = null;
        _lastStreamedLogged = null;
        foreach (var tail in _tails)
            tail.Reset();
    }

    private void PollLogs()
    {
        List<string>? failures = null;
        foreach (var tail in _tails)
        {
            try
            {
                foreach (string raw in tail.Poll())
                {
                    if (RustDeskLogLine.Parse(raw) is not { } parsed)
                        continue;

                    if (_anchorStartTime is { } startedAt && parsed.Date < startedAt - TimeSpan.FromSeconds(2))
                        continue;

                    _streams.Take(parsed.Event);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
            {
                // silently skip permission-restricted service log directories
            }
            catch (Exception ex)
            {
                failures ??= new List<string>();
                failures.Add($"{tail.Path}：{ex.Message}");
            }
        }

        string? failure = failures is { Count: > 0 } ? string.Join("；", failures) : null;
        if (!string.Equals(failure, _logFailure, StringComparison.Ordinal))
        {
            if (failure is not null)
                Log.Error($"读不了 RustDesk 的日志（{failure}）：跑着被控端的若是这份，就看不出它在推哪块屏");
            else
                Log.Info("RustDesk 的日志又读得到了");
            _logFailure = failure;
        }
    }

    private uint? ResolveStreamed(IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        if (_streams.Active.Count != 1)
            return null;

        uint? direct = _streams.ResolveStreamedDisplay(snugDisplays);
        if (direct is not null || _streams.StreamedTarget is not { DisplayId: null })
            return direct;

        var monitors = _activeMonitors()
            .Select(m => (m.StableId, m.DeviceName, m.Bounds))
            .ToArray();
        return _streams.ResolveStreamedDisplay(snugDisplays, monitors);
    }

    private void NoteStreamedDisplay(uint? streamed)
    {
        if (streamed is { } d && d != _lastStreamedLogged)
        {
            _lastStreamedLogged = d;
            Log.Info($"RustDesk 推的屏：#{d}");
        }
    }

    private static string DescribeIpcFailure(RustDeskIpcResult ipc) => ipc switch
    {
        RustDeskIpcResult.TimedOut => $"等了 {RustDeskIpc.DefaultTimeoutMs}ms 没回",
        RustDeskIpcResult.ProtocolError p => p.Reason,
        RustDeskIpcResult.SystemError s => s.Reason,
        _ => ipc.ToString()
    };
}
