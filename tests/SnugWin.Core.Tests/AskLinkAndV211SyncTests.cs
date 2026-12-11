using System;
using System.Collections.Generic;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.AskLink;
using SnugWin.Core.Remotes.CrossDesk;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Remotes.ToDesk;
using SnugWin.Core.Session;
using SnugWin.Windows.Display;
using SnugWin.Windows.Sensing;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class AskLinkAndV211SyncTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void CaptureStreams_HandlesWithPictureAndSeparateStreamAndRunListing()
    {
        // NoSeparateStream (AskLink): sound output on the same stream still counts as picture
        var askStreams = new CaptureStreams(CaptureAudio.NoSeparateStream);
        askStreams.Apply(new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(1)));
        askStreams.Apply(new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(5)));
        askStreams.Apply(new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(59)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddMilliseconds(50), new CaptureStreamEvent.SoundAdded(0xAA)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddMilliseconds(60), new CaptureStreamEvent.CaptureStarted(0xAA)));

        var sample1 = askStreams.Sample(T0.AddSeconds(1));
        Assert.True(sample1.Active);
        Assert.Equal(59u, sample1.Display);
        Assert.Equal(new uint[] { 1u, 5u, 59u }, new SortedSet<uint>(sample1.Listed!));

        // Switch within RestartGrace (0.4s): preserves run-start listing, updates streamed display
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(5), new CaptureStreamEvent.CaptureStopped(0xAA)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(5.4), new CaptureStreamEvent.DisplayDescribed(1)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(5.4), new CaptureStreamEvent.DisplayDescribed(5)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(5.4), new CaptureStreamEvent.DisplayDescribed(59)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(5.4), new CaptureStreamEvent.DisplayDescribed(60)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(5.5), new CaptureStreamEvent.CaptureStarted(0xBB)));

        var sample2 = askStreams.Sample(T0.AddSeconds(6));
        Assert.True(sample2.Active);
        Assert.Equal(60u, sample2.Display);
        // ListedAtStart stays at [1, 5, 59] until a genuine >3s gap starts a new run
        Assert.Equal(new uint[] { 1u, 5u, 59u }, new SortedSet<uint>(sample2.Listed!));

        // Stop > RestartGrace (3.3s) then reconnect -> new run updates ListedAtStart
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(10), new CaptureStreamEvent.CaptureStopped(0xBB)));
        Assert.False(askStreams.IsActive(T0.AddSeconds(13.5)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(13.6), new CaptureStreamEvent.DisplayDescribed(1)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(13.6), new CaptureStreamEvent.DisplayDescribed(60)));
        askStreams.Apply(new CaptureStreamRecord(T0.AddSeconds(13.7), new CaptureStreamEvent.CaptureStarted(0xCC)));
        Assert.Equal(new uint[] { 1u, 60u }, new SortedSet<uint>(askStreams.ListedAtStart(T0.AddSeconds(14))!));

        // SeparateStream (UU): audio-only stream on main display is excluded from StreamingDisplay
        var uuStreams = new CaptureStreams(CaptureAudio.SeparateStream);
        uuStreams.Apply(new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(59)));
        uuStreams.Apply(new CaptureStreamRecord(T0.AddMilliseconds(10), new CaptureStreamEvent.CaptureStarted(0x10)));
        uuStreams.Apply(new CaptureStreamRecord(T0.AddMilliseconds(20), new CaptureStreamEvent.DisplayDescribed(1)));
        uuStreams.Apply(new CaptureStreamRecord(T0.AddMilliseconds(25), new CaptureStreamEvent.SoundAdded(0x20)));
        uuStreams.Apply(new CaptureStreamRecord(T0.AddMilliseconds(30), new CaptureStreamEvent.CaptureStarted(0x20)));
        Assert.Equal(59u, uuStreams.StreamingDisplay(T0.AddSeconds(1)));
    }

    [Fact]
    public void CaptureStreams_MidRunJoinAndResumed_HandleProcessFilteringAndEmptyListing()
    {
        // Mid-run join: stop arrives for a stream opened before the history window -> follow-up start within grace
        // must NOT fabricate ListedAtStart from mid-run switch enumeration.
        var mid = new CaptureStreams(CaptureAudio.NoSeparateStream);
        mid.Apply(new CaptureStreamRecord(T0, new CaptureStreamEvent.CaptureStopped(0x99)));
        mid.Apply(new CaptureStreamRecord(T0.AddSeconds(0.5), new CaptureStreamEvent.DisplayDescribed(59)));
        mid.Apply(new CaptureStreamRecord(T0.AddSeconds(0.6), new CaptureStreamEvent.CaptureStarted(0xAA)));
        var sample = mid.Sample(T0.AddSeconds(1));
        Assert.True(sample.Active);
        Assert.Equal(59u, sample.Display);
        Assert.Null(sample.Listed);

        // Resumed filters history by current PID and applies only strictly newer live events
        var history = new[]
        {
            new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(10), ProcessId: 111),
            new CaptureStreamRecord(T0.AddSeconds(1), new CaptureStreamEvent.CaptureStarted(0x1), ProcessId: 111),
            new CaptureStreamRecord(T0.AddSeconds(2), new CaptureStreamEvent.DisplayDescribed(20), ProcessId: 222),
            new CaptureStreamRecord(T0.AddSeconds(3), new CaptureStreamEvent.CaptureStarted(0x2), ProcessId: 222)
        };
        var live = new[]
        {
            new CaptureStreamRecord(T0.AddSeconds(3), new CaptureStreamEvent.CaptureStopped(0x2), ProcessId: 222), // duplicate timestamp ignored
            new CaptureStreamRecord(T0.AddSeconds(4), new CaptureStreamEvent.DisplayDescribed(30), ProcessId: 222),
            new CaptureStreamRecord(T0.AddSeconds(4.1), new CaptureStreamEvent.CaptureStarted(0x3), ProcessId: 222)
        };
        var resumed = CaptureStreams.Resumed(history, live, processId: 222, CaptureAudio.NoSeparateStream);
        Assert.Equal(30u, resumed.StreamingDisplay(T0.AddSeconds(5)));

        // When processId is null, history is ignored
        var none = CaptureStreams.Resumed(history, Array.Empty<CaptureStreamRecord>(), processId: null, CaptureAudio.NoSeparateStream);
        Assert.False(none.IsActive(T0.AddSeconds(5)));
    }

    [Fact]
    public void CaptureStreams_HasUnstoppedStream_TracksStoppedAndReleasedStreams()
    {
        var streams = new CaptureStreams(CaptureAudio.NoSeparateStream);
        Assert.False(streams.HasUnstoppedStream);

        streams.Apply(new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(1)));
        streams.Apply(new CaptureStreamRecord(T0.AddSeconds(0.1), new CaptureStreamEvent.CaptureStarted(0x1)));
        Assert.True(streams.HasUnstoppedStream);

        streams.Apply(new CaptureStreamRecord(T0.AddSeconds(5), new CaptureStreamEvent.CaptureStopped(0x1)));
        Assert.False(streams.HasUnstoppedStream);

        streams.Apply(new CaptureStreamRecord(T0.AddSeconds(6), new CaptureStreamEvent.CaptureStarted(0x2)));
        Assert.True(streams.HasUnstoppedStream);
        streams.Apply(new CaptureStreamRecord(T0.AddSeconds(9), new CaptureStreamEvent.Released(0x2)));
        Assert.False(streams.HasUnstoppedStream);
    }

    [Fact]
    public void CaptureCheck_EvaluateFrameworkAndCapture_AdaptMessageByRole()
    {
        var fakeRemote = new RemoteIdentity("甲", "甲", ["fake.exe"]);
        var presence = new CaptureCheckRole.Presence("浮窗");
        var displayOnly = new CaptureCheckRole.StreamedDisplayOnly();

        var failPresence = CaptureCheck.EvaluateFramework(Array.Empty<string>(), fakeRemote, presence);
        Assert.Equal(RemoteCheckStatus.Fail, failPresence.Status);
        Assert.Contains("连接检测只剩浮窗", failPresence.Detail);

        var failDisplayOnly = CaptureCheck.EvaluateFramework(Array.Empty<string>(), fakeRemote, displayOnly);
        Assert.Equal(RemoteCheckStatus.Fail, failDisplayOnly.Status);
        Assert.Contains("认不出推的屏", failDisplayOnly.Detail);
        Assert.DoesNotContain("连接检测只剩", failDisplayOnly.Detail);

        var okFramework = CaptureCheck.EvaluateFramework(["Contents/MacOS/Recorder"], fakeRemote, displayOnly);
        Assert.Equal(RemoteCheckStatus.Ok, okFramework.Status);
        Assert.Equal("ScreenCaptureKit：Contents/MacOS/Recorder", okFramework.Detail);

        string[] snugLog =
        [
            $"[{T0.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}] [info] 检测到 甲 连入（overlay=否 capture=是 距上次在场 0.00s）",
            $"[{T0.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}] [info] 会话：开始（控制端 读不到名字）"
        ];
        var scope = new CaptureCheckScope(
            fakeRemote,
            new CaptureSource("Recorder", CaptureAudio.NoSeparateStream),
            process: null,
            capture: Array.Empty<CaptureStreamRecord>(),
            snugLog,
            T0.AddHours(-1),
            hours: 4,
            Array.Empty<uint>());

        var displayOnlyMissing = CaptureCheck.EvaluateCapture(scope, displayOnly);
        Assert.Equal(RemoteCheckStatus.Fail, displayOnlyMissing[0].Status);
        Assert.Contains("认不出推的屏", displayOnlyMissing[0].Detail);
        Assert.DoesNotContain("连接检测只剩", displayOnlyMissing[0].Detail);
    }

    [Fact]
    public void CaptureCheck_RoundTripsBothUUAndAskLinkSignalSnapshots_AndEvaluatesLogs()
    {
        var uuSig = new UUSignals(OverlayVisible: true, ControllerTable.FromNames("iPhone 17"), CaptureActive: true);
        Assert.Equal(new CaptureSignals(true, true), CaptureCheck.ParseSignals(uuSig.ToString()));

        var uuUnknown = new UUSignals(OverlayVisible: false, ControllerTable.Unrecognized, CaptureActive: null);
        Assert.Equal(new CaptureSignals(false, null), CaptureCheck.ParseSignals(uuUnknown.ToString()));

        var askSig = new AskLinkSignals(
            OverlayVisible: false,
            new CaptureSample(Active: true, Display: 59, Listed: new HashSet<uint> { 1u, 59u }));
        Assert.Equal(new CaptureSignals(false, true), CaptureCheck.ParseSignals(askSig.ToString()));

        var askUnknown = new AskLinkSignals(OverlayVisible: true, CaptureSample.Unknown);
        Assert.Equal(new CaptureSignals(true, null), CaptureCheck.ParseSignals(askUnknown.ToString()));

        Assert.Null(CaptureCheck.ParseSignals("unrecognized text"));

        var logLines = new[]
        {
            "[12:00:00] [Info] 检测到 AskLink 连入（overlay=否 capture=是 连上时列出=#1、#59 距上次在场 0.00s）",
            "[12:00:00] [Info] 会话：开始（控制端 读不到名字）",
            "[12:00:02] [Info] 虚拟屏「Snug 手机屏」#59 已就绪（540 宽）",
            "[12:00:10] [Info] 会话：结束"
        };
        var records = new[]
        {
            new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(1), ProcessId: 500),
            new CaptureStreamRecord(T0, new CaptureStreamEvent.DisplayDescribed(59), ProcessId: 500),
            new CaptureStreamRecord(T0, new CaptureStreamEvent.SoundAdded(0x1), ProcessId: 500),
            new CaptureStreamRecord(T0, new CaptureStreamEvent.CaptureStarted(0x1), ProcessId: 500),
            new CaptureStreamRecord(T0.AddSeconds(10), new CaptureStreamEvent.CaptureStopped(0x1), ProcessId: 500)
        };

        var items = AskLinkCheck.Evaluate(new AskLinkCheckFacts(
            Hours: 4,
            Since: T0.AddHours(-1),
            Version: AskLinkRemote.VerifiedVersion,
            Process: new CaptureProcessInfo(500, T0.AddMinutes(-5)),
            Executables: [@"C:\Program Files\AskLink\AskLink.exe"],
            Capture: records,
            SnugLog: logLines,
            OnlineSnugDisplays: new HashSet<uint> { 59u }));

        Assert.All(items, item => Assert.Equal(RemoteCheckStatus.Ok, item.Status));
        Assert.Equal(5, items.Count);

        var notInstalled = AskLinkCheck.Evaluate(new AskLinkCheckFacts(
            4, T0.AddHours(-1), null, null, Array.Empty<string>(), null, Array.Empty<string>(), new HashSet<uint>()));
        Assert.Single(notInstalled);
        Assert.Equal(RemoteCheckStatus.Fail, notInstalled[0].Status);
    }

    [Fact]
    public void AskLinkSignals_PresenceAndCountBasedUnreachable_FollowPerConnectionContract()
    {
        var unknownIdle = new AskLinkSignals(false, CaptureSample.Unknown);
        Assert.False(unknownIdle.IsPresent);
        Assert.Null(unknownIdle.Unreachable(new HashSet<uint> { 1u, 2u }, main: 1u));

        // Connected with 2 listed screens at connect time; main=1, online=[1, 5, 59] -> #59 is outside count=2 -> unreachable
        var sig = new AskLinkSignals(
            OverlayVisible: true,
            new CaptureSample(Active: true, Display: 1u, Listed: new HashSet<uint> { 1u, 10u }));
        Assert.True(sig.IsPresent);
        Assert.Equal(
            new HashSet<uint> { 59u },
            sig.Unreachable(new HashSet<uint> { 1u, 5u, 59u }, main: 1u));

        // Even if #10 retired and #59 was created, total count is 2 -> #59 takes slot 2 -> reachable!
        Assert.Empty(sig.Unreachable(new HashSet<uint> { 1u, 59u }, main: 1u)!);

        // Currently streamed display is always reachable even if sorted after listed.Count
        var streaming59 = sig with { Capture = sig.Capture with { Display = 59u } };
        Assert.Empty(streaming59.Unreachable(new HashSet<uint> { 1u, 5u, 59u }, main: 1u)!);
    }

    [Fact]
    public void AskLinkHost_IsOverlayCandidate_FiltersCompactTopmostFloatingWindowsOnly()
    {
        // Normal floating bar & shrunken ball
        Assert.True(AskLinkHost.IsOverlayCandidate(new("Qt652QWindowTool", "连连控", 270, 108, Visible: true, Minimized: false, Topmost: true, Cloaked: false)));
        Assert.True(AskLinkHost.IsOverlayCandidate(new("Qt652QWindowTool", "", 36, 36, Visible: true, Minimized: false, Topmost: true, Cloaked: false)));
        Assert.True(AskLinkHost.IsOverlayCandidate(new("AskLinkOverlay", "", 540, 216, Visible: true, Minimized: false, Topmost: true, Cloaked: false)));

        // Main window (not topmost, large) -> rejected
        Assert.False(AskLinkHost.IsOverlayCandidate(new("Qt652QWindowIcon", "连连控", 1100, 720, Visible: true, Minimized: false, Topmost: false, Cloaked: false)));
        // Topmost oversized window -> rejected
        Assert.False(AskLinkHost.IsOverlayCandidate(new("AskLinkViewer", "Remote", 1280, 720, Visible: true, Minimized: false, Topmost: true, Cloaked: false)));
        // Hidden / minimized / cloaked -> rejected
        Assert.False(AskLinkHost.IsOverlayCandidate(new("AskLinkOverlay", "", 270, 108, Visible: false, Minimized: false, Topmost: true, Cloaked: false)));
        Assert.False(AskLinkHost.IsOverlayCandidate(new("AskLinkOverlay", "", 270, 108, Visible: true, Minimized: true, Topmost: true, Cloaked: false)));
        Assert.False(AskLinkHost.IsOverlayCandidate(new("AskLinkOverlay", "", 270, 108, Visible: true, Minimized: false, Topmost: true, Cloaked: true)));
        // Menus & tooltips -> rejected
        Assert.False(AskLinkHost.IsOverlayCandidate(new("#32768", "", 180, 220, Visible: true, Minimized: false, Topmost: true, Cloaked: false)));
        Assert.False(AskLinkHost.IsOverlayCandidate(new("tooltips_class32", "tip", 120, 32, Visible: true, Minimized: false, Topmost: true, Cloaked: false)));
    }

    [Fact]
    public void AskLinkRemoteAdapter_TracksOverlayAndPerConnectionDisplayVisibility()
    {
        bool overlay = false;
        int[] pids = [4200];
        var monitors = new List<MonitorSnapshot>
        {
            MakeMonitor(1u, isPrimary: true)
        };
        var adapter = new AskLinkRemoteAdapter(
            findPids: () => pids,
            isOverlayVisible: _ => overlay,
            isInstalled: () => true,
            activeMonitors: () => monitors);

        // Idle
        var r0 = adapter.Sample(T0, wasConnected: false, Array.Empty<SnugDisplayInfo>());
        Assert.False(r0.Observation.Present);
        Assert.Null(r0.Observation.UnreachableDisplays);

        // Connect #1: only physical monitor #1 is online at connect time
        overlay = true;
        var r1 = adapter.Sample(T0.AddSeconds(1), wasConnected: false, Array.Empty<SnugDisplayInfo>());
        Assert.True(r1.Observation.Present);
        Assert.Empty(r1.Observation.UnreachableDisplays!);

        // Snug creates virtual screen #58 after AskLink connected -> #58 is unreachable
        monitors.Add(MakeMonitor(58u, isPrimary: false));
        var snug58 = new SnugDisplayInfo(58u, @"\\.\DISPLAY2", new RectD(1920, 0, 540, 950), OnlineAt: T0.AddSeconds(2));
        var r2 = adapter.Sample(T0.AddSeconds(3), wasConnected: true, [snug58]);
        Assert.True(r2.Observation.Present);
        Assert.Equal([58u], r2.Observation.UnreachableDisplays);

        // Disconnect (within 15s reconnect window, screen #58 remains online)
        overlay = false;
        var r3 = adapter.Sample(T0.AddSeconds(5), wasConnected: true, [snug58]);
        Assert.False(r3.Observation.Present);
        Assert.Null(r3.Observation.UnreachableDisplays);

        // Reconnect: AskLink re-lists monitors [1, 58] -> #58 is now reachable!
        overlay = true;
        var r4 = adapter.Sample(T0.AddSeconds(8), wasConnected: false, [snug58]);
        Assert.True(r4.Observation.Present);
        Assert.Empty(r4.Observation.UnreachableDisplays!);
    }

    [Fact]
    public void ReadyNotice_BuildsDetailWhyManyScreensAndConfirmCopy()
    {
        RemoteIdentity[] all = [UURemote.Identity, CrossDeskRemote.Identity, AskLinkRemote.Identity];

        Assert.Equal("CrossDesk、连连控 需开启；UU远程 无需", ReadyNotice.Detail(all));

        var why = ReadyNotice.Why(all);
        Assert.Equal("谁需要提前准备", why.Title);
        Assert.Equal(2, why.Reasons.Count);
        Assert.Equal("CrossDesk、连连控", why.Reasons[0].Title);
        Assert.Equal(HelpReasonIcon.Link, why.Reasons[0].Icon);
        Assert.Equal("UU远程", why.Reasons[1].Title);
        Assert.Equal(HelpReasonIcon.Check, why.Reasons[1].Icon);
        Assert.Equal("开启后屏幕常驻，无人远程时也在线", why.Footnote);

        Assert.Equal("可以开几块屏", ReadyNotice.ManyScreens.Title);
        Assert.Equal(2, ReadyNotice.ManyScreens.Reasons.Count);

        Assert.Equal(
            "已开启的屏幕常驻，无人远程时也在线。CrossDesk、连连控 下次连接生效。",
            ReadyNotice.Confirm(["CrossDesk", "连连控"]));
        Assert.Equal(
            "已开启的屏幕常驻，无人远程时也在线。",
            ReadyNotice.Confirm([]));

        RemoteIdentity[] allWithRustDesk = [UURemote.Identity, CrossDeskRemote.Identity, AskLinkRemote.Identity, RustDeskRemote.Identity, ToDeskRemote.Identity];
        Assert.Equal("CrossDesk、连连控 需开启；UU远程、RustDesk、ToDesk 无需", ReadyNotice.Detail(allWithRustDesk));
        Assert.Equal("UU远程、RustDesk、ToDesk", ReadyNotice.Why(allWithRustDesk).Reasons[1].Title);
    }

    private static MonitorSnapshot MakeMonitor(uint id, bool isPrimary) =>
        new(
            StableId: id,
            DeviceName: $@"\\.\DISPLAY{id}",
            FriendlyName: $"Display {id}",
            DeviceString: "Display",
            Bounds: new RectD(0, 0, 1920, 1080),
            WorkArea: new RectD(0, 0, 1920, 1040),
            IsPrimary: isPrimary,
            Mode: new DisplayModeInfo(1920, 1080, 60, 100),
            AdapterId: new AdapterLuid(1, 0),
            SourceId: id);
}
