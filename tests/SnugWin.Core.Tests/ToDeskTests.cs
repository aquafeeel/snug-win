using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.ToDesk;
using SnugWin.Core.Touch;
using SnugWin.Windows.Native;
using SnugWin.Windows.Sensing;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class ToDeskTests
{
    private static readonly CaptureSample Streaming = new(Active: true, Display: 34u, Listed: new HashSet<uint> { 1u, 5u, 34u });
    private static readonly CaptureSample Stopped = new(Active: false, Display: null, Listed: null);

    private static readonly DateTimeOffset RemoteStart =
        new(2026, 12, 9, 18, 45, 49, 500, TimeSpan.FromHours(-8));

    private static string SnugLine(DateTimeOffset date, string message) =>
        $"[{date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}] [info] {message}";

    private static IReadOnlyList<string> MakeSnugLog(DateTimeOffset[]? sessions = null, uint[]? displays = null)
    {
        var sess = sessions ?? [RemoteStart];
        var disp = displays ?? [34u, 35u, 36u];
        var lines = new List<string>();
        foreach (var _ in sess)
            lines.Add(SnugLine(RemoteStart, "检测到 ToDesk 连入（session=是 capture=是 距上次在场 0.00s）"));
        foreach (var s in sess)
            lines.Add(SnugLine(s, "会话：开始（控制端 读不到名字）"));
        foreach (uint d in disp)
            lines.Add(SnugLine(RemoteStart, $"「Snug 手机屏」#{d} 已建好（540 宽）"));
        return lines;
    }

    private static IReadOnlyList<CaptureStreamRecord> MakeCapture1845() =>
    [
        new(RemoteStart.AddMilliseconds(-90), new CaptureStreamEvent.DisplayDescribed(1u), ProcessId: 82245),
        new(RemoteStart.AddMilliseconds(-80), new CaptureStreamEvent.DisplayDescribed(5u), ProcessId: 82245),
        new(RemoteStart.AddMilliseconds(-50), new CaptureStreamEvent.CaptureStarted(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(103), new CaptureStreamEvent.CaptureStopped(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(103.1), new CaptureStreamEvent.DisplayDescribed(34u), ProcessId: 82245),
        new(RemoteStart.AddSeconds(103.2), new CaptureStreamEvent.CaptureStarted(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(551), new CaptureStreamEvent.CaptureStopped(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(551.1), new CaptureStreamEvent.DisplayDescribed(35u), ProcessId: 82245),
        new(RemoteStart.AddSeconds(551.2), new CaptureStreamEvent.CaptureStarted(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(685), new CaptureStreamEvent.CaptureStopped(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(685.1), new CaptureStreamEvent.DisplayDescribed(36u), ProcessId: 82245),
        new(RemoteStart.AddSeconds(685.2), new CaptureStreamEvent.CaptureStarted(0x10), ProcessId: 82245),
        new(RemoteStart.AddSeconds(836), new CaptureStreamEvent.CaptureStopped(0x10), ProcessId: 82245)
    ];

    private static ToDeskCheckFacts MakeFacts(
        string? version = ToDeskCheck.VerifiedVersion,
        IReadOnlyList<string>? sessionPrograms = null,
        IReadOnlyList<string>? linkers = null,
        IReadOnlyList<CaptureStreamRecord>? capture = null,
        bool includeCapture = true,
        IReadOnlyList<string>? snugLog = null) =>
        new(
            Hours: 4,
            Since: RemoteStart.AddHours(-4),
            Version: version,
            SessionPrograms: sessionPrograms ?? ["Contents/Helpers/ToDesk_Session.app/Contents/MacOS/ToDesk_Session"],
            Capture: includeCapture ? (capture ?? MakeCapture1845()) : null,
            SnugLog: snugLog ?? MakeSnugLog(),
            OnlineSnugDisplays: new HashSet<uint>(),
            CaptureLinkers: linkers);

    private static RemoteCheckItem? Item(string title, IReadOnlyList<RemoteCheckItem> items) =>
        items.FirstOrDefault(i => i.Title == title);

    [Fact]
    public void Signals_PresenceReliesOnlyOnSessionProcess()
    {
        Assert.True(new ToDeskSignals(SessionRunning: true, Streaming).ToObservation().Present);
        Assert.True(new ToDeskSignals(SessionRunning: true, Stopped).ToObservation().Present);
        Assert.True(new ToDeskSignals(SessionRunning: true, CaptureSample.Unknown).ToObservation().Present);
        Assert.False(new ToDeskSignals(SessionRunning: false, Stopped).ToObservation().Present);
        Assert.False(new ToDeskSignals(SessionRunning: false, CaptureSample.Unknown).ToObservation().Present);
    }

    [Fact]
    public void Signals_ObservationAndSnapshot_ReportStreamedDisplayAndEmptyControllers()
    {
        var active = new ToDeskSignals(SessionRunning: true, Streaming).ToObservation();
        Assert.True(active.Present);
        Assert.Empty(active.Controllers);
        Assert.Equal(34u, active.StreamedDisplay);
        Assert.Null(active.UnreachableDisplays);
        Assert.Equal("session=是 capture=是", active.Evidence);

        var idle = new ToDeskSignals(SessionRunning: false, Stopped).ToObservation();
        Assert.False(idle.Present);
        Assert.Null(idle.StreamedDisplay);
        Assert.Null(idle.UnreachableDisplays);
        Assert.Equal("session=否 capture=否", idle.Evidence);

        Assert.Equal("session=是 capture=未知", new ToDeskSignals(SessionRunning: true, CaptureSample.Unknown).ToString());
    }

    [Fact]
    public void IdentityAndHelpers_MatchUpstreamAndWindowsVideoSessionFlags()
    {
        var id = ToDeskRemote.Identity;
        Assert.Equal("ToDesk", id.LogName);
        Assert.Equal("ToDesk", id.DisplayName);
        Assert.Equal(ScreenDiscovery.Anytime, id.ScreenDiscovery);
        Assert.True(id.OpensOnMainScreen);
        Assert.IsType<DirectTouch>(id.CreateNormalizer());
        Assert.Equal(new RemoteViewport(PhoneLandscape: new ViewportInsets(Horizontal: 62)), id.Viewport);

        Assert.True(ToDeskRemote.MatchesSessionExecutable("/Applications/ToDesk.app/Contents/Helpers/ToDesk_Session.app/Contents/MacOS/ToDesk_Session"));
        Assert.True(ToDeskRemote.MatchesSessionExecutable(@"C:\Program Files\ToDesk\ToDesk_Session.exe"));
        Assert.False(ToDeskRemote.MatchesSessionExecutable(@"C:\Program Files\ToDesk\ToDesk.exe"));

        Assert.True(ToDeskRemote.MatchesWindowsHostExecutable(@"C:\Program Files\ToDesk\ToDesk.exe"));
        Assert.True(ToDeskRemote.MatchesWindowsHostExecutable(@"C:\Program Files\ToDesk\ToDesk_Session.exe"));
        Assert.False(ToDeskRemote.MatchesWindowsHostExecutable(@"C:\Program Files\ToDesk\todesk-mcp.exe"));

        Assert.True(ToDeskRemote.IsVideoSessionCommandLine("\"C:\\Program Files\\ToDesk\\ToDesk.exe\" --isVideoSession=true"));
        Assert.True(ToDeskRemote.IsVideoSessionCommandLine("ToDesk.exe --isVideoSession"));
        Assert.False(ToDeskRemote.IsVideoSessionCommandLine("\"C:\\Program Files\\ToDesk\\ToDesk.exe\" --runservice --launchhide"));
        Assert.False(ToDeskRemote.IsVideoSessionCommandLine("\"C:\\Program Files\\ToDesk\\ToDesk.exe\" --isCameraSession=true"));
        Assert.False(ToDeskRemote.IsVideoSessionCommandLine("\"C:\\Program Files\\ToDesk\\ToDesk.exe\" --isVideoSession=false"));
        Assert.False(ToDeskRemote.IsVideoSessionCommandLine("\"C:\\Program Files\\ToDesk\\ToDesk.exe\" --isVideoSession=0"));
        Assert.False(ToDeskRemote.IsVideoSessionCommandLine(null));
        Assert.False(ToDeskRemote.IsVideoSessionCommandLine(string.Empty));
    }

    [Fact]
    public void Viewport_IPhoneAirPortraitClampsToTwo_AndProMaxLandscapeReserves62pt()
    {
        var iPhoneAir = new PhoneScreenSpecData(1260, 2736, 420);
        Assert.Equal(2.0, ScreenFit.FromDevice(iPhoneAir, DeviceKind.Phone, ScreenOrientation.Portrait, ToDeskRemote.Viewport).Ratio);

        var proMax = new PhoneScreenSpecData(1320, 2868, 440);
        var fit = ScreenFit.FromDevice(proMax, DeviceKind.Phone, ScreenOrientation.Landscape, ToDeskRemote.Viewport);
        Assert.True(Math.Abs(fit.Ratio - 440.0 / 894.0) < 1e-9);
    }

    [Fact]
    public void Check_HealthyAndMultiSessionProcess_PassAndIdentifySnugDisplays()
    {
        var withFramework = ToDeskCheck.Evaluate(MakeFacts(linkers: ["Contents/Helpers/ToDesk_Session.app/Contents/MacOS/ToDesk_Session"]));
        Assert.All(withFramework, i => Assert.True(i.Status is RemoteCheckStatus.Ok or RemoteCheckStatus.Info));
        Assert.Equal(["ToDesk", "会话进程", "推流框架", "推流日志", "推流屏"], withFramework.Select(i => i.Title).ToArray());
        Assert.Contains("Snug 的屏 #34、#35、#36", Item("推流屏", withFramework)!.Detail);

        // Fresh capture records from multiple session PIDs in lookback window are all recognized
        var multiPid = MakeCapture1845().Select(r => r with { ProcessId = 1 }).ToArray();
        var items = ToDeskCheck.Evaluate(MakeFacts(capture: multiPid));
        Assert.Equal(["ToDesk", "会话进程", "推流日志", "推流屏"], items.Select(i => i.Title).ToArray());
        Assert.Equal(RemoteCheckStatus.Ok, Item("推流日志", items)?.Status);
        Assert.Contains("最近 4 小时", Item("ToDesk", items)!.Detail);
    }

    [Fact]
    public void Check_FailureModes_FollowStreamedDisplayOnlyRoleAndOmitConnectionItem()
    {
        var notInstalled = ToDeskCheck.Evaluate(MakeFacts(version: null, includeCapture: false));
        var only = Assert.Single(notInstalled);
        Assert.Equal(RemoteCheckStatus.Fail, only.Status);

        var missingSession = ToDeskCheck.Evaluate(MakeFacts(sessionPrograms: Array.Empty<string>()));
        Assert.Equal(RemoteCheckStatus.Fail, Item("会话进程", missingSession)?.Status);

        var unrecognized = ToDeskCheck.Evaluate(MakeFacts(capture: Array.Empty<CaptureStreamRecord>()));
        var logItem = Item("推流日志", unrecognized);
        Assert.NotNull(logItem);
        Assert.Equal(RemoteCheckStatus.Fail, logItem!.Status);
        Assert.Contains("认不出推的屏", logItem.Detail);
        Assert.Contains("连接检测不靠推流", logItem.Detail);
        Assert.DoesNotContain("连接检测只剩", logItem.Detail);
        Assert.Null(Item("连接检测", unrecognized));

        var missingFramework = ToDeskCheck.Evaluate(MakeFacts(linkers: Array.Empty<string>()));
        var frameworkItem = Item("推流框架", missingFramework);
        Assert.NotNull(frameworkItem);
        Assert.Equal(RemoteCheckStatus.Fail, frameworkItem!.Status);
        Assert.Contains("认不出推的屏", frameworkItem.Detail);
        Assert.DoesNotContain("连接检测只剩", frameworkItem.Detail);
    }

    [Fact]
    public void WindowsAdapter_TracksSessionPidAndCaptureDisplay()
    {
        int? sessionPid = null;
        var capture = CaptureSample.Unknown;
        var adapter = new ToDeskRemoteAdapter(
            findSessionPid: () => sessionPid,
            isInstalled: () => true,
            sampleCapture: _ => capture);

        var t0 = DateTimeOffset.UtcNow;
        var r0 = adapter.Sample(t0, wasConnected: false, Array.Empty<SnugDisplayInfo>());
        Assert.False(r0.Observation.Present);
        Assert.Equal("session=否 capture=未知", r0.Observation.Evidence);

        sessionPid = 5500;
        capture = new CaptureSample(Active: true, Display: 34u, Listed: null);
        var r1 = adapter.Sample(t0.AddSeconds(1), wasConnected: false, Array.Empty<SnugDisplayInfo>());
        Assert.True(r1.Observation.Present);
        Assert.Equal(34u, r1.Observation.StreamedDisplay);
        Assert.Equal("session=是 capture=是", r1.Observation.Evidence);

        sessionPid = null;
        capture = new CaptureSample(Active: false, Display: null, Listed: null);
        var r2 = adapter.Sample(t0.AddSeconds(2), wasConnected: true, Array.Empty<SnugDisplayInfo>());
        Assert.False(r2.Observation.Present);
        Assert.Null(r2.Observation.StreamedDisplay);
    }

    [Fact]
    public void Win32_GetProcessCommandLine_ReadsCurrentProcessAndRejectsInvalidPid()
    {
        string? selfCmd = Win32.GetProcessCommandLine(Environment.ProcessId);
        Assert.False(string.IsNullOrWhiteSpace(selfCmd));
        Assert.Null(Win32.GetProcessCommandLine(-1));
    }
}
