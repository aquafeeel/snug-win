using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.RustDesk;

public abstract record RustDeskCheckConnections
{
    public sealed record Count(int Value) : RustDeskCheckConnections;
    public sealed record NotListening(bool Running) : RustDeskCheckConnections;
    public sealed record AuthRejected(string Reason) : RustDeskCheckConnections;
    public sealed record Unreadable(string Reason) : RustDeskCheckConnections;
}

public sealed record RustDeskCheckFacts(
    int Hours,
    DateTimeOffset Since,
    string? Version,
    IReadOnlyList<string> Programs,
    IReadOnlySet<string> FoundInProgram,
    RustDeskCheckConnections Connections,
    IReadOnlyList<string>? Log,
    IReadOnlyList<string> SnugLog,
    string? Config,
    IReadOnlyDictionary<string, uint>? DisplayNameMap = null,
    TimeZoneInfo? TimeZone = null);

/// <summary>
/// Compatibility self-check evaluator for RustDesk.
/// Verifies binary presence, injector naming, IPC / stream-log fallback signals, log phrases,
/// self-hosted server configuration (presence check only, never storing addresses/IDs),
/// session correlation, and streamed displays.
/// Ported from upstream <c>RustDeskCheck.swift</c>.
/// </summary>
public static class RustDeskCheck
{
    public static readonly TimeSpan RestartGap = TimeSpan.FromSeconds(2);
    public const string ServerOption = "custom-rendezvous-server";

    public static string Describe(RustDeskCheckConnections connections) => connections switch
    {
        RustDeskCheckConnections.Count c => $"连接数：{c.Value}",
        RustDeskCheckConnections.NotListening nl => $"连接数：IPC 没人听（RustDesk {(nl.Running ? "在运行" : "没在运行")}）",
        RustDeskCheckConnections.AuthRejected ar => $"连接数：IPC 拒绝外部进程（{ar.Reason}，回退到日志推流）",
        RustDeskCheckConnections.Unreadable u => $"连接数：问不到（{u.Reason}）",
        _ => connections.ToString()
    };

    public static IReadOnlyList<RemoteCheckItem> Evaluate(RustDeskCheckFacts f)
    {
        if (string.IsNullOrWhiteSpace(f.Version))
            return [RemoteCheck.NotInstalled(RustDeskRemote.Identity, RustDeskRemote.BundleId)];

        var lines = f.Log?
            .Select(l => RustDeskLogLine.Parse(l))
            .Where(parsed => parsed is not null && parsed.Date >= f.Since)
            .Select(parsed => parsed!)
            .ToArray();

        var snug = new SnugLogDigest(f.SnugLog, f.Since, RustDeskRemote.Identity.LogName, f.TimeZone);
        var items = new List<RemoteCheckItem>
        {
            RemoteCheck.Installed(RustDeskRemote.Identity, f.Version, RustDeskRemote.VerifiedVersion, $"最近 {f.Hours} 小时"),
            EvaluateInjector(f),
            EvaluateConnections(f),
            EvaluatePhrases(f),
            EvaluateServer(f),
            EvaluateSessions(lines, snug, f)
        };

        if (lines is not null && EvaluateDisplays(lines, snug, f.DisplayNameMap) is { } displayItem)
            items.Add(displayItem);

        return items;
    }

    /// <summary>
    /// Filters RustDesk log lines down to Snug-recognized stream/display lines at or after <paramref name="since"/>
    /// so peer IP addresses, server addresses, and machine IDs are never included in diagnostics.
    /// </summary>
    public static IReadOnlyList<string> Evidence(IEnumerable<string> lines, DateTimeOffset since)
    {
        var kept = new List<string>();
        foreach (string line in lines)
        {
            if (RustDeskLogLine.Parse(line) is { } parsed && parsed.Date >= since)
                kept.Add(line);
        }
        return kept;
    }

