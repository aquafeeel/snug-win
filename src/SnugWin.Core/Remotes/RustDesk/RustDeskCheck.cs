using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.RustDesk;

public sealed record RustDeskCheckFacts(
    int Hours,
    DateTimeOffset Since,
    string? Version,
    IReadOnlyList<string> Programs,
    IReadOnlySet<string> FoundInProgram,
    IReadOnlyList<string> UnwritableLogDirectories,
    IReadOnlyList<IReadOnlyList<string>>? Log,
    IReadOnlyList<string> SnugLog,
    string? Config,
    IReadOnlyDictionary<string, uint>? DisplayNameMap = null,
    TimeZoneInfo? TimeZone = null);

/// <summary>
/// Compatibility self-check evaluator for RustDesk.
/// Verifies binary presence, injector naming, log-based session and display phrases,
/// log directory writability, self-hosted server configuration (presence check only, never storing
/// addresses/IDs), session correlation, and streamed displays.
/// Ported from upstream <c>RustDeskCheck.swift</c>.
/// </summary>
public static class RustDeskCheck
{
    public static readonly TimeSpan RestartGap = TimeSpan.FromSeconds(2);
    public const string ServerOption = "custom-rendezvous-server";

    public static IReadOnlyList<RemoteCheckItem> Evaluate(RustDeskCheckFacts f)
    {
        if (string.IsNullOrWhiteSpace(f.Version))
            return [RemoteCheck.NotInstalled(RustDeskRemote.Identity, RustDeskRemote.BundleId)];

        IReadOnlyList<RustDeskLogLine>? lines = f.Log is null
            ? null
            : RustDeskLogLine.Merged(
                f.Log
                    .Select(dirLines => (IReadOnlyList<RustDeskLogLine>)dirLines
                        .Select(RustDeskLogLine.Parse)
                        .Where(parsed => parsed is not null && parsed.Date >= f.Since)
                        .Select(parsed => parsed!)
                        .ToArray())
                    .ToArray());

        var snug = new SnugLogDigest(f.SnugLog, f.Since, RustDeskRemote.Identity.LogName, f.TimeZone);
        var items = new List<RemoteCheckItem>
        {
            RemoteCheck.Installed(RustDeskRemote.Identity, f.Version, RustDeskRemote.VerifiedVersion, $"最近 {f.Hours} 小时"),
            EvaluateInjector(f),
            EvaluateSessionSignal(f),
            EvaluateDisplaySignal(f),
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

    private static RemoteCheckItem EvaluateSessionSignal(RustDeskCheckFacts f)
    {
        var missing = RustDeskLogLine.SessionPhrases.Where(p => !f.FoundInProgram.Contains(p)).ToArray();
        if (missing.Length > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                $"程序里找不到 {string.Join("、", missing.Select(m => $"「{m}」"))}：日志改了写法，Snug 认不出远程（连接检测全部失效）");
        }

        if (f.UnwritableLogDirectories.Count > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                RustDeskRemote.UnwritableLogs(f.UnwritableLogDirectories));
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "会话信号",
            $"Snug 按被控端日志里的开推、停推判在场，要认的 {RustDeskLogLine.SessionPhrases.Count} 段程序里都有");
    }

    private static RemoteCheckItem EvaluateDisplaySignal(RustDeskCheckFacts f)
    {
        var missing = RustDeskLogLine.DisplayPhrases.Where(p => !f.FoundInProgram.Contains(p)).ToArray();
        if (missing.Length > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "认屏信号",
                $"程序里找不到 {string.Join("、", missing.Select(m => $"「{m}」"))}：认推流屏跟着失灵（判在场不受影响）");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "认屏信号",
            $"认推流屏要认的 {RustDeskLogLine.DisplayPhrases.Count} 段程序里都有");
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
                case RustDeskLogEvent.ServerStarted:
                    active.Clear();
                    idleSince = null;
                    break;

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
            withoutEvents: "这几次远程多半在回看起点之前就开始了（判在场就靠这几句，写法改了 Snug 也记不到连入），回看久一点再跑",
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
