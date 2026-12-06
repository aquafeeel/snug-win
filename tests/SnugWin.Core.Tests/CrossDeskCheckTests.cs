using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.CrossDesk;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class CrossDeskCheckTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Local;

    private static DateTimeOffset At(string clock) =>
        CrossDeskLogLine.ParseLineTimestamp($"[2026-11-23 {clock}]", Zone)!.Value;

    private static string CrossDeskLine(string clock, string message) =>
        $"[2026-11-23 {clock}] [crossdesk] [info] [x.cpp:1] {message}";

    private const string Started = "[2026-11-23 08:00:00.000] [crossdesk] [info] Logger initialized";

    private static readonly string[] DefaultDisplays =
    [
        CrossDeskLine("08:00:00.100", "DXGI: session display slot=0 name='DISPLAY1' available=true bounds=(0,0;2560,1600), selected=true"),
        CrossDeskLine("08:00:00.100", "DXGI: session display slot=1 name='DISPLAY367' available=true bounds=(2560,0;540,950), selected=false")
    ];

    // 09:03 connect, 09:10 disconnect, power inhibitor released 9.5s later
    private static readonly string[] DefaultSession =
    [
        CrossDeskLine("09:03:53.951", "Requested display and system idle-sleep inhibition for screen sharing"),
        CrossDeskLine("09:10:08.951", "Last remote controller disconnected; recovering privacy, reason=connection_closed"),
        CrossDeskLine("09:10:18.451", "Released screen sharing power inhibitors")
    ];

    private const string SnugDetected = "[2026-11-23 09:03:54.400] [info] 检测到 CrossDesk 连入（共享断言=有（进程 78275） 距上次在场 0.00s）";

    private static CrossDeskCheckFacts MakeFacts(
        string? version = CrossDeskRemote.VerifiedVersion,
        IReadOnlyList<int>? processes = null,
        IReadOnlyList<string>? programs = null,
        IReadOnlySet<string>? found = null,
        IReadOnlyList<int>? sharingNow = null,
        bool explicitNullSharing = false,
        IReadOnlyList<string>? log = null,
        bool explicitNullLog = false,
        IReadOnlyList<string>? snug = null,
        IReadOnlySet<uint>? online = null)
    {
        var effectiveOnlineSnug = online ?? new HashSet<uint> { 367u };
        var effectiveOnlineAll = new HashSet<uint>(effectiveOnlineSnug) { 1u };
        return new CrossDeskCheckFacts(
            Hours: 4,
            Since: At("07:00:00.000"),
            Version: version,
            Processes: processes ?? [78275],
            Programs: programs ?? [@"C:\Program Files\CrossDesk\CrossDesk.exe"],
            FoundInProgram: found ?? new HashSet<string>(CrossDeskLogLine.Phrases.Append(CrossDeskRemote.SharingAssertion)),
            SharingNow: explicitNullSharing ? null : (sharingNow ?? Array.Empty<int>()),
            Log: explicitNullLog ? null : (log ?? [Started, .. DefaultDisplays, .. DefaultSession]),
            TimeZone: Zone,
            SnugLog: snug ?? [SnugDetected],
            OnlineDisplays: effectiveOnlineAll,
            OnlineSnugDisplays: effectiveOnlineSnug);
    }

    private static RemoteCheckItem? Item(string title, IReadOnlyList<RemoteCheckItem> items) =>
        items.FirstOrDefault(i => i.Title == title);

    [Fact]
    public void Healthy_EvaluatesAllSevenItemsOkAndReportsReleaseDelay()
    {
        var items = CrossDeskCheck.Evaluate(MakeFacts());
        Assert.Equal(["CrossDesk", "进程", "注入进程", "会话信号", "日志写法", "远程记录", "认屏"], items.Select(i => i.Title).ToArray());
        Assert.All(items, i => Assert.Equal(RemoteCheckStatus.Ok, i.Status));
        Assert.Contains("最长 9.5 秒", Item("远程记录", items)!.Detail);
        Assert.Equal(0, RemoteCheck.ExitCode(items));
    }

    [Fact]
    public void NotInstalled_ReturnsSingleFailureItem()
    {
        var items = CrossDeskCheck.Evaluate(MakeFacts(version: null));
        var only = Assert.Single(items);
        Assert.Equal(RemoteCheckStatus.Fail, only.Status);
    }

    [Fact]
    public void SharingSignalBroken_FailsAndReportsNonZeroExitCode()
    {
        var renamed = CrossDeskCheck.Evaluate(MakeFacts(found: new HashSet<string>(CrossDeskLogLine.Phrases)));
        Assert.Equal(RemoteCheckStatus.Fail, Item("会话信号", renamed)?.Status);
        Assert.Equal(1, RemoteCheck.ExitCode(renamed));
        Assert.Equal(RemoteCheckStatus.Fail, Item("会话信号", CrossDeskCheck.Evaluate(MakeFacts(explicitNullSharing: true)))?.Status);
        Assert.Contains("此刻有人远程（进程 78275）", Item("会话信号", CrossDeskCheck.Evaluate(MakeFacts(sharingNow: [78275])))!.Detail);
    }

    [Fact]
    public void PhraseMissing_WarnsAndNamesMissingPhrase()
    {
        var check = Item("日志写法", CrossDeskCheck.Evaluate(MakeFacts(
            found: new HashSet<string>([CrossDeskRemote.SharingAssertion, CrossDeskLogLine.StartedPhrase]))));
        Assert.NotNull(check);
        Assert.Equal(RemoteCheckStatus.Warn, check!.Status);
        Assert.Contains(CrossDeskLogLine.DxgiDisplayPrefix, check.Detail);
        Assert.DoesNotContain($"「{CrossDeskLogLine.StartedPhrase}」", check.Detail);
    }

    [Fact]
    public void ReleaseDelayWithinInstance_DoesNotPairAcrossKilledInstances()
    {
        string[] killed =
        [
            Started,
            DefaultSession[0],
            DefaultSession[1],
            "[2026-11-23 09:30:00.000] [crossdesk] [info] Logger initialized",
            CrossDeskLine("09:31:00.000", "Requested display and system idle-sleep inhibition for screen sharing"),
            CrossDeskLine("09:32:00.000", "Released screen sharing power inhibitors")
        ];
        string detail = Item("远程记录", CrossDeskCheck.Evaluate(MakeFacts(log: killed, snug: [SnugDetected, "[2026-11-23 09:31:00.200] [info] 检测到 CrossDesk 连入（共享断言=有（进程 78275） 距上次在场 0.00s）"])))!.Detail;
        Assert.DoesNotContain("断开到放断言", detail);
    }

    [Fact]
    public void DisplaySeen_HandlesIdleRelistingRenumberedSlotsAndRotatedLogs()
    {
        var unseen = Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(online: new HashSet<uint> { 367u, 368u })));
        Assert.NotNull(unseen);
        Assert.Equal(RemoteCheckStatus.Warn, unseen!.Status);
        Assert.Contains("#368", unseen.Detail);
        Assert.Contains("本该", unseen.Detail);

        var connected = Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(sharingNow: [78275], online: new HashSet<uint> { 367u, 368u })));
        Assert.NotNull(connected);
        Assert.Equal(RemoteCheckStatus.Info, connected!.Status);
        Assert.Contains("#368", connected.Detail);
        Assert.Contains("重新连接", connected.Detail);

        var renumbered = Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(online: new HashSet<uint> { 368u })));
        Assert.NotNull(renumbered);
        Assert.Equal(RemoteCheckStatus.Ok, renumbered!.Status);
        Assert.Contains("#368", renumbered.Detail);
        Assert.Contains("空出来的格", renumbered.Detail);

        // Started rotated out, but slot=0 display listing remains -> still checks displays
        Assert.Equal(RemoteCheckStatus.Ok, Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(log: [.. DefaultDisplays, .. DefaultSession])))?.Status);
        Assert.Equal(RemoteCheckStatus.Info, Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(log: DefaultSession)))?.Status);

        // 1.7.8 idle re-listing without Logger initialized replaces slots from index=0
        string[] relisted =
        [
            Started,
            .. DefaultDisplays,
            .. DefaultSession,
            CrossDeskLine("09:10:08.955", "DXGI: session display slot=0 name='DISPLAY1' available=true bounds=(0,0;2560,1600), selected=true"),
            CrossDeskLine("09:10:08.955", "DXGI: session display slot=1 name='DISPLAY368' available=true bounds=(2560,0;540,950), selected=false")
        ];
        Assert.Contains("都有格子推", Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(log: relisted, online: new HashSet<uint> { 368u })))!.Detail);
        Assert.Equal(RemoteCheckStatus.Warn, Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(log: [Started, .. DefaultSession])))?.Status);
        Assert.Equal(RemoteCheckStatus.Info, Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(online: new HashSet<uint>())))?.Status);
    }

    [Fact]
    public void MinimumVersion_Enforces178AndSuppressesFalseReconnectOnOldVersion()
    {
        Assert.Null(Item("认屏能力", CrossDeskCheck.Evaluate(MakeFacts())));
        Assert.Null(Item("认屏能力", CrossDeskCheck.Evaluate(MakeFacts(version: "v1.10.0-20270101"))));

        var old = Item("认屏能力", CrossDeskCheck.Evaluate(MakeFacts(version: "v1.7.7-20261124")));
        Assert.NotNull(old);
        Assert.Equal(RemoteCheckStatus.Fail, old!.Status);
        Assert.Contains("升级", old.Detail);

        Assert.Equal(RemoteCheckStatus.Warn, Item("认屏能力", CrossDeskCheck.Evaluate(MakeFacts(version: "nightly")))?.Status);

        var unseenOld = Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(version: "v1.7.7-20261124", sharingNow: [78275], online: new HashSet<uint> { 367u, 368u })));
        Assert.NotNull(unseenOld);
        Assert.Equal(RemoteCheckStatus.Warn, unseenOld!.Status);
        Assert.DoesNotContain("重新连接即可", unseenOld.Detail);
        Assert.Contains("认屏能力", unseenOld.Detail);
    }

    [Fact]
    public void DisplayUnseenWhy_DoesNotMisclassifyStoppedOrUnknownSharingAsFailedRelisting()
    {
        var stopped = Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(processes: Array.Empty<int>(), online: new HashSet<uint> { 367u, 368u })));
        Assert.NotNull(stopped);
        Assert.Equal(RemoteCheckStatus.Info, stopped!.Status);
        Assert.Contains("没在运行", stopped.Detail);

        var unknown = Item("认屏", CrossDeskCheck.Evaluate(MakeFacts(explicitNullSharing: true, online: new HashSet<uint> { 367u, 368u })));
        Assert.NotNull(unknown);
        Assert.Equal(RemoteCheckStatus.Info, unknown!.Status);
        Assert.Contains("会话信号", unknown.Detail);
    }

    [Fact]
    public void RecentAndInjector_BehaveAsExpected()
    {
        string[] lines =
        [
            CrossDeskLine("06:59:00.000", "old"),
            "  continuation of old",
            CrossDeskLine("07:00:00.000", "new"),
            "  continuation of new"
        ];
        Assert.Equal(lines.Skip(2).ToArray(), CrossDeskCheck.Recent(lines, At("07:00:00.000"), Zone));

        Assert.Equal(RemoteCheckStatus.Ok, Item("注入进程", CrossDeskCheck.Evaluate(MakeFacts()))?.Status);
        var renamed = CrossDeskCheck.Evaluate(MakeFacts(programs: [@"C:\Program Files\CrossDesk\CrossDeskApp.exe", @"C:\Program Files\CrossDesk\helper.dll"]));
        Assert.Equal(RemoteCheckStatus.Fail, Item("注入进程", renamed)?.Status);
        Assert.Equal(1, RemoteCheck.ExitCode(renamed));
    }
}
