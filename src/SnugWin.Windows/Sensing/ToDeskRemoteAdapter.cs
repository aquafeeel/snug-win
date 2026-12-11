using System;
using System.Collections.Generic;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.ToDesk;
using SnugWin.Core.Support;

namespace SnugWin.Windows.Sensing;

/// <summary>
/// Windows remote adapter for ToDesk.
/// Presence is driven solely by the per-session desktop process (<see cref="ToDeskHost.FindSessionPid"/>),
/// while optional capture stream state contributes streamed display identification when available.
/// </summary>
public sealed class ToDeskRemoteAdapter : IRemoteAdapter
{
    private readonly Func<int?> _findSessionPid;
    private readonly Func<bool> _isInstalled;
    private readonly Func<DateTimeOffset, CaptureSample> _sampleCapture;

    private int? _lastSessionPid;

    public ToDeskRemoteAdapter()
        : this(
            findSessionPid: ToDeskHost.FindSessionPid,
            isInstalled: ToDeskHost.IsInstalled,
            sampleCapture: null)
    {
    }

    internal ToDeskRemoteAdapter(
        Func<int?> findSessionPid,
        Func<bool> isInstalled,
        Func<DateTimeOffset, CaptureSample>? sampleCapture = null)
    {
        _findSessionPid = findSessionPid;
        _isInstalled = isInstalled;
        _sampleCapture = sampleCapture ?? (static _ => CaptureSample.Unknown);
    }

    public RemoteIdentity Identity => ToDeskRemote.Identity;

    public bool IsInstalled() => _isInstalled();

    public RemoteReading Sample(
        DateTimeOffset wallClock,
        bool wasConnected,
        IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        int? sessionPid = _findSessionPid();
        if (sessionPid != _lastSessionPid)
        {
            _lastSessionPid = sessionPid;
            Log.Info(sessionPid is { } pid ? $"ToDesk 会话进程：{pid}" : "ToDesk 会话进程：已退出");
        }

        var capture = _sampleCapture(wallClock);
        var signals = new ToDeskSignals(sessionPid.HasValue, capture);
        return new RemoteReading(Identity, signals.ToObservation(), wallClock);
    }
}
