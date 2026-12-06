using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.CrossDesk;
using SnugWin.Core.Session;
using SnugWin.Core.Support;
using SnugWin.Windows.Display;

namespace SnugWin.Windows.Sensing;

/// <summary>
/// CrossDesk remote adapter for Windows:
/// watches CrossDesk process liveness via <see cref="UUProcessWatch"/>,
/// tails <c>%LOCALAPPDATA%\CrossDesk\logs\crossdesk.log</c> for sharing power-inhibitor state
/// and display slot enumeration (startup and 1.7.8+ idle re-listing), and reports any online
/// Snug displays that CrossDesk cannot see during active connections.
/// </summary>
public sealed class CrossDeskRemoteAdapter : IRemoteAdapter
{
    private readonly UUProcessWatch _processWatch;
    private readonly CrossDeskMultiLogTail _tail;
    private readonly CrossDeskSlots _slots = new();
    private readonly Func<bool> _isInstalled;
    private readonly Func<IReadOnlyList<string>> _onlineDeviceNames;
    private readonly Func<DateTimeOffset?> _oldestStartTime;
    private readonly Func<string?> _getVersion;

    private int? _lastPid;
    private int? _loggedOutdatedPid;
    private bool _hasObservedProcess;
    private bool _sharing;
    private bool _outdated;
    private bool _tailFailed;
    private string? _lastSlotsSummary;

    public CrossDeskRemoteAdapter()
        : this(
            logPaths: CrossDeskHost.CandidateLogPaths(),
            findPid: CrossDeskHost.FindRunningPid,
            isAlive: CrossDeskHost.IsProcessAlive,
            isInstalled: CrossDeskHost.IsInstalled,
            onlineDeviceNames: static () => DisplayConfigService.GetActiveMonitors().Select(m => m.DeviceName).ToArray(),
            oldestStartTime: CrossDeskHost.OldestCrossDeskStartTime,
            getVersion: CrossDeskHost.GetVersion)
    {
    }

    internal CrossDeskRemoteAdapter(
        string? logPath,
        Func<int?> findPid,
        Func<int, bool> isAlive,
        Func<bool> isInstalled,
        Func<IReadOnlyList<string>> onlineDeviceNames,
        Func<DateTimeOffset?>? oldestStartTime = null,
        Func<string?>? getVersion = null)
        : this(
            logPaths: [logPath ?? CrossDeskHost.DefaultLogPath],
            findPid: findPid,
            isAlive: isAlive,
            isInstalled: isInstalled,
            onlineDeviceNames: onlineDeviceNames,
            oldestStartTime: oldestStartTime,
            getVersion: getVersion)
    {
    }

    internal CrossDeskRemoteAdapter(
        IEnumerable<string> logPaths,
        Func<int?> findPid,
        Func<int, bool> isAlive,
        Func<bool> isInstalled,
        Func<IReadOnlyList<string>> onlineDeviceNames,
        Func<DateTimeOffset?>? oldestStartTime = null,
        Func<string?>? getVersion = null)
    {
        _processWatch = new UUProcessWatch(findPid, isAlive);
        _tail = new CrossDeskMultiLogTail(logPaths);
        _isInstalled = isInstalled;
        _onlineDeviceNames = onlineDeviceNames;
        _oldestStartTime = oldestStartTime ?? (static () => null);
        _getVersion = getVersion ?? CrossDeskHost.GetVersion;
    }

    public RemoteIdentity Identity => CrossDeskRemote.Identity;
    public bool IsLegacyVersion => _outdated;
    public bool HasLegacyUnseenScreensOnIdle { get; private set; }

    public bool IsInstalled() => _isInstalled();

    public void RefreshVersion() => NoteVersion(pid: null);

