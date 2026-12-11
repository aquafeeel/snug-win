using System;
using System.Collections.Generic;
using System.Linq;

namespace SnugWin.Core.Remote;

public readonly record struct CaptureSignals(bool Overlay, bool? Capture);

public sealed record CaptureProcessInfo(int Pid, DateTimeOffset? StartedAt);

public sealed class CaptureCheckScope
{
    public RemoteIdentity Remote { get; }
    public CaptureSource Source { get; }
    public IReadOnlyList<CaptureStreamRecord>? Capture { get; }
    public SnugLogDigest Snug { get; }
    public string Window { get; }

    public CaptureCheckScope(
        RemoteIdentity remote,
        CaptureSource source,
        CaptureProcessInfo? process,
        IReadOnlyList<CaptureStreamRecord>? capture,
        IEnumerable<string> snugLog,
        DateTimeOffset since,
        int hours,
        IEnumerable<uint> onlineSnugDisplays)
    {
        Remote = remote;
        Source = source;

        DateTimeOffset? restarted = process?.StartedAt is { } st && st > since ? st : null;
        Window = restarted is { } r
            ? $"{source.ProcessName} {RemoteCheck.FormatClock(r)} 启动以来"
            : $"最近 {hours} 小时";

        // When process is null (e.g., remotes spawning a fresh capture process per connection),
        // evaluate all capture records within the lookback window.
        Capture = capture is null
            ? null
            : process is { } p
                ? capture.Where(rec => rec.ProcessId == p.Pid).ToArray()
                : capture;

        Snug = new SnugLogDigest(snugLog, restarted ?? since, remote.LogName);
        Snug.SnugDisplays.UnionWith(onlineSnugDisplays);
    }
}

/// <summary>
/// Role of capture logs in a remote adapter, governing failure impact wording.
/// Ported from upstream <c>CaptureCheck.Role</c>.
/// </summary>
public abstract record CaptureCheckRole
{
    public sealed record Presence(string Fallback) : CaptureCheckRole;
    public sealed record StreamedDisplayOnly : CaptureCheckRole;

    public string Loss => this switch
    {
        Presence p => $"连接检测只剩{p.Fallback}，推的屏也认不出",
        StreamedDisplayOnly => "认不出推的屏，资源库刷新、面板与主屏判断会出错；连接检测不靠推流，不受影响",
        _ => string.Empty
    };
}

/// <summary>
/// Shared compatibility self-check items for capture-stream-based remotes (UU / AskLink / ToDesk).
/// Ported from upstream <c>CaptureCheck.swift</c>.
/// </summary>
public static class CaptureCheck
{
    public const string FrameworkName = "ScreenCaptureKit";
    public static readonly TimeSpan MatchWindow = TimeSpan.FromSeconds(15);

