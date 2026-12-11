using System;
using System.Collections.Generic;
using System.Linq;

namespace SnugWin.Core.Remote;

/// <summary>
/// How a remote app routes audio relative to video capture streams.
/// </summary>
public enum CaptureAudio
{
    /// <summary>Spawns a dedicated audio-only capture stream attached to the main display.</summary>
    SeparateStream,
    /// <summary>No separate audio-only capture stream; every capture stream carries picture
    /// (e.g., AskLink registers video and audio on one stream; ToDesk keeps audio outside capture).</summary>
    NoSeparateStream
}

public sealed record CaptureSource(string ProcessName, CaptureAudio Audio);

public sealed record CaptureSample(
    bool? Active,
    uint? Display,
    IReadOnlySet<uint>? Listed)
{
    public static readonly CaptureSample Unknown = new(null, null, null);
}

public abstract record CaptureStreamEvent
{
    public sealed record DisplayDescribed(uint DisplayId) : CaptureStreamEvent;
    public sealed record SoundAdded(ulong StreamId) : CaptureStreamEvent;
    public sealed record CaptureStarted(ulong StreamId) : CaptureStreamEvent;
    public sealed record CaptureStopped(ulong StreamId) : CaptureStreamEvent;
    public sealed record Released(ulong StreamId) : CaptureStreamEvent;
}

public sealed record CaptureStreamRecord(
    DateTimeOffset Timestamp,
    CaptureStreamEvent Event,
    int? ProcessId = null);

/// <summary>
/// Tracks active capture streams by stream handle, resolving active status,
/// currently streamed display, and the display listing captured at run start.
/// Ported from upstream <c>CaptureStreams.swift</c>.
/// </summary>
public sealed class CaptureStreams
{
    public static readonly TimeSpan RestartGrace = TimeSpan.FromSeconds(3);

    private sealed class StreamEntry
    {
        public uint? Display { get; }
        public bool Sound { get; }
        public DateTimeOffset Started { get; }
        public DateTimeOffset? Stopped { get; set; }

        public StreamEntry(uint? display, bool sound, DateTimeOffset started)
        {
            Display = display;
            Sound = sound;
            Started = started;
        }

        public bool IsAlive(DateTimeOffset now) =>
            Stopped is not { } stopped || now - stopped <= RestartGrace;
    }

    private readonly CaptureAudio _audio;
    private readonly Dictionary<ulong, StreamEntry> _streams = new();
    private readonly HashSet<ulong> _soundOutputs = new();
    private readonly HashSet<uint> _describedSinceStart = new();
    private uint? _lastDescribed;
    private HashSet<uint>? _runListing;

    public CaptureStreams(CaptureAudio audio)
    {
        _audio = audio;
    }

    public void Apply(CaptureStreamRecord record)
    {
        PruneExpired(record.Timestamp);

        switch (record.Event)
        {
            case CaptureStreamEvent.DisplayDescribed d:
                _lastDescribed = d.DisplayId;
                _describedSinceStart.Add(d.DisplayId);
                break;

            case CaptureStreamEvent.SoundAdded s:
                _soundOutputs.Add(s.StreamId);
                break;

            case CaptureStreamEvent.CaptureStarted start:
                if (_streams.Count == 0)
                    _runListing = new HashSet<uint>(_describedSinceStart);
                _describedSinceStart.Clear();
                _streams[start.StreamId] = new StreamEntry(
                    _lastDescribed,
                    _soundOutputs.Remove(start.StreamId),
                    record.Timestamp);
                break;

            case CaptureStreamEvent.CaptureStopped stop:
                RecordStop(stop.StreamId, record.Timestamp);
                break;

            case CaptureStreamEvent.Released rel:
                RecordStop(rel.StreamId, record.Timestamp);
                break;
        }
    }

    public bool IsActive(DateTimeOffset now) =>
        _streams.Values.Any(s => s.IsAlive(now));

    /// <summary>True when any started stream has not been stopped or released yet.</summary>
    public bool HasUnstoppedStream =>
        _streams.Values.Any(s => s.Stopped is null);

    public uint? StreamingDisplay(DateTimeOffset now)
    {
        StreamEntry? latest = null;
        foreach (var entry in _streams.Values)
        {
            if (!entry.IsAlive(now) || !CarriesPicture(entry))
                continue;
            if (latest is null || entry.Started > latest.Started)
                latest = entry;
        }
        return latest?.Display;
    }

    public IReadOnlySet<uint>? ListedAtStart(DateTimeOffset now)
    {
        if (!IsActive(now) || _runListing is not { Count: > 0 })
            return null;
        return new HashSet<uint>(_runListing);
    }

    public CaptureSample Sample(DateTimeOffset now) =>
        new(IsActive(now), StreamingDisplay(now), ListedAtStart(now));

    public static CaptureStreams Resumed(
        IEnumerable<CaptureStreamRecord> history,
        IEnumerable<CaptureStreamRecord> live,
        int? processId,
        CaptureAudio audio)
    {
        var streams = new CaptureStreams(audio);
        DateTimeOffset? lastHistoryAt = null;

        foreach (var r in history)
        {
            lastHistoryAt = r.Timestamp;
            if (processId is not null && r.ProcessId == processId)
                streams.Apply(r);
        }

        DateTimeOffset after = lastHistoryAt ?? DateTimeOffset.MinValue;
        foreach (var r in live)
        {
            if (r.Timestamp > after)
                streams.Apply(r);
        }

        return streams;
    }

    private bool CarriesPicture(StreamEntry stream) =>
        _audio == CaptureAudio.NoSeparateStream || !stream.Sound;

    private void RecordStop(ulong streamId, DateTimeOffset timestamp)
    {
        if (!_streams.TryGetValue(streamId, out var existing))
        {
            // Mid-run join from outside the history window: insert placeholder so a follow-up start
            // within RestartGrace is treated as part of the ongoing run rather than a fresh listing.
            existing = new StreamEntry(null, false, DateTimeOffset.MinValue);
            _streams[streamId] = existing;
        }

        existing.Stopped ??= timestamp;
    }

    private void PruneExpired(DateTimeOffset now)
    {
        if (_streams.Count == 0) return;
        List<ulong>? dead = null;
        foreach (var kv in _streams)
        {
            if (!kv.Value.IsAlive(now))
            {
                dead ??= new List<ulong>();
                dead.Add(kv.Key);
            }
        }
        if (dead is null) return;
        foreach (ulong id in dead)
            _streams.Remove(id);
    }
}