    public RemoteReading Sample(
        DateTimeOffset wallClock,
        bool wasConnected,
        IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        int? pid = _processWatch.Resolve(wallClock);

        if (!_hasObservedProcess)
        {
            _hasObservedProcess = true;
            _lastPid = pid;
            NoteVersion(pid);
            if (pid is not null)
                Log.Info($"CrossDesk 进程：{pid}");
        }
        else if (pid != _lastPid)
        {
            _lastPid = pid;
            _tail.Reset();
            _slots.Reset();
            _lastSlotsSummary = null;
            _sharing = false;
            _tailFailed = false;
            HasLegacyUnseenScreensOnIdle = false;
            NoteVersion(pid);
            Log.Info(pid is { } activePid ? $"CrossDesk 进程：{activePid}" : "CrossDesk 进程：没在运行");
        }

        if (pid is null)
        {
            HasLegacyUnseenScreensOnIdle = false;
            return new RemoteReading(
                Identity,
                CrossDeskRemote.Observation(running: false, sharing: false),
                wallClock);
        }

        try
        {
            var newLines = _tail.Poll();
            foreach (var raw in newLines)
            {
                var parsed = CrossDeskLogLine.Parse(raw);
                if (parsed is null) continue;
                _slots.Take(parsed);
                switch (parsed.Event)
                {
                    case CrossDeskLogEvent.Started:
                        _sharing = false;
                        break;
                    case CrossDeskLogEvent.SharingBegan:
                    case CrossDeskLogEvent.ControllerConnected:
                        _sharing = true;
                        break;
                    case CrossDeskLogEvent.SharingEnded:
                    case CrossDeskLogEvent.LastControllerLeft:
                        _sharing = false;
                        break;
                }
            }

            if (_tailFailed)
            {
                Log.Info("CrossDesk 日志又读得到了");
                _tailFailed = false;
            }
        }
        catch (Exception ex)
        {
            if (!_tailFailed)
            {
                Log.Error($"读不了 CrossDesk 日志（{ex.Message}）：看不出在场状态与认屏情况");
                _tailFailed = true;
            }
        }

        string? afterSummary = _slots.Summary;
        if (!string.IsNullOrEmpty(afterSummary) && afterSummary != _lastSlotsSummary)
        {
            _lastSlotsSummary = afterSummary;
            Log.Info($"CrossDesk 各格推的屏：{afterSummary}");
        }

        HashSet<uint>? slotUnreachable = null;
        if (_slots.Displays is not null)
        {
            var onlineNames = _onlineDeviceNames();
            if (_slots.Unreachable(snugDisplays, onlineNames) is { } evaluated)
                slotUnreachable = new HashSet<uint>(evaluated);
        }

        if (_outdated)
        {
            // Legacy CrossDesk (< 1.7.8) only registers displays at launch:
            // suppress Observation.UnreachableDisplays so Snug doesn't show futile "reconnect" prompts,
            // while tracking legacy idle unseen screens via slots and oldestStartTime fallback.
            if (_oldestStartTime() is { } oldestStart && snugDisplays.Count > 0)
            {
                foreach (var snug in snugDisplays)
                {
                    if (snug.OnlineAt is { } onlineAt && oldestStart < onlineAt)
                    {
                        slotUnreachable ??= new HashSet<uint>();
                        slotUnreachable.Add(snug.DisplayId);
                    }
                }
            }
            HasLegacyUnseenScreensOnIdle = !_sharing && slotUnreachable is { Count: > 0 };
            return new RemoteReading(
                Identity,
                CrossDeskRemote.Observation(
                    running: true,
                    sharing: _sharing,
                    unreachable: null,
                    slotSummary: _slots.Summary,
                    logReadable: !_tailFailed),
                wallClock);
        }

        HasLegacyUnseenScreensOnIdle = false;
        return new RemoteReading(
            Identity,
            CrossDeskRemote.Observation(
                running: true,
                sharing: _sharing,
                unreachable: slotUnreachable,
                slotSummary: _slots.Summary,
                logReadable: !_tailFailed),
            wallClock);
    }

    private void NoteVersion(int? pid)
    {
        string? version = _getVersion();
        bool outdated = CrossDeskRemote.RelistsWhenIdle(version) == false;
        _outdated = outdated;
        if (pid is { } p && outdated && _loggedOutdatedPid != p)
        {
            _loggedOutdatedPid = p;
            Log.Error($"CrossDesk {version} 低于 1.7.8：只在启动时认屏，远程中新建的 Snug 屏要重启 CrossDesk 才选得到，请升级");
        }
    }
}
