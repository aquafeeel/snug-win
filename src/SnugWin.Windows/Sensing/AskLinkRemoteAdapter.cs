using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.AskLink;
using SnugWin.Windows.Display;

namespace SnugWin.Windows.Sensing;

/// <summary>
/// Windows remote adapter for AskLink (连连控).
/// Detects active controlled sessions via AskLink's topmost floating overlay window
/// (plus optional capture stream sample) and tracks connection-time display availability
/// so newly created Snug virtual screens trigger a reconnect prompt.
/// </summary>
public sealed class AskLinkRemoteAdapter : IRemoteAdapter
{
    private readonly Func<IReadOnlyList<int>> _findPids;
    private readonly Func<IReadOnlyCollection<int>, bool> _isOverlayVisible;
    private readonly Func<bool> _isInstalled;
    private readonly Func<DateTimeOffset, CaptureSample> _sampleCapture;
    private readonly Func<IReadOnlyList<MonitorSnapshot>> _activeMonitors;

    private bool _wasPresent;
    private DateTimeOffset? _connectedAt;
    private int? _monitorsAtConnect;
    private HashSet<uint>? _snugAtConnect;

    public AskLinkRemoteAdapter()
        : this(
            findPids: AskLinkHost.FindRunningPids,
            isOverlayVisible: AskLinkHost.IsOverlayVisible,
            isInstalled: AskLinkHost.IsInstalled,
            sampleCapture: null,
            activeMonitors: DisplayConfigService.GetActiveMonitors)
    {
    }

    internal AskLinkRemoteAdapter(
        Func<IReadOnlyList<int>> findPids,
        Func<IReadOnlyCollection<int>, bool> isOverlayVisible,
        Func<bool> isInstalled,
        Func<DateTimeOffset, CaptureSample>? sampleCapture = null,
        Func<IReadOnlyList<MonitorSnapshot>>? activeMonitors = null)
    {
        _findPids = findPids;
        _isOverlayVisible = isOverlayVisible;
        _isInstalled = isInstalled;
        _sampleCapture = sampleCapture ?? (static _ => CaptureSample.Unknown);
        _activeMonitors = activeMonitors ?? (static () => Array.Empty<MonitorSnapshot>());
    }

    public RemoteIdentity Identity => AskLinkRemote.Identity;

    public bool IsInstalled() => _isInstalled();

    public RemoteReading Sample(
        DateTimeOffset wallClock,
        bool wasConnected,
        IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        var pids = _findPids();
        if (pids.Count == 0)
        {
            ResetConnectionSnapshot();
            var emptySignals = new AskLinkSignals(OverlayVisible: false, CaptureSample.Unknown);
            return new RemoteReading(Identity, emptySignals.ToObservation(), wallClock);
        }

        bool overlay = _isOverlayVisible(pids);
        var capture = _sampleCapture(wallClock);
        var signals = new AskLinkSignals(overlay, capture);

        if (!signals.IsPresent)
        {
            ResetConnectionSnapshot();
            return new RemoteReading(Identity, signals.ToObservation(), wallClock);
        }

        var monitors = _activeMonitors();
        if (!_wasPresent)
        {
            _wasPresent = true;
            _connectedAt = wallClock;
            _monitorsAtConnect = monitors.Count;
            _snugAtConnect = new HashSet<uint>(snugDisplays.Select(s => s.DisplayId));
        }

        IReadOnlySet<uint> unreachable = ResolveUnreachable(signals, monitors, snugDisplays);
        return new RemoteReading(
            Identity,
            signals.ToObservation(unreachableOverride: unreachable),
            wallClock);
    }

    private IReadOnlySet<uint> ResolveUnreachable(
        AskLinkSignals signals,
        IReadOnlyList<MonitorSnapshot> monitors,
        IReadOnlyList<SnugDisplayInfo> snugDisplays)
    {
        if (signals.Capture.Listed is not null)
        {
            var online = new HashSet<uint>(monitors.Select(m => m.StableId));
            foreach (var s in snugDisplays)
                online.Add(s.DisplayId);
            uint? main = monitors.FirstOrDefault(m => m.IsPrimary)?.StableId;
            return signals.Unreachable(online, main) ?? new HashSet<uint>();
        }

        if (_monitorsAtConnect is not { } baseCount || monitors.Count <= baseCount)
            return new HashSet<uint>();

        var unreachable = new HashSet<uint>();
        foreach (var snug in snugDisplays)
        {
            bool createdAfterConnect = snug.OnlineAt is { } onlineAt
                ? _connectedAt.HasValue && onlineAt > _connectedAt.Value
                : _snugAtConnect is null || !_snugAtConnect.Contains(snug.DisplayId);

            if (createdAfterConnect)
                unreachable.Add(snug.DisplayId);
        }
        return unreachable;
    }

    private void ResetConnectionSnapshot()
    {
        _wasPresent = false;
        _connectedAt = null;
        _monitorsAtConnect = null;
        _snugAtConnect = null;
    }
}
