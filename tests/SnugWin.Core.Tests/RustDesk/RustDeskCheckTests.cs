using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.RustDesk;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskCheckTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.FromUnixTimeSeconds(1_796_350_000);

    private static readonly DateTimeOffset[] SessionStarts =
    [
        DateTimeOffset.FromUnixTimeMilliseconds(1_796_353_187_400),
        DateTimeOffset.FromUnixTimeMilliseconds(1_796_353_754_500),
        DateTimeOffset.FromUnixTimeMilliseconds(1_796_353_785_300)
    ];

    private static string Snug(DateTimeOffset date, string message)
    {
        var local = date.ToLocalTime();
        return $"[{local.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}] [info] {message}";
    }

    private static readonly IReadOnlyList<string> Detected =
        SessionStarts.Select(d => Snug(d.AddSeconds(0.5), "检测到 RustDesk 连入（推流=1路 距上次在场 0.00s）")).ToArray();

    private static readonly IReadOnlyList<string> SnugScreens =
        [Snug(SessionStarts[0], "「RustDesk实验屏」#123 已建好（540 宽）")];

    private static RustDeskCheckFacts MakeFacts(
        string? version = RustDeskRemote.VerifiedVersion,
        IReadOnlyList<string>? programs = null,
        IReadOnlySet<string>? found = null,
        IReadOnlyList<string>? unwritable = null,
        IReadOnlyList<IReadOnlyList<string>>? log = null,
        bool includeLog = true,
        IReadOnlyList<string>? snugLog = null,
        string? config = "[options]\ncustom-rendezvous-server = 'example.invalid'\n",
        IReadOnlyDictionary<string, uint>? displayNameMap = null) =>
        new(
            Hours: 3,
            Since: Since,
            Version: version,
            Programs: programs ?? ["Contents/MacOS/RustDesk", "Contents/MacOS/service"],
            FoundInProgram: found ?? new HashSet<string>([.. RustDeskLogLine.SessionPhrases, .. RustDeskLogLine.DisplayPhrases]),
            UnwritableLogDirectories: unwritable ?? Array.Empty<string>(),
            Log: includeLog ? (log ?? [RustDeskFixtures.LoadLogLines("rustdesk-log-20261203")]) : null,
            SnugLog: snugLog ?? [.. Detected, .. SnugScreens],
            Config: config,
            DisplayNameMap: displayNameMap);

    private static RemoteCheckItem? Item(string title, IReadOnlyList<RemoteCheckItem> items) =>
        items.FirstOrDefault(i => i.Title == title);

    [Fact]
    public void Healthy_PassesAllSevenChecksAndMatchesSnugDisplay()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts());
        Assert.Equal(["RustDesk", "注入进程", "会话信号", "认屏信号", "ID 服务器", "远程记录", "推流屏"], items.Select(i => i.Title).ToArray());
        Assert.All(items, i => Assert.Equal(RemoteCheckStatus.Ok, i.Status));
        Assert.Contains("开推 3 次", Item("远程记录", items)!.Detail);
        Assert.Contains("#123（Snug 的屏）", Item("推流屏", items)!.Detail);
        Assert.Equal(0, RemoteCheck.ExitCode(items));
    }

    [Fact]
    public void WindowsFacts_WithValidPhrasesAndDisplayMap_PassesCleanly()
    {
        string[] winLog =
        [
            "[2026-12-03 18:59:47.352293 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor1",
            @"[2026-12-03 18:59:47.352341 -08:00] DEBUG [src/server/video_service.rs:487] #displays=2, current=1, origin: (2560, 0), width=540, height=950, cpus=16/16, name:\\.\DISPLAY2"
        ];
        var items = RustDeskCheck.Evaluate(MakeFacts(
            programs: [@"C:\Program Files\RustDesk\rustdesk.exe"],
            log: [winLog],
            snugLog: [Detected[0], SnugScreens[0]],
            displayNameMap: new Dictionary<string, uint> { [@"\\.\DISPLAY2"] = 123u }));

        Assert.Equal(RemoteCheckStatus.Ok, Item("注入进程", items)?.Status);
        Assert.Equal(RemoteCheckStatus.Ok, Item("会话信号", items)?.Status);
        Assert.Equal(RemoteCheckStatus.Ok, Item("认屏信号", items)?.Status);
        Assert.Equal(RemoteCheckStatus.Ok, Item("推流屏", items)?.Status);
        Assert.Contains("#123（Snug 的屏）", Item("推流屏", items)!.Detail);
        Assert.Equal(0, RemoteCheck.ExitCode(items));
    }

    [Fact]
    public void NotInstalled_ReportsSingleFailureItem()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts(version: null));
        var only = Assert.Single(items);
        Assert.Equal(RemoteCheckStatus.Fail, only.Status);
    }

    [Fact]
    public void SessionSignalBroken_FailsWhenSessionPhraseMissing()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts(found: new HashSet<string>(RustDeskLogLine.DisplayPhrases)));
        Assert.Equal(RemoteCheckStatus.Fail, Item("会话信号", items)?.Status);
        Assert.Contains("Started ipc", Item("会话信号", items)!.Detail);
        Assert.Equal(RemoteCheckStatus.Ok, Item("认屏信号", items)?.Status);
        Assert.Equal(1, RemoteCheck.ExitCode(items));
    }

    [Fact]
    public void LogDirectoryUnwritable_FailsSessionSignalAndReportsDirectory()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts(unwritable: [@"%APPDATA%\RustDesk\log"]));
        var signal = Item("会话信号", items);
        Assert.NotNull(signal);
        Assert.Equal(RemoteCheckStatus.Fail, signal!.Status);
        Assert.Contains(@"%APPDATA%\RustDesk\log", signal.Detail);
        Assert.Contains("重开 RustDesk", signal.Detail);
        Assert.Equal(1, RemoteCheck.ExitCode(items));
    }

    [Fact]
    public void InjectorRenamed_FailsInjectorCheck()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts(programs: ["Contents/MacOS/RustDeskApp"]));
        Assert.Equal(RemoteCheckStatus.Fail, Item("注入进程", items)?.Status);
    }

    [Fact]
    public void DisplayPhrasesChanged_WarnsOnlyDisplaySignal()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts(found: new HashSet<string>(RustDeskLogLine.SessionPhrases)));
        Assert.Equal(RemoteCheckStatus.Warn, Item("认屏信号", items)?.Status);
        Assert.Equal(RemoteCheckStatus.Ok, Item("会话信号", items)?.Status);
    }

    [Fact]
    public void ServerRestart_And_LogsMergedByTime_CountSeparateSessions()
    {
        string[] restartLog =
        [
            "[2026-12-03 19:00:00.000000 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0",
            "[2026-12-03 19:00:01.000000 -08:00] INFO [src/ipc.rs:776] Started ipc server at path: /tmp/RustDesk-501/ipc",
            "[2026-12-03 19:00:01.500000 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0"
        ];
        var restartSessions = Item("远程记录", RustDeskCheck.Evaluate(MakeFacts(log: [restartLog], snugLog: Array.Empty<string>())));
        Assert.NotNull(restartSessions);
        Assert.Contains("开推 2 次", restartSessions!.Detail);

        string[] root =
        [
            "[2026-12-03 19:00:00.000000 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0",
            "[2026-12-03 19:00:10.000000 -08:00] INFO [src/server/video_service.rs:1055] stop video service: monitor0",
            "[2026-12-03 19:00:11.000000 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0"
        ];
        string[] server =
        [
            "[2026-12-03 19:00:10.500000 -08:00] INFO [src/ipc.rs:776] Started ipc server at path: /tmp/RustDesk-501/ipc"
        ];
        var mergedSessions = Item("远程记录", RustDeskCheck.Evaluate(MakeFacts(log: [root, server], snugLog: Array.Empty<string>())));
        Assert.NotNull(mergedSessions);
        Assert.Contains("开推 2 次", mergedSessions!.Detail);
    }

    [Fact]
    public void MissedSession_WarnsWithMissedCount()
    {
        var items = RustDeskCheck.Evaluate(MakeFacts(snugLog: [.. Detected.Take(2), .. SnugScreens]));
        var sessions = Item("远程记录", items);
        Assert.NotNull(sessions);
        Assert.Equal(RemoteCheckStatus.Warn, sessions!.Status);
        Assert.Contains("Snug 认出 2 次", sessions.Detail);
    }

    [Fact]
    public void NothingToCompare_WarnsWithSpecificReasonAndOmitsDisplays()
    {
        var olderSessions = Item("远程记录", RustDeskCheck.Evaluate(MakeFacts(log: [Array.Empty<string>()])));
        Assert.NotNull(olderSessions);
        Assert.Equal(RemoteCheckStatus.Warn, olderSessions!.Status);
        Assert.Contains("回看起点之前", olderSessions.Detail);

        var quiet = RustDeskCheck.Evaluate(MakeFacts(log: [Array.Empty<string>()], snugLog: Array.Empty<string>()));
        Assert.Equal(RemoteCheckStatus.Warn, Item("远程记录", quiet)?.Status);
        Assert.Contains("没有远程", Item("远程记录", quiet)!.Detail);
        Assert.Null(Item("推流屏", quiet));

        var unreadable = RustDeskCheck.Evaluate(MakeFacts(includeLog: false));
        Assert.Equal(RemoteCheckStatus.Warn, Item("远程记录", unreadable)?.Status);
        Assert.Contains("读不了", Item("远程记录", unreadable)!.Detail);
    }

    [Fact]
    public void Evidence_KeepsOnlyRecognizedLinesAtOrAfterSinceWithoutLeakingPeerAddresses()
    {
        const string kept = "[2026-12-03 19:00:16.252131 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor2";
        string[] lines =
        [
            "[2026-12-03 18:00:00.000000 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0",
            "[2026-12-03 19:00:15.000000 -08:00] INFO [src/server/connection.rs:1] Connection opened from peer",
            "    at src/server/connection.rs:1507",
            kept
        ];
        Assert.Equal([kept], RustDeskCheck.Evidence(lines, Since));
    }

    [Fact]
    public void Server_WarnsWhenUnsetAndInfoWhenUnreadable()
    {
        var official = RustDeskCheck.Evaluate(MakeFacts(config: "[options]\ncustom-rendezvous-server = ''\n"));
        Assert.Equal(RemoteCheckStatus.Warn, Item("ID 服务器", official)?.Status);

        var unreadable = RustDeskCheck.Evaluate(MakeFacts(config: null));
        Assert.Equal(RemoteCheckStatus.Info, Item("ID 服务器", unreadable)?.Status);
    }

    [Fact]
    public void UsesOwnServer_OnlyChecksNonEmptyOptionInsideOptionsSection()
    {
        Assert.True(RustDeskCheck.UsesOwnServer("rendezvous_server = 'a:21116'\n\n[options]\nkey = 'k'\ncustom-rendezvous-server = 'a'\n"));
        Assert.False(RustDeskCheck.UsesOwnServer("custom-rendezvous-server = 'a'\n[options]\nkey = 'k'\n"));
        Assert.False(RustDeskCheck.UsesOwnServer("[options]\ncustom-rendezvous-server = ''\n"));
        Assert.False(RustDeskCheck.UsesOwnServer("[options]\n[other]\ncustom-rendezvous-server = 'a'\n"));
        Assert.False(RustDeskCheck.UsesOwnServer(string.Empty));
    }
}