    /// <summary>
    /// Checks only whether <c>custom-rendezvous-server</c> under <c>[options]</c> in <c>RustDesk2.toml</c>
    /// is non-empty, without returning or logging its value.
    /// </summary>
    public static bool UsesOwnServer(string config)
    {
        bool inOptions = false;
        foreach (var raw in config.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inOptions = string.Equals(line, "[options]", StringComparison.Ordinal);
                continue;
            }

            if (!inOptions)
                continue;

            int equals = line.IndexOf('=');
            if (equals < 0)
                continue;

            var key = line[..equals].Trim();
            if (!string.Equals(key, ServerOption, StringComparison.Ordinal))
                continue;

            var val = line[(equals + 1)..].Trim(' ', '\t', '\'', '"', '\r');
            return val.Length > 0;
        }
        return false;
    }

    private static RemoteCheckItem EvaluateInjector(RustDeskCheckFacts f)
    {
        var found = f.Programs.Where(RustDeskRemote.MatchesInjectorExecutable).ToArray();
        if (found.Length == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "注入进程",
                $"包里没有叫 {RustDeskRemote.InjectorProcess} 的程序：手势只接管它发来的事件，改名后手势全部退成原样放行");
        }
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "注入进程",
            $"{string.Join("、", found)}：手势按它认操作来源");
    }

    private static RemoteCheckItem EvaluateConnections(RustDeskCheckFacts f)
    {
        if (!f.FoundInProgram.Contains(RustDeskWire.Query))
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                $"程序里找不到「{RustDeskWire.Query}」：RustDesk 改了本机 IPC，Snug 认不出远程（连接检测全部失效）");
        }

        return f.Connections switch
        {
            RustDeskCheckConnections.Count c => new RemoteCheckItem(
                RemoteCheckStatus.Ok,
                "会话信号",
                $"本机 IPC 问得到已授权的远程桌面连接数，Snug 按它判在场；此刻 {(c.Value == 0 ? "没人远程" : $"{c.Value} 个连接")}"),

            RustDeskCheckConnections.NotListening { Running: true } => new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                "RustDesk 开着，本机 IPC 却没人听：换了管道路径？Snug 认不出远程（连接检测全部失效）"),

            RustDeskCheckConnections.NotListening { Running: false } => new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "会话信号",
                "RustDesk 没在运行，本机 IPC 没核对到：打开 RustDesk 再跑"),

            RustDeskCheckConnections.AuthRejected ar => RustDeskLogLine.Phrases.All(p => f.FoundInProgram.Contains(p))
                ? new RemoteCheckItem(
                    RemoteCheckStatus.Info,
                    "会话信号",
                    $"本机 IPC 拒绝外部进程校验（{ar.Reason}），已自动退避并回退到被控端日志推流判在场")
                : new RemoteCheckItem(
                    RemoteCheckStatus.Fail,
                    "会话信号",
                    $"本机 IPC 拒绝外部进程校验（{ar.Reason}），且日志写法缺失，连接检测失效"),

            RustDeskCheckConnections.Unreadable u => new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                $"本机 IPC 问不到连接数（{u.Reason}），Snug 认不出远程"),

            _ => new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                "本机 IPC 状态未知")
        };
    }

    private static RemoteCheckItem EvaluatePhrases(RustDeskCheckFacts f)
    {
        var missing = RustDeskLogLine.Phrases.Where(p => !f.FoundInProgram.Contains(p)).ToArray();
        if (missing.Length > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "日志写法",
                $"程序里找不到 {string.Join("、", missing.Select(m => $"「{m}」"))}：日志改了写法，认推流屏和自检跟着失灵（判在场不受影响）");
        }
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "日志写法",
            $"认推流屏和自检要认的 {RustDeskLogLine.Phrases.Count} 段程序里都有");
    }

    private static RemoteCheckItem EvaluateSessions(
        IReadOnlyList<RustDeskLogLine>? lines,
        SnugLogDigest snug,
        RustDeskCheckFacts f)
    {
        if (lines is null)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "远程记录",
                "读不了 RustDesk 的日志目录，远程记录与推流屏无从核对");
        }

        var active = new HashSet<int>();
        DateTimeOffset? idleSince = null;
        var began = new List<DateTimeOffset>();
        foreach (var line in lines)
        {
            switch (line.Event)
            {
                case RustDeskLogEvent.StreamStarted s:
                    if (active.Count == 0 && (idleSince is null || line.Date - idleSince.Value > RestartGap))
                        began.Add(line.Date);
                    active.Add(s.Monitor);
                    break;

                case RustDeskLogEvent.StreamStopped s:
                    active.Remove(s.Monitor);
                    if (active.Count == 0)
                        idleSince = line.Date;
                    break;
            }
        }

        return RemoteCheck.Sessions(
            began,
            snug.Detections.Select(d => d.Timestamp).ToArray(),
            RustDeskRemote.Identity,
            eventLabel: "开推",
            affects: "认推流屏",
            retry: "用手机连一次",
            hours: f.Hours,
            timeZone: f.TimeZone);
    }

    private static RemoteCheckItem? EvaluateDisplays(
        IReadOnlyList<RustDeskLogLine> lines,
        SnugLogDigest snug,
        IReadOnlyDictionary<string, uint>? displayNameMap)
    {
        var seenIds = new List<uint>();
        var seenTokens = new List<string>();

        foreach (var line in lines)
        {
            if (line.Event is not RustDeskLogEvent.StreamDisplay sd)
                continue;

            uint? resolvedId = sd.DisplayId;
            if (resolvedId is null && sd.DeviceName is { } devName && displayNameMap is not null)
            {
                string? norm = RustDeskLogLine.NormalizeDeviceName(devName);
                if (norm is not null)
                {
                    if (displayNameMap.TryGetValue(devName, out uint exactId))
                        resolvedId = exactId;
                    else if (displayNameMap.TryGetValue(norm, out uint normId))
                        resolvedId = normId;
                    else
                    {
                        foreach (var kv in displayNameMap)
                        {
                            if (string.Equals(RustDeskLogLine.NormalizeDeviceName(kv.Key), norm, StringComparison.OrdinalIgnoreCase))
                            {
                                resolvedId = kv.Value;
                                break;
                            }
                        }
                    }
                }
            }

            if (resolvedId is { } id)
            {
                string label = $"#{id}" + (snug.SnugDisplays.Contains(id) ? "（Snug 的屏）" : string.Empty);
                if (!seenIds.Contains(id))
                {
                    seenIds.Add(id);
                    seenTokens.Add(label);
                }
            }
            else if (sd.DeviceName is { } rawName && !seenTokens.Contains(rawName, StringComparer.OrdinalIgnoreCase))
            {
                seenTokens.Add(rawName);
            }
        }

        if (seenTokens.Count == 0)
            return null;

        string list = string.Join("、", seenTokens);
        if (!seenIds.Any(snug.SnugDisplays.Contains))
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Info,
                "推流屏",
                $"RustDesk 推过 {list}；没推过 Snug 的屏，切到 Snug 的屏再跑一次才核对得了");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "推流屏",
            $"RustDesk 推过 {list}，屏号对得上");
    }

    private static RemoteCheckItem EvaluateServer(RustDeskCheckFacts f)
    {
        if (f.Config is null)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Info,
                "ID 服务器",
                "读不到 RustDesk 的配置，看不出设没设自建服务器");
        }

        if (!UsesOwnServer(f.Config))
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "ID 服务器",
                "没设自建 ID 服务器：Snug 只支持自建服务器，官方公共服务器国内基本连不上");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "ID 服务器",
            "设了自建 ID 服务器");
    }
}
