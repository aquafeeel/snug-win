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
/// RustDesk remote adapter for Windows (1.5.3 and 1.5.4+/1.5.5+ compatible):
/// 1. Tails <c>RustDesk_rCURRENT.log</c> from offset 0 across user and service directories so
///    mid-session startups catch active streams immediately.
/// 2. Chronologically merges parsed log events via <see cref="RustDeskLogLine.Merged"/> and updates
///    <see cref="RustDeskStreams"/> (a new <c>Started ipc server</c> invalidates earlier streams).
/// 3. Clears active streams when no <c>rustdesk.exe</c> process is running.
/// 4. Reports unreadable log files or unwritable log directories explicitly via <see cref="LogProblem"/>
///    and returns absent (<c>Present == false</c>) instead of stale cached streams.
/// 5. Resolves Windows <c>\\.\DISPLAY*</c> device names and bounds to Snug display IDs.
/// </summary>
public sealed class RustDeskRemoteAdapter : IRemoteAdapter
{
    private readonly LogTail[] _tails;
    private readonly Func<RustDeskProcessState> _findHostState;
    private readonly Func<bool> _isInstalled;
    private readonly Func<IReadOnlyList<string>> _findUnwritableDirs;
    private readonly Func<IReadOnlyList<MonitorSnapshot>> _activeMonitors;

    private readonly RustDeskStreams _streams = new();

    private bool? _wasRunning;
    private uint? _lastStreamedLogged;

    public string? LogProblem { get; private set; }

    public RustDeskRemoteAdapter()
        : this(
            logPaths: RustDeskHost.CandidateCurrentLogPaths(),
            findHostState: RustDeskHost.FindHostProcessState,
            isInstalled: RustDeskHost.IsInstalled,
            findUnwritableDirs: static () => RustDeskHost.FindUnwritableLogDirectories(),
            activeMonitors: DisplayConfigService.GetActiveMonitors)
    {
    }

    internal RustDeskRemoteAdapter(
        IEnumerable<string> logPaths,
        Func<RustDeskProcessState> findHostState,
        Func<bool> isInstalled,
        Func<IReadOnlyList<string>>? findUnwritableDirs = null,
        Func<IReadOnlyList<MonitorSnapshot>>? activeMonitors = null)
    {
        _tails = logPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => new LogTail(p, initialWindow: null))
            .ToArray();
        _findHostState = findHostState;
        _isInstalled = isInstalled;
        _findUnwritableDirs = findUnwritableDirs ?? (static () => Array.Empty<string>());
        _activeMonitors = activeMonitors ?? (static () => Array.Empty<MonitorSnapshot>());
    }

    public RemoteIdentity Identity => RustDeskRemote.Identity;

    public bool IsInstalled() => _isInstalled();

    public RemoteReading Sample(
        DateTimeOffset wallClock,
        bool wasConnected,
        IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        var problems = new List<string>();
        var unwritable = _findUnwritableDirs();
        if (unwritable.Count > 0)
            problems.Add(RustDeskRemote.UnwritableLogs(unwritable));

        var logs = new List<IReadOnlyList<RustDeskLogLine>>(_tails.Length);
        foreach (var tail in _tails)
        {
            try
            {
                var parsedLines = new List<RustDeskLogLine>();
                foreach (string raw in tail.Poll())
                {
                    if (RustDeskLogLine.Parse(raw) is { } parsed)
                        parsedLines.Add(parsed);
                }
                logs.Add(parsedLines);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
            {
                if (!IsSystemServiceLogPath(tail.Path))
                    problems.Add($"读不了 {RustDeskHost.AbbreviatePath(tail.Path)}：{ex.Message}");
            }
            catch (Exception ex)
            {
                problems.Add($"读不了 {RustDeskHost.AbbreviatePath(tail.Path)}：{ex.Message}");
            }
        }

        foreach (var line in RustDeskLogLine.Merged(logs))
            _streams.Take(line.Event);

        var state = _findHostState();
        bool running = state.Pids.Count > 0;
        if (_wasRunning != running)
        {
            if (running)
                Log.Info($"RustDesk 进程：{state.OldestPid ?? state.Pids[0]}");
            else if (_wasRunning == true)
                Log.Info("RustDesk 进程：没在运行");
            _wasRunning = running;
        }

        if (!running)
            _streams.Reset();

        NoteProblem(problems.Count == 0 ? null : string.Join("；", problems));

        bool readable = LogProblem is null;
        uint? resolvedDisplay = readable ? ResolveStreamed(snugDisplays) : null;
        var observation = RustDeskRemote.Observation(_streams, readable, resolvedDisplay);

        if (observation.StreamedDisplay is { } streamed && streamed != _lastStreamedLogged)
        {
            _lastStreamedLogged = streamed;
            Log.Info($"RustDesk 推的屏：#{streamed}");
        }
        else if (observation.StreamedDisplay is null)
        {
            _lastStreamedLogged = null;
        }

        return new RemoteReading(Identity, observation, wallClock);
    }

    private void NoteProblem(string? problem)
    {
        if (string.Equals(problem, LogProblem, StringComparison.Ordinal))
            return;

        if (problem is not null)
            Log.Error($"认不出 RustDesk 的远程：{problem}");
        else
            Log.Info("RustDesk 的日志又读得到了");

        LogProblem = problem;
    }

    private static bool IsSystemServiceLogPath(string path) =>
        path.Contains("ServiceProfiles", StringComparison.OrdinalIgnoreCase);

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
}
