using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Session;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskLogTests
{
    private static IReadOnlyList<RustDeskLogEvent> Events(IEnumerable<string> lines)
    {
        var list = new List<RustDeskLogEvent>();
        foreach (string line in lines)
        {
            if (RustDeskLogLine.Parse(line) is { } parsed)
                list.Add(parsed.Event);
        }
        return list;
    }

    private static RustDeskLogLine Line(string time, string rest) =>
        RustDeskLogLine.Parse($"[2026-12-10 {time}.000000 -08:00] {rest}")!;

    private static readonly TimeZoneInfo FixtureZone =
        TimeZoneInfo.CreateCustomTimeZone("UTC-08", TimeSpan.FromHours(-8), "UTC-08", "UTC-08");

    private static string Clock(DateTimeOffset date) =>
        TimeZoneInfo.ConvertTime(date, FixtureZone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    [Fact]
    public void Parse_RecognizesStartStopDisplayAndTimezoneTimestamps()
    {
        var start = RustDeskLogLine.Parse("[2026-12-03 19:00:16.252131 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor2");
        Assert.NotNull(start);
        Assert.Equal(new RustDeskLogEvent.StreamStarted(2), start!.Event);
        double unixSeconds = (start.Date - DateTimeOffset.UnixEpoch).TotalSeconds;
        Assert.True(Math.Abs(unixSeconds - 1_796_353_216.252131) < 1e-5);

        var display = RustDeskLogLine.Parse("[2026-12-03 19:00:16.252200 -08:00] DEBUG [src/server/video_service.rs:487] #displays=3, current=2, origin: (-1080, 0), width=2160, height=4680, cpus=15/15, name:123");
        Assert.NotNull(display);
        var sd = Assert.IsType<RustDeskLogEvent.StreamDisplay>(display!.Event);
        Assert.Equal(2, sd.Monitor);
        Assert.Equal(123u, sd.DisplayId);
        Assert.Null(sd.DeviceName);
        Assert.Equal(new RectD(-1080, 0, 2160, 4680), sd.Bounds);

        var stop = RustDeskLogLine.Parse("[2026-12-03 19:00:16.322392 +08:00] INFO [src/server/video_service.rs:1055] stop video service: monitor0");
        Assert.NotNull(stop);
        Assert.Equal(new RustDeskLogEvent.StreamStopped(0), stop!.Event);

        double gap = (stop.Date - start.Date).TotalSeconds;
        Assert.True(Math.Abs(gap - (0.070261 - 16 * 3600)) < 1e-5);

        var serverUnix = RustDeskLogLine.Parse("[2026-12-10 05:50:27.591872 -08:00] INFO [src/ipc.rs:776] Started ipc server at path: /tmp/RustDesk-501/ipc");
        Assert.Equal(new RustDeskLogEvent.ServerStarted(), serverUnix?.Event);

        var serverWin = RustDeskLogLine.Parse(@"[2026-12-10 05:50:27.591872 +08:00] INFO [src/ipc.rs:776] Started ipc server at path: \\.\pipe\RustDesk\query");
        Assert.Equal(new RustDeskLogEvent.ServerStarted(), serverWin?.Event);
    }

    [Fact]
    public void Parse_SupportsWindowsDxgiDeviceNamesAndMapsToSnugDisplays()
    {
        var winDisplay = RustDeskLogLine.Parse(@"[2026-12-03 19:00:16.252200 +08:00] DEBUG [src/server/video_service.rs:487] #displays=2, current=1, origin: (2560, 0), width=1080, height=1900, cpus=16/16, name:\\.\DISPLAY2");
        Assert.NotNull(winDisplay);
        var sd = Assert.IsType<RustDeskLogEvent.StreamDisplay>(winDisplay!.Event);
        Assert.Equal(1, sd.Monitor);
        Assert.Null(sd.DisplayId);
        Assert.Equal(@"\\.\DISPLAY2", sd.DeviceName);
        Assert.Equal(new RectD(2560, 0, 1080, 1900), sd.Bounds);

        var streams = new RustDeskStreams();
        streams.Take(new RustDeskLogEvent.StreamStarted(1));
        streams.Take(sd);

        // Numeric property stays null on Windows device-name log; ResolveStreamedDisplay maps to Snug display ID
        Assert.Null(streams.Streamed);
        var snug2 = new SnugDisplayInfo(101u, @"\\.\DISPLAY2", new RectD(2560, 0, 1080, 1900));
        Assert.Equal(101u, streams.ResolveStreamedDisplay([snug2]));

        // Bounds fallback works even if DeviceName differs or is omitted on SnugDisplayInfo
        var snugByBounds = new SnugDisplayInfo(102u, null, new RectD(2560, 0, 1080, 1900));
        Assert.Equal(102u, streams.ResolveStreamedDisplay([snugByBounds]));

        // Physical monitor fallback works via allMonitors when not in snugDisplays
        Assert.Equal(77u, streams.ResolveStreamedDisplay(
            Array.Empty<SnugDisplayInfo>(),
            [(77u, @"\\.\DISPLAY2", new RectD(2560, 0, 1080, 1900))]));
    }

    [Fact]
    public void Parse_IgnoresOtherMessagesCameraTruncatedAndContinuationLines()
    {
        string[] ignored =
        [
            "[2026-12-03 18:59:47.377397 -08:00] INFO [src/server/display_service.rs:721] Displays changed",
            "[2026-12-03 18:59:47.481906 -08:00] INFO [src/server/video_service.rs:769] switch to refresh",
            "[2026-12-03 18:59:47.481906 -08:00] INFO [src/server/video_service.rs:1043] new video service: camera0",
            "[2026-12-10 05:50:27.772648 -08:00] INFO [src/ipc.rs:776] Started ipc_url server at path: /tmp/RustDesk-501/ipc_url",
            "[2026-12-10 05:50:27.772648 -08:00] INFO [src/ipc.rs:774] Started protected ipc service server: postfix=_service",
            "[2026-12-03 18:59:47.352341 -08:00] DEBUG [src/server/video_service.rs:487] #displays=3, current=0, origin: (0, 0), wid",
            "[2026-12-03 18:59:47.35",
            "    at src/server/connection.rs:1507"
        ];

        foreach (string line in ignored)
            Assert.Null(RustDeskLogLine.Parse(line));
    }

    [Fact]
    public void Replay_RealLogFixtureMatchesExpectedScreenTransitions()
    {
        var streams = new RustDeskStreams();
        var seen = new List<uint>();

        foreach (var ev in Events(RustDeskFixtures.LoadLogLines("rustdesk-log-20261203")))
        {
            streams.Take(ev);
            if (streams.Streamed is { } display && (seen.Count == 0 || seen[^1] != display))
                seen.Add(display);
        }

        Assert.Equal([1u, 123u, 124u, 1u, 125u, 1u], seen);
        Assert.Equal([0], [.. streams.Active]);
    }

    [Fact]
    public void Replay155_ThroughConnectionTracker_MatchesConnectsDisconnectsAndDisplays()
    {
        var lines = RustDeskFixtures.LoadLogLines("rustdesk-155-log-20261210")
            .Select(RustDeskLogLine.Parse)
            .Where(l => l is not null)
            .Select(l => l!)
            .ToArray();

        int idx = 0;
        var streams = new RustDeskStreams();
        var tracker = new ConnectionTracker();
        var connects = new List<string>();
        var disconnects = new List<string>();
        var seen = new List<uint>();

        var now = lines[0].Date;
        var end = lines[^1].Date.AddSeconds(3);
        while (now <= end)
        {
            while (idx < lines.Length && lines[idx].Date <= now)
            {
                streams.Take(lines[idx].Event);
                idx++;
            }

            var observation = RustDeskRemote.Observation(streams, readable: true);
            if (observation.StreamedDisplay is { } display && (seen.Count == 0 || seen[^1] != display))
                seen.Add(display);

            switch (tracker.Update(observation, "RustDesk", now))
            {
                case ConnectionEvent.Connected:
                    connects.Add(Clock(now));
                    break;
                case ConnectionEvent.Disconnected:
                    disconnects.Add(Clock(now));
                    break;
            }

            now = now.AddSeconds(0.5);
        }

        Assert.Equal(["06:02:06", "06:03:52", "06:04:36"], connects);
        Assert.Equal(["06:03:47", "06:04:17", "06:06:15"], disconnects);
        Assert.Equal([1u, 53u, 1u, 57u], seen);
    }

    [Fact]
    public void Merged_HandoffAcrossTwoLogs_ClearsOlderStream()
    {
        var gui = Line("06:00:00", "INFO [src/server/video_service.rs:1043] new video service: monitor0");
        var server = Line("06:00:05", "INFO [src/ipc.rs:776] Started ipc server at path: /tmp/RustDesk-501/ipc");
        var streams = new RustDeskStreams();
        foreach (var item in RustDeskLogLine.Merged([[gui], [server]]))
            streams.Take(item.Event);
        Assert.Empty(streams.Active);
    }

    [Fact]
    public void Merged_OlderRestartInLaterLog_DoesNotClearNewerStream()
    {
        RustDeskLogLine[] root =
        [
            Line("07:00:00", "INFO [src/ipc.rs:776] Started ipc server at path: /tmp/RustDesk-501/ipc"),
            Line("07:10:00", "INFO [src/server/video_service.rs:1043] new video service: monitor2")
        ];
        RustDeskLogLine[] server =
        [
            Line("06:00:00", "INFO [src/ipc.rs:776] Started ipc server at path: /tmp/RustDesk-501/ipc"),
            Line("06:30:00", "INFO [src/server/video_service.rs:1043] new video service: monitor0")
        ];
        var streams = new RustDeskStreams();
        foreach (var item in RustDeskLogLine.Merged([root, server]))
            streams.Take(item.Event);
        Assert.Equal([2], [.. streams.Active]);
    }

    [Fact]
    public void Merged_WallClockSetBack_PreservesIntraFileOrder()
    {
        RustDeskLogLine[] log =
        [
            Line("06:00:10", "INFO [src/server/video_service.rs:1043] new video service: monitor0"),
            Line("06:00:05", "INFO [src/server/video_service.rs:1055] stop video service: monitor0")
        ];
        var streams = new RustDeskStreams();
        foreach (var item in RustDeskLogLine.Merged([log, []]))
            streams.Take(item.Event);
        Assert.Empty(streams.Active);
    }

    [Fact]
    public void ServerRestart_ClearsActiveStreamsAndDisplays()
    {
        var streams = new RustDeskStreams();
        RustDeskLogEvent[] sequence =
        [
            new RustDeskLogEvent.StreamStarted(0),
            new RustDeskLogEvent.StreamDisplay(0, 1u),
            new RustDeskLogEvent.ServerStarted()
        ];
        foreach (var ev in sequence)
            streams.Take(ev);

        Assert.Empty(streams.Active);
        streams.Take(new RustDeskLogEvent.StreamStarted(0));
        Assert.Null(streams.Streamed);
    }

    [Fact]
    public void SwitchingScreens_ReturnsNullWhileTwoStreamsOverlapThenNewDisplay()
    {
        var streams = new RustDeskStreams();
        RustDeskLogEvent[] sequence =
        [
            new RustDeskLogEvent.StreamStarted(0),
            new RustDeskLogEvent.StreamDisplay(0, 1u),
            new RustDeskLogEvent.StreamStarted(2),
            new RustDeskLogEvent.StreamDisplay(2, 123u)
        ];
        foreach (var ev in sequence)
            streams.Take(ev);

        Assert.Null(streams.Streamed);
        streams.Take(new RustDeskLogEvent.StreamStopped(0));
        Assert.Equal(123u, streams.Streamed);
    }

    [Fact]
    public void RestartForgetsDisplay_UntilFreshDisplaysLineArrives()
    {
        var streams = new RustDeskStreams();
        RustDeskLogEvent[] sequence =
        [
            new RustDeskLogEvent.StreamStarted(2),
            new RustDeskLogEvent.StreamDisplay(2, 123u),
            new RustDeskLogEvent.StreamStopped(2),
            new RustDeskLogEvent.StreamStarted(2)
        ];
        foreach (var ev in sequence)
            streams.Take(ev);

        Assert.Null(streams.Streamed);
        streams.Take(new RustDeskLogEvent.StreamDisplay(2, 124u));
        Assert.Equal(124u, streams.Streamed);
    }
}
