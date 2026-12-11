using System;
using System.Collections.Generic;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.RustDesk;

public sealed record RustDeskStreamTarget(
    uint? DisplayId,
    string? DeviceName,
    RectD? Bounds);

/// <summary>
/// Tracks active RustDesk video service monitor streams and the display each monitor currently captures.
/// Clears per-monitor display mapping on stream stop so topology refreshes wait for a fresh <c>#displays=</c> line.
/// Ported from upstream <c>RustDeskStreams.swift</c> with Windows device-name / bounds resolution.
/// </summary>
public sealed class RustDeskStreams
{
    private readonly HashSet<int> _active = new();
    private readonly Dictionary<int, RustDeskStreamTarget> _displays = new();

    public IReadOnlySet<int> Active => _active;

    public void Take(RustDeskLogEvent ev)
    {
        switch (ev)
        {
            case RustDeskLogEvent.ServerStarted:
                Reset();
                break;

            case RustDeskLogEvent.StreamStarted s:
                _active.Add(s.Monitor);
                break;

            case RustDeskLogEvent.StreamStopped s:
                _active.Remove(s.Monitor);
                _displays.Remove(s.Monitor);
                break;

            case RustDeskLogEvent.StreamDisplay d:
                _displays[d.Monitor] = new RustDeskStreamTarget(d.DisplayId, d.DeviceName, d.Bounds);
                break;
        }
    }

    public void Take(string? line)
    {
        if (RustDeskLogLine.Parse(line) is { } parsed)
            Take(parsed.Event);
    }

    public void Reset()
    {
        _active.Clear();
        _displays.Clear();
    }

    /// <summary>
    /// Currently streamed numeric <c>DisplayId</c> when exactly one monitor stream is active; otherwise <c>null</c>.
    /// </summary>
    public uint? Streamed => StreamedTarget?.DisplayId;

    /// <summary>
    /// Currently streamed target descriptor when exactly one monitor stream is active; otherwise <c>null</c>.
    /// </summary>
    public RustDeskStreamTarget? StreamedTarget
    {
        get
        {
            if (_active.Count != 1)
                return null;

            foreach (int monitor in _active)
                return _displays.TryGetValue(monitor, out var target) ? target : null;

            return null;
        }
    }

    /// <summary>
    /// Resolves the streamed display to a Snug or Windows monitor ID:
    /// prefers explicit numeric <see cref="RustDeskStreamTarget.DisplayId"/>, then matches Windows
    /// <c>\\.\DISPLAY*</c> device names and bounds against <paramref name="snugDisplays"/> first,
    /// falling back to <paramref name="allMonitors"/>.
    /// </summary>
    public uint? ResolveStreamedDisplay(
        IReadOnlyList<SnugDisplayInfo> snugDisplays,
        IReadOnlyList<(uint DisplayId, string DeviceName, RectD Bounds)>? allMonitors = null)
    {
        if (StreamedTarget is not { } target)
            return null;

        if (target.DisplayId is { } id)
            return id;

        string? normalizedTarget = RustDeskLogLine.NormalizeDeviceName(target.DeviceName);
        if (normalizedTarget is not null)
        {
            foreach (var snug in snugDisplays)
            {
                if (string.Equals(
                        RustDeskLogLine.NormalizeDeviceName(snug.DeviceName),
                        normalizedTarget,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return snug.DisplayId;
                }
            }
        }

        if (target.Bounds is { Width: > 0, Height: > 0 } tb)
        {
            foreach (var snug in snugDisplays)
            {
                if (snug.Bounds.Matches(tb, tolerance: 2.0))
                    return snug.DisplayId;
            }
        }

        if (allMonitors is not null)
        {
            if (normalizedTarget is not null)
            {
                foreach (var mon in allMonitors)
                {
                    if (string.Equals(
                            RustDeskLogLine.NormalizeDeviceName(mon.DeviceName),
                            normalizedTarget,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return mon.DisplayId;
                    }
                }
            }

            if (target.Bounds is { Width: > 0, Height: > 0 } fallbackBounds)
            {
                foreach (var mon in allMonitors)
                {
                    if (mon.Bounds.Matches(fallbackBounds, tolerance: 2.0))
                        return mon.DisplayId;
                }
            }
        }

        return null;
    }
}
