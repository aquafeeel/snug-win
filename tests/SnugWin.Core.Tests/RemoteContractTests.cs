using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.AskLink;
using SnugWin.Core.Remotes.CrossDesk;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Remotes.ToDesk;
using SnugWin.Core.Session;
using SnugWin.Core.Touch;
using SnugWin.Windows.Windows;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class RemoteContractTests
{
    public enum FingerGesture
    {
        Tap,
        HoldRelease,
        HoldDrag,
        Slide
    }

    public readonly record struct GestureOutcome(int Clicks = 0, int RightClicks = 0, int Selections = 0, int Scrolls = 0)
    {
        public static GestureOutcome Standard(FingerGesture gesture) => gesture switch
        {
            FingerGesture.Tap => new(Clicks: 1),
            FingerGesture.HoldRelease => new(RightClicks: 1),
            FingerGesture.HoldDrag => new(Selections: 1),
            FingerGesture.Slide => new(Scrolls: 1),
            _ => new()
        };
    }

    public interface IRemoteContractDriver
    {
        RemoteIdentity Identity { get; }
        bool NamesControllers { get; }
        bool ReportsStreamedDisplay { get; }
        string InjectorExecutableName { get; }

        RemoteObservation Idle();
        RemoteObservation Unreadable();
        RemoteObservation Connected(IReadOnlyList<string> controllers);
        RemoteObservation Streaming(uint displayId);
        RemoteObservation? Reaching(IReadOnlySet<uint> listed, IReadOnlySet<uint> online);
        IReadOnlyList<PointerEvent> TouchEvents(FingerGesture gesture);
        GestureOutcome Outcome(FingerGesture gesture) => GestureOutcome.Standard(gesture);
    }

    private sealed class UUContractDriver : IRemoteContractDriver
    {
        public RemoteIdentity Identity => UURemote.Identity;
        public bool NamesControllers => true;
        public bool ReportsStreamedDisplay => true;
        public string InjectorExecutableName => "GameViewerServer.exe";

        public RemoteObservation Idle() =>
            Signals(ControllerTable.Unrecognized, []);

        public RemoteObservation Unreadable() =>
            new UUSignals(false, ControllerTable.Unreadable, null).ToObservation();

        public RemoteObservation Connected(IReadOnlyList<string> controllers) =>
            Signals(ControllerTable.FromNames(controllers.ToArray()), [new CaptureStreamEvent.CaptureStarted(1)]);

        public RemoteObservation Streaming(uint displayId) =>
            Signals(ControllerTable.Unrecognized, [new CaptureStreamEvent.DisplayDescribed(displayId), new CaptureStreamEvent.CaptureStarted(1)]);

        public RemoteObservation? Reaching(IReadOnlySet<uint> listed, IReadOnlySet<uint> online) => null;

        public IReadOnlyList<PointerEvent> TouchEvents(FingerGesture gesture)
        {
            var p = new PointD(200, 400);
            var down = new PointerEvent(PointerEventKind.LeftDown, p, 10);
            IEnumerable<PointerEvent> Drags(double start) => Enumerable.Range(1, 6)
                .Select(i => new PointerEvent(PointerEventKind.LeftDrag, new PointD(200, 400 + i * 15), start + i * 0.016));

            return gesture switch
            {
                FingerGesture.Tap => [down, new PointerEvent(PointerEventKind.LeftUp, p, 10.08)],
                FingerGesture.HoldRelease => [down, new PointerEvent(PointerEventKind.LeftUp, p, 10.7)],
                FingerGesture.HoldDrag => [down, .. Drags(10.6), new PointerEvent(PointerEventKind.LeftUp, new PointD(200, 490), 10.8)],
                FingerGesture.Slide => [down, .. Drags(10), new PointerEvent(PointerEventKind.LeftUp, new PointD(200, 490), 10.1)],
                _ => []
            };
        }

        private static RemoteObservation Signals(ControllerTable table, IReadOnlyList<CaptureStreamEvent> events)
        {
            var start = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
            var streams = new CaptureStreams(CaptureAudio.SeparateStream);
            for (int i = 0; i < events.Count; i++)
                streams.Apply(new CaptureStreamRecord(start.AddSeconds(i * 0.1), events[i]));
            var now = start.AddSeconds(1);
            return new UUSignals(false, table, streams.IsActive(now)).ToObservation(streams.StreamingDisplay(now));
        }
    }

    private sealed class CrossDeskContractDriver : IRemoteContractDriver
    {
        public RemoteIdentity Identity => CrossDeskRemote.Identity;
        public bool NamesControllers => false;
        public bool ReportsStreamedDisplay => false;
        public string InjectorExecutableName => "CrossDesk.exe";

        public RemoteObservation Idle() =>
            CrossDeskRemote.Observation(running: true, sharing: false, unreachable: new HashSet<uint> { 400u });

        public RemoteObservation Unreadable() =>
            CrossDeskRemote.Observation(running: true, sharing: false, unreachable: new HashSet<uint> { 400u }, logReadable: false);

        public RemoteObservation Connected(IReadOnlyList<string> controllers) =>
            CrossDeskRemote.Observation(running: true, sharing: true);

        public RemoteObservation Streaming(uint displayId) => Connected([]);

        public RemoteObservation? Reaching(IReadOnlySet<uint> listed, IReadOnlySet<uint> online)
        {
            var slots = new CrossDeskSlots();
            slots.Take("[2026-11-23 18:52:52.680] [crossdesk] [info] Logger initialized");
            int idx = 0;
            foreach (uint id in listed.OrderBy(x => x))
            {
                slots.Take($"[2026-11-23 18:52:52.825] [crossdesk] [info] [x.cpp:426] DXGI: session display slot={idx} name='DISPLAY{id}' available=true bounds=({idx * 1920},0;1920,1080), selected={(idx == 0 ? "true" : "false")}");
                idx++;
            }
            var snugs = listed.Union(online)
                .Where(id => id >= 100)
                .Select(id => new SnugDisplayInfo(id, $@"\\.\DISPLAY{id}", new RectD(0, 0, 540, 950)))
                .ToArray();
            var onlineNames = online.Select(id => $"DISPLAY{id}").ToArray();
            return CrossDeskRemote.Observation(running: true, sharing: true, unreachable: slots.Unreachable(snugs, onlineNames));
        }

        public IReadOnlyList<PointerEvent> TouchEvents(FingerGesture gesture)
        {
            var p = new PointD(200, 400);
            PointerEvent[] touch = [new(PointerEventKind.Move, p, 10), new(PointerEventKind.LeftDown, p, 10.0005)];
            IEnumerable<PointD> Pts() => Enumerable.Range(1, 6).Select(i => new PointD(200, 400 + i * 15));

            return gesture switch
            {
                FingerGesture.Tap => [.. touch, new PointerEvent(PointerEventKind.LeftUp, p, 10.001)],
                FingerGesture.HoldRelease => [.. touch, new PointerEvent(PointerEventKind.LeftUp, p, 10.4)],
                FingerGesture.HoldDrag =>
                [
                    .. touch,
                    .. Pts().Select((pt, i) => new PointerEvent(PointerEventKind.LeftDrag, pt, 10.05 + i * 0.016)),
                    new PointerEvent(PointerEventKind.LeftUp, new PointD(200, 490), 10.3)
                ],
                FingerGesture.Slide =>
                [
                    new PointerEvent(PointerEventKind.Move, new PointD(100, 100), 9),
                    new PointerEvent(PointerEventKind.Move, p, 10),
                    .. Pts().Select((pt, i) => new PointerEvent(PointerEventKind.Move, pt, 10.016 + i * 0.016))
                ],
                _ => []
            };
        }
    }

    private sealed class AskLinkContractDriver : IRemoteContractDriver
    {
        public RemoteIdentity Identity => AskLinkRemote.Identity;
        public bool NamesControllers => false;
        public bool ReportsStreamedDisplay => true;
        public string InjectorExecutableName => "AskLink.exe";

        public RemoteObservation Idle() => Signals(false, []);

        public RemoteObservation Unreadable() =>
            new AskLinkSignals(false, CaptureSample.Unknown).ToObservation();

        public RemoteObservation Connected(IReadOnlyList<string> controllers) =>
            Signals(true, [new CaptureStreamEvent.DisplayDescribed(1), new CaptureStreamEvent.CaptureStarted(1)]);

        public RemoteObservation Streaming(uint displayId) =>
            Signals(false, [new CaptureStreamEvent.DisplayDescribed(displayId), new CaptureStreamEvent.CaptureStarted(1)]);

        public RemoteObservation? Reaching(IReadOnlySet<uint> listed, IReadOnlySet<uint> online) =>
            Signals(true, [.. listed.OrderBy(x => x).Select(id => (CaptureStreamEvent)new CaptureStreamEvent.DisplayDescribed(id)), new CaptureStreamEvent.CaptureStarted(1)], online, online.Min());

        public IReadOnlyList<PointerEvent> TouchEvents(FingerGesture gesture)
        {
            var p = new PointD(200, 400);
            var down = new PointerEvent(PointerEventKind.LeftDown, p, 10);
            return gesture switch
            {
                FingerGesture.Tap => [down, new PointerEvent(PointerEventKind.LeftUp, p, 10.02)],
                FingerGesture.HoldRelease or FingerGesture.Slide => [],
                FingerGesture.HoldDrag =>
                [
                    down,
                    .. Enumerable.Range(1, 6).Select(i => new PointerEvent(PointerEventKind.LeftDrag, new PointD(200, 400 + i * 15), 10.004 + i * 0.016)),
                    new PointerEvent(PointerEventKind.LeftUp, new PointD(200, 490), 10.12)
                ],
                _ => []
            };
        }

        public GestureOutcome Outcome(FingerGesture gesture) => gesture switch
        {
            FingerGesture.Tap => GestureOutcome.Standard(gesture),
            FingerGesture.HoldRelease or FingerGesture.Slide => new GestureOutcome(),
            FingerGesture.HoldDrag => new GestureOutcome(Scrolls: 1),
            _ => new GestureOutcome()
        };

        private static RemoteObservation Signals(
            bool overlay,
            IReadOnlyList<CaptureStreamEvent> events,
            IReadOnlySet<uint>? online = null,
            uint? main = null)
        {
            var start = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
            var streams = new CaptureStreams(AskLinkRemote.Capture.Audio);
            for (int i = 0; i < events.Count; i++)
                streams.Apply(new CaptureStreamRecord(start.AddSeconds(i * 0.1), events[i]));
            return new AskLinkSignals(overlay, streams.Sample(start.AddSeconds(1))).ToObservation(online, main);
        }
    }

    private sealed class RustDeskContractDriver : IRemoteContractDriver
    {
        public RemoteIdentity Identity => RustDeskRemote.Identity;
        public bool NamesControllers => false;
        public bool ReportsStreamedDisplay => true;
        public string InjectorExecutableName => "rustdesk.exe";

        public RemoteObservation Idle() => Observation([]);
        public RemoteObservation Unreadable() => Observation([StartedLine], readable: false);
        public RemoteObservation Connected(IReadOnlyList<string> controllers) => Observation([StartedLine]);

        public RemoteObservation Streaming(uint displayId) =>
            Observation(
            [
                StartedLine,
                $"[2026-12-03 19:07:23.700100 -08:00] DEBUG [src/server/video_service.rs:487] #displays=3, current=2, origin: (-1080, 0), width=2160, height=4680, cpus=15/15, name:{displayId}"
            ]);

        private const string StartedLine = "[2026-12-03 19:07:23.700000 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor2";

        private static RemoteObservation Observation(IEnumerable<string> log, bool readable = true)
        {
            var streams = new RustDeskStreams();
            foreach (string line in log)
                streams.Take(line);
            return RustDeskRemote.Observation(streams, readable);
        }

        public RemoteObservation? Reaching(IReadOnlySet<uint> listed, IReadOnlySet<uint> online) => null;

        public IReadOnlyList<PointerEvent> TouchEvents(FingerGesture gesture)
        {
            var finger = new PointD(200, 400);
            var stale = new PointD(480, 120);
            var moved = new PointerEvent(PointerEventKind.Move, finger, 10);
            return gesture switch
            {
                FingerGesture.Tap => [moved, new PointerEvent(PointerEventKind.LeftDown, stale, 10.001), new PointerEvent(PointerEventKind.LeftUp, stale, 10.002)],
                FingerGesture.HoldRelease or FingerGesture.HoldDrag =>
                    [moved, new PointerEvent(PointerEventKind.RightDown, stale, 10.6), new PointerEvent(PointerEventKind.RightUp, stale, 10.601), new PointerEvent(PointerEventKind.LeftUp, finger, 11)],
                FingerGesture.Slide =>
                [
                    moved,
                    new PointerEvent(PointerEventKind.LeftDown, stale, 10.001),
                    new PointerEvent(PointerEventKind.Move, new PointD(200, 430), 10.05),
                    new PointerEvent(PointerEventKind.LeftDrag, new PointD(200, 490), 10.3),
                    new PointerEvent(PointerEventKind.LeftUp, new PointD(200, 490), 10.4)
                ],
                _ => []
            };
        }

        public GestureOutcome Outcome(FingerGesture gesture) =>
            gesture == FingerGesture.HoldDrag ? new GestureOutcome(RightClicks: 1) : GestureOutcome.Standard(gesture);
    }

    private sealed class ToDeskContractDriver : IRemoteContractDriver
    {
        public RemoteIdentity Identity => ToDeskRemote.Identity;
        public bool NamesControllers => false;
        public bool ReportsStreamedDisplay => true;
        public string InjectorExecutableName => "ToDesk.exe";

        public RemoteObservation Idle() => Signals(session: false, []);

        public RemoteObservation Unreadable() =>
            new ToDeskSignals(false, CaptureSample.Unknown).ToObservation();

        public RemoteObservation Connected(IReadOnlyList<string> controllers) =>
            Signals(session: true, [new CaptureStreamEvent.DisplayDescribed(1), new CaptureStreamEvent.CaptureStarted(1)]);

        public RemoteObservation Streaming(uint displayId) =>
            Signals(session: true, [new CaptureStreamEvent.DisplayDescribed(displayId), new CaptureStreamEvent.CaptureStarted(1)]);

        public RemoteObservation? Reaching(IReadOnlySet<uint> listed, IReadOnlySet<uint> online) => null;

        public IReadOnlyList<PointerEvent> TouchEvents(FingerGesture gesture)
        {
            var p = new PointD(200, 400);
            switch (gesture)
            {
                case FingerGesture.Tap:
                    return [new PointerEvent(PointerEventKind.LeftDown, p, 10), new PointerEvent(PointerEventKind.LeftUp, p, 10.03)];
                case FingerGesture.HoldRelease:
                case FingerGesture.Slide:
                    return [];
                case FingerGesture.HoldDrag:
                    var drags = Enumerable.Range(1, 12)
                        .Select(i => new PointerEvent(PointerEventKind.LeftDrag, new PointD(200, 400 - i * 12), 10 + i * 0.03));
                    var end = new PointD(200, 256);
                    return
                    [
                        new PointerEvent(PointerEventKind.LeftDown, p, 10),
                        .. drags,
                        new PointerEvent(PointerEventKind.LeftUp, end, 10.4),
                        new PointerEvent(PointerEventKind.Move, end, 10.403)
                    ];
                default:
                    return [];
            }
        }

        public GestureOutcome Outcome(FingerGesture gesture) => gesture switch
        {
            FingerGesture.Tap => GestureOutcome.Standard(gesture),
            FingerGesture.HoldRelease or FingerGesture.Slide => new GestureOutcome(),
            FingerGesture.HoldDrag => new GestureOutcome(Scrolls: 1),
            _ => new GestureOutcome()
        };

        private static RemoteObservation Signals(bool session, IReadOnlyList<CaptureStreamEvent> events)
        {
            var start = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
            var streams = new CaptureStreams(ToDeskRemote.Capture.Audio);
            for (int i = 0; i < events.Count; i++)
                streams.Apply(new CaptureStreamRecord(start.AddSeconds(i * 0.1), events[i]));
            return new ToDeskSignals(session, streams.Sample(start.AddSeconds(1))).ToObservation();
        }
    }

    private static readonly IRemoteContractDriver[] Drivers =
    [
        new UUContractDriver(),
        new CrossDeskContractDriver(),
        new AskLinkContractDriver(),
        new RustDeskContractDriver(),
        new ToDeskContractDriver()
    ];

    public static IEnumerable<object[]> AllDrivers() => Drivers.Select(d => new object[] { d });

    public static IEnumerable<object[]> DriverGestures() =>
        from d in Drivers
        from g in Enum.GetValues<FingerGesture>()
        select new object[] { d, g };

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void Absence_IdleAndUnreadableAreNeverPresent(IRemoteContractDriver driver)
    {
        foreach (var obs in new[] { driver.Idle(), driver.Unreadable() })
        {
            Assert.False(obs.Present);
            Assert.Empty(obs.Controllers);
            Assert.Null(obs.StreamedDisplay);
        }
    }

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void StandardSequence_FollowsUnifiedSessionTransitions(IRemoteContractDriver driver)
    {
        IReadOnlyList<string> Names(params string[] n) => driver.NamesControllers ? n : Array.Empty<string>();
        var baseTime = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        (double Sec, RemoteObservation Obs, SessionTransition[] Expected)[] script =
        [
            (0.0, driver.Idle(), []),
            (0.5, driver.Connected(["iPhone"]), [new SessionTransition.Began(Names("iPhone"))]),
            (1.0, driver.Connected(["iPad"]), driver.NamesControllers ? [new SessionTransition.ControllersChanged(["iPad"])] : []),
            (1.5, driver.Idle(), []),
            (2.6, driver.Idle(), [new SessionTransition.Interrupted()]),
            (5.0, driver.Connected(["iPad"]), [new SessionTransition.Resumed(Names("iPad"))]),
            (5.5, driver.Unreadable(), []),
            (6.6, driver.Unreadable(), [new SessionTransition.Interrupted()]),
            (21.7, driver.Idle(), [new SessionTransition.Ended()])
        ];

        var session = new RemoteSession();
        foreach (var (sec, obs, expected) in script)
        {
            var got = session.Update([new RemoteReading(driver.Identity, obs, baseTime.AddSeconds(sec))], baseTime.AddSeconds(sec));
            Assert.Equal(expected.Length, got.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                switch (expected[i])
                {
                    case SessionTransition.Began b:
                        Assert.Equal(b.Controllers, Assert.IsType<SessionTransition.Began>(got[i]).Controllers);
                        break;
                    case SessionTransition.Resumed r:
                        Assert.Equal(r.Controllers, Assert.IsType<SessionTransition.Resumed>(got[i]).Controllers);
                        break;
                    case SessionTransition.ControllersChanged c:
                        Assert.Equal(c.Controllers, Assert.IsType<SessionTransition.ControllersChanged>(got[i]).Controllers);
                        break;
                    case SessionTransition.Interrupted:
                        Assert.IsType<SessionTransition.Interrupted>(got[i]);
                        break;
                    case SessionTransition.Ended:
                        Assert.IsType<SessionTransition.Ended>(got[i]);
                        break;
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void StreamedDisplay_MatchesDriverCapability(IRemoteContractDriver driver)
    {
        var obs = driver.Streaming(79u);
        Assert.True(obs.Present);
        Assert.Equal(driver.ReportsStreamedDisplay ? 79u : (uint?)null, obs.StreamedDisplay);
        if (!driver.ReportsStreamedDisplay)
            Assert.Null(driver.Connected(["iPhone"]).StreamedDisplay);
    }

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void UnreachableDisplays_FollowScreenDiscoveryContract(IRemoteContractDriver driver)
    {
        var listed = new HashSet<uint> { 1u, 367u };
        var onlineMore = new HashSet<uint> { 1u, 367u, 400u };
        var later = driver.Reaching(listed, onlineMore);
        var same = driver.Reaching(listed, listed);

        Assert.Equal(driver.Identity.ScreenDiscovery != ScreenDiscovery.Anytime, later is not null);
        if (later is not null && same is not null)
        {
            var readingLater = new RemoteReading(driver.Identity, later, DateTimeOffset.UtcNow);
            var readingSame = new RemoteReading(driver.Identity, same, DateTimeOffset.UtcNow);
            Assert.Equal(new HashSet<uint> { 400u }, readingLater.Unseen(new HashSet<uint> { 367u, 400u }).ToHashSet());
            Assert.Empty(readingSame.Unseen(listed));
        }

        if (driver.Identity.ScreenDiscovery == ScreenDiscovery.Anytime)
        {
            foreach (var obs in new[] { driver.Idle(), driver.Unreadable(), driver.Connected(["iPhone"]), driver.Streaming(79u) })
                Assert.Null(obs.UnreachableDisplays);
        }
        else if (driver.Identity.ScreenDiscovery == ScreenDiscovery.PerConnection)
        {
            Assert.Null(driver.Idle().UnreachableDisplays);
            Assert.Null(driver.Unreadable().UnreachableDisplays);
        }
    }

    [Theory]
    [MemberData(nameof(DriverGestures))]
    public void Gestures_ProduceValidGrammarAndDeclaredOutcome(IRemoteContractDriver driver, FingerGesture gesture)
    {
        var events = driver.TouchEvents(gesture);
        var normalizer = driver.Identity.CreateNormalizer();
        var grammar = new TouchGrammar();
        var problems = new List<string>();

        void Check(IEnumerable<TouchInput> batch, bool synthesized)
        {
            foreach (var input in batch)
            {
                if (grammar.Check(input, synthesized) is { } err)
                    problems.Add(err);
            }
        }

        foreach (var ev in events)
        {
            while (normalizer.Deadline is { } due && due <= ev.Time)
                Check(normalizer.Tick(due), synthesized: true);
            var n = normalizer.Normalize(ev);
            Check(n.Before, synthesized: true);
            if (n.Current is { } curr)
                Check([curr], synthesized: false);
        }
        while (normalizer.Deadline is { } tailDue)
            Check(normalizer.Tick(tailDue), synthesized: true);

        Assert.Empty(problems);

        var phone = new TouchRegion(new RectD(0, 0, 540, 950), 1.0);
        var pipeline = new TouchPipeline([() => driver.Identity.CreateNormalizer()]);
        var commands = new List<(TouchCommand Cmd, PointerEventKind? Kind)>();

        void Collect(TouchStep step, PointerEventKind? kind)
        {
            foreach (var action in step.Actions)
            {
                if (action is TouchAction.Perform p)
                    commands.Add((p.Command, kind));
            }
        }

        foreach (var ev in events)
        {
            while (pipeline.Deadline is { } due && due <= ev.Time)
                Collect(pipeline.Tick(due, [phone]), null);
            Collect(pipeline.Take(ev, 0, [phone]), ev.Kind);
        }
        while (pipeline.Deadline is { } tailDue)
            Collect(pipeline.Tick(tailDue, [phone]), null);

        var replays = commands.Where(c => c.Cmd is TouchCommand.ReplayCurrent).ToArray();
        int clicks = replays.Count(c => c.Kind == PointerEventKind.LeftUp);
        int selections = replays.Length - clicks;
        int rightClicks = commands.Count(c => c.Cmd is TouchCommand.RightClick);
        int scrolls = commands.Count(c => c.Cmd is TouchCommand.Scroll { Step.Phase: ScrollPhase.Began });
        var outcome = new GestureOutcome(clicks, rightClicks, selections, scrolls);

        Assert.Equal(driver.Outcome(gesture), outcome);
    }

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void ExcludedFromLibrary_AndHasNonEmptyEvidenceAndUniqueIdentities(IRemoteContractDriver driver)
    {
        try
        {
            WindowService.ResetExcludedProcessesToDefaults();
            Assert.True(WindowService.IsExcludedApp(driver.InjectorExecutableName));
        }
        finally
        {
            WindowService.ResetExcludedProcessesToDefaults();
        }

        foreach (var obs in new[] { driver.Idle(), driver.Unreadable(), driver.Connected(["iPhone"]), driver.Streaming(79u) })
            Assert.False(string.IsNullOrWhiteSpace(obs.Evidence));
    }

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void Viewport_LeavesUsableScreen(IRemoteContractDriver driver)
    {
        (DeviceKind Kind, ScreenOrientation Orientation, double Width, double Height)[] held =
        [
            (DeviceKind.Phone, ScreenOrientation.Portrait, 400, 870),
            (DeviceKind.Phone, ScreenOrientation.Landscape, 870, 400),
            (DeviceKind.Tablet, ScreenOrientation.Portrait, 820, 1180),
            (DeviceKind.Tablet, ScreenOrientation.Landscape, 1180, 820)
        ];

        foreach (var (kind, orientation, w, h) in held)
        {
            var insets = driver.Identity.Viewport.Insets(kind, orientation);
            Assert.True(insets.Horizontal >= 0 && insets.Vertical >= 0, $"{driver.Identity.LogName} {kind} {orientation}");
            Assert.True(
                w - insets.Horizontal > w / 2.0 && h - insets.Vertical > h / 2.0,
                $"{driver.Identity.LogName} {kind} {orientation}");
        }
    }

    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void CatalogFits_ProduceValidHiDpiSteps(IRemoteContractDriver driver)
    {
        var catalog = PhoneCatalog.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Assets", "device-models.json"));
        foreach (var model in catalog.Models.Where(m => m.Kind.IsTouch()))
        {
            foreach (var orientation in Enum.GetValues<ScreenOrientation>())
            {
                var fit = ScreenFit.FromDevice(model.Screen, model.Kind, orientation, driver.Identity.Viewport);
                var cap = orientation == ScreenOrientation.Portrait ? ScreenFit.MaxPixels : ScreenFit.LandscapeMaxPixels;
                Assert.NotEmpty(fit.Widths);
                foreach (int width in fit.Widths)
                {
                    var size = fit.Size(width);
                    string label = $"{driver.Identity.LogName} {model.Id} {orientation} {width}";
                    Assert.True(Math.Max(size.Width, size.Height) >= 800 && Math.Min(size.Width, size.Height) >= 525, label);
                    Assert.True(size.Width * 2 <= cap.Width && size.Height * 2 <= cap.Height, label);
                }
                int first = fit.RegistrationOrder[0];
                Assert.True(
                    fit.Size(first).Height * 2 >= cap.Height / 3.0,
                    $"{driver.Identity.LogName} {model.Id} {orientation}");
            }
        }
    }

    [Fact]
    public void Identities_AreUniqueNonEmptyAndSpaceFree()
    {
        var names = Drivers.Select(d => d.Identity.LogName.ToLowerInvariant()).ToArray();
        Assert.Equal(names.Length, names.Distinct().Count());
        foreach (var driver in Drivers)
        {
            Assert.False(string.IsNullOrWhiteSpace(driver.Identity.LogName));
            Assert.DoesNotContain(" ", driver.Identity.LogName);
            Assert.False(string.IsNullOrWhiteSpace(driver.Identity.DisplayName));
        }
    }
}