    public static RemoteCheckItem EvaluateFramework(
        IReadOnlyList<string> linkers,
        RemoteIdentity remote,
        CaptureCheckRole role,
        string frameworkName = FrameworkName)
    {
        if (linkers.Count == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "推流框架",
                $"没有程序链接 {frameworkName}：{remote.LogName} 可能换了抓屏方式，推流日志会消失，{role.Loss}");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "推流框架",
            $"{frameworkName}：{string.Join("、", linkers)}");
    }

    public static IReadOnlyList<RemoteCheckItem> EvaluateCapture(CaptureCheckScope scope, CaptureCheckRole role)
    {
        var remote = scope.Remote;
        var audio = scope.Source.Audio;
        if (scope.Capture is not { } records)
        {
            return
            [
                new RemoteCheckItem(
                    RemoteCheckStatus.Warn,
                    "推流日志",
                    "读不出推流日志，推流相关各项无从核对")
            ];
        }

        var streams = new CaptureStreams(audio);
        var starts = new List<(DateTimeOffset Date, uint? Display)>();
        int stops = 0;
        int sounds = 0;

        foreach (var record in records)
        {
            streams.Apply(record);
            switch (record.Event)
            {
                case CaptureStreamEvent.CaptureStarted:
                    starts.Add((record.Timestamp, streams.StreamingDisplay(record.Timestamp)));
                    break;
                case CaptureStreamEvent.CaptureStopped:
                    stops++;
                    break;
                case CaptureStreamEvent.SoundAdded:
                    sounds++;
                    break;
            }
        }

        var sessions = scope.Snug.SessionStarts;
        if (starts.Count == 0)
        {
            return sessions.Count == 0
                ?
                [
                    new RemoteCheckItem(
                        RemoteCheckStatus.Warn,
                        "推流日志",
                        $"{scope.Window}没有远程，无从核对：用手机连一次（切到 Snug 的屏）再跑")
                ]
                :
                [
                    new RemoteCheckItem(
                        RemoteCheckStatus.Fail,
                        "推流日志",
                        $"Snug 记到 {sessions.Count} 次远程，{remote.LogName} 日志里却没有一次可认的推流开始：写法可能变了，{role.Loss}")
                ];
        }

        int matched = sessions.Count(s => starts.Any(st => (st.Date - s).Duration() <= MatchWindow));
        string counts = $"推流开始 {starts.Count} 次、停止 {stops} 次";
        var logItem = matched < sessions.Count
            ? new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "推流日志",
                $"{counts}；Snug 记到的 {sessions.Count} 次远程里 {matched} 次对得上推流开始")
            : new RemoteCheckItem(
                RemoteCheckStatus.Ok,
                "推流日志",
                sessions.Count == 0 ? counts : $"{counts}；Snug 记到的 {sessions.Count} 次远程都对得上");

        var displays = starts.Where(s => s.Display.HasValue).Select(s => s.Display!.Value).ToArray();
        var displayItem = EvaluateStreamedDisplays(
            displays,
            scope.Snug.SnugDisplays,
            remote,
            missingSound: audio == CaptureAudio.SeparateStream && sounds == 0);

        return [logItem, displayItem];
    }

    private static RemoteCheckItem EvaluateStreamedDisplays(
        IReadOnlyList<uint> displays,
        IReadOnlySet<uint> snugDisplays,
        RemoteIdentity remote,
        bool missingSound)
    {
        if (displays.Count == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "推流屏",
                $"推流开始前都没有可认的屏描述：认不出 {remote.LogName} 在推哪块屏");
        }

        var seen = new List<uint>();
        foreach (uint d in displays)
        {
            if (!seen.Contains(d))
                seen.Add(d);
        }

        string list = string.Join("、", seen.Select(d => $"#{d}"));
        if (missingSound)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "推流屏",
                $"推过 {list}；没认出 {remote.LogName} 的声音流：远程开头会把它挂的主屏当成在看的屏");
        }

        var mine = seen.Where(snugDisplays.Contains).ToArray();
        if (mine.Length == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Info,
                "推流屏",
                $"推过 {list}；这段时间没推过 Snug 的屏，切屏能否认出待下次核对");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "推流屏",
            $"推过 {list}，其中 Snug 的屏 {string.Join("、", mine.Select(d => $"#{d}"))}：切到 Snug 的屏认得出");
    }

    public static CaptureSignals? ParseSignals(string evidence)
    {
        if (string.IsNullOrEmpty(evidence))
            return null;

        string? overlay = ExtractField("overlay=", evidence);
        string? capture = ExtractField("capture=", evidence);
        if (overlay is not ("是" or "否") || capture is not ("是" or "否" or "未知"))
            return null;

        bool? capVal = capture switch
        {
            "是" => true,
            "否" => false,
            _ => null
        };
        return new CaptureSignals(overlay == "是", capVal);
    }

    private static string? ExtractField(string key, string text)
    {
        int idx = text.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return null;
        int start = idx + key.Length;
        int end = text.IndexOf(' ', start);
        return end >= 0 ? text[start..end] : text[start..];
    }

    public static RemoteCheckItem? EvaluateDetection(
        CaptureCheckScope scope,
        string overlayLabel,
        string fallback)
    {
        var snug = scope.Snug;
        var remote = scope.Remote;
        var all = snug.Detections;
        int sessions = snug.SessionStarts.Count;

        if (all.Count == 0)
        {
            if (sessions == 0) return null;
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "连接检测",
                $"{sessions} 次远程，Snug 日志里却没有一次「检测到 {remote.LogName} 连入」：日志写法可能改了，无从核对");
        }

        var logged = new List<CaptureSignals>();
        foreach (var d in all)
        {
            if (ParseSignals(d.Evidence) is { } parsed)
                logged.Add(parsed);
        }

        int unreadable = all.Count - logged.Count;
        var known = logged.Where(s => s.Capture.HasValue).ToArray();
        int lit = known.Count(s => s.Capture == true);
        int shown = logged.Count(s => s.Overlay);
        int unknown = logged.Count - known.Length;

        string extra = $"{overlayLabel} {shown} 次"
            + (unknown > 0 ? $"；另有 {unknown} 次连入时日志监听尚未就绪，不计" : string.Empty)
            + (unreadable > 0 ? $"；{unreadable} 次连入的信号快照读不出" : string.Empty);

        if (known.Length == 0)
        {
            if (unreadable == 0) return null;
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "连接检测",
                $"{all.Count} 次连入都看不出推流信号（{extra}）");
        }

        if (lit == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "连接检测",
                $"{known.Length} 次连入推流信号一次都没亮：只靠{fallback}，容易漏判、误判断开（{extra}）");
        }

        if (lit < known.Length || unreadable > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "连接检测",
                $"{known.Length} 次连入里推流信号亮了 {lit} 次（{extra}）");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "连接检测",
            $"{known.Length} 次连入推流信号都亮了（{extra}）");
    }
}
