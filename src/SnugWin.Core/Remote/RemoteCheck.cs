using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SnugWin.Core.Remote;

public enum RemoteCheckStatus
{
    Ok,
    Info,
    Warn,
    Fail
}

public sealed record RemoteCheckItem(
    RemoteCheckStatus Status,
    string Title,
    string Detail);

public sealed record SnugLogDetection(
    DateTimeOffset Timestamp,
    string Evidence);

/// <summary>
/// Extracts connection detections, session boundaries, controller names, and Snug virtual
/// display IDs from SnugWin logs for compatibility self-checks.
/// </summary>
public sealed class SnugLogDigest
{
    private const string UnnamedController = "读不到名字";

    public List<DateTimeOffset> SessionStarts { get; } = new();
    public List<DateTimeOffset> SessionEnds { get; } = new();
    public List<SnugLogDetection> Detections { get; } = new();
    public List<string> Controllers { get; } = new();
    public HashSet<uint> SnugDisplays { get; } = new();

    public SnugLogDigest(IEnumerable<string> lines, DateTimeOffset since, string remoteLogName, TimeZoneInfo? timeZone = null)
    {
        var effectiveZone = timeZone ?? TimeZoneInfo.Local;
        string? owner = null;
        foreach (string line in lines)
        {
            if (!TrySplitLine(line, since, effectiveZone, out var date, out string message))
                continue;

            var detection = ParseDetection(message);
            if (detection is { } det)
                owner = det.Remote;

            if (date < since)
                continue;

            if (detection is { } detInWindow)
            {
                if (string.Equals(detInWindow.Remote, remoteLogName, StringComparison.OrdinalIgnoreCase))
                    Detections.Add(new SnugLogDetection(date, detInWindow.Evidence));
            }
            else if (owner is null || string.Equals(owner, remoteLogName, StringComparison.OrdinalIgnoreCase))
            {
                Take(message, date);
            }

            NoteDisplays(message);
        }
    }

    public static IReadOnlyList<string> Recent(IEnumerable<string> lines, DateTimeOffset since, TimeZoneInfo? timeZone = null)
    {
        var effectiveZone = timeZone ?? TimeZoneInfo.Local;
        var result = new List<string>();
        bool keep = false;
        foreach (string line in lines)
        {
            if (TrySplitLine(line, since, effectiveZone, out var date, out _))
                keep = date >= since;
            if (keep)
                result.Add(line);
        }
        return result;
    }

    private void Take(string message, DateTimeOffset date)
    {
        if (message.StartsWith("会话：开始", StringComparison.Ordinal))
        {
            SessionStarts.Add(date);
            NoteControllers(ParseControllerList(message, "（控制端 "));
        }
        else if (message.StartsWith("会话：重连上", StringComparison.Ordinal))
        {
            NoteControllers(ParseControllerList(message, "（控制端 "));
        }
        else if (message.StartsWith("会话：控制端变为 ", StringComparison.Ordinal))
        {
            NoteControllers(ParseControllerList(message, "会话：控制端变为 "));
        }
        else if (message.StartsWith("会话：结束", StringComparison.Ordinal)
                 || message.StartsWith("会话：立即结束", StringComparison.Ordinal))
        {
            SessionEnds.Add(date);
        }
    }

    private void NoteDisplays(string message)
    {
        foreach (string marker in new[] { "放上屏 #", "已撤掉屏 #", "已撤掉手机屏 #", "撤掉的手机屏 #" })
        {
            if (TryReadTrailingUintAfter(message, marker, out uint id))
                SnugDisplays.Add(id);
        }

        foreach (string readyMarker in new[] { " 已就绪", " 已建好" })
        {
            int idx = message.IndexOf(readyMarker, StringComparison.Ordinal);
            if (idx > 0)
            {
                int hash = message.LastIndexOf('#', idx - 1);
                if (hash >= 0 && uint.TryParse(message.AsSpan(hash + 1, idx - hash - 1), out uint builtId))
                    SnugDisplays.Add(builtId);
            }
        }
    }

    private void NoteControllers(IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            if (!Controllers.Contains(name, StringComparer.Ordinal))
                Controllers.Add(name);
        }
    }

    private static IReadOnlyList<string> ParseControllerList(string message, string marker)
    {
        int idx = message.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return Array.Empty<string>();
        int start = idx + marker.Length;
        int end = message.IndexOf('）', start);
        string slice = end >= 0 ? message[start..end] : message[start..];
        return slice
            .Split('、', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => !string.Equals(n, UnnamedController, StringComparison.Ordinal))
            .ToArray();
    }

    private static (string Remote, string Evidence)? ParseDetection(string message)
    {
        const string prefix = "检测到 ";
        const string joinedMarker = " 连入（";
        const string tailMarker = " 距上次在场";
        if (!message.StartsWith(prefix, StringComparison.Ordinal))
            return null;

        int joinedIdx = message.IndexOf(joinedMarker, prefix.Length, StringComparison.Ordinal);
        if (joinedIdx < 0) return null;

        int evidenceStart = joinedIdx + joinedMarker.Length;
        int tailIdx = message.IndexOf(tailMarker, evidenceStart, StringComparison.Ordinal);
        if (tailIdx < 0) return null;

        string remote = message[prefix.Length..joinedIdx];
        string evidence = message[evidenceStart..tailIdx];
        return (remote, evidence);
    }

    private static bool TryReadTrailingUintAfter(string text, string marker, out uint value)
    {
        value = 0;
        int idx = text.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return false;
        int start = idx + marker.Length;
        int len = 0;
        while (start + len < text.Length && char.IsAsciiDigit(text[start + len]))
            len++;
        return len > 0 && uint.TryParse(text.AsSpan(start, len), out value);
    }

    private static bool TrySplitLine(
        string line,
        DateTimeOffset reference,
        TimeZoneInfo timeZone,
        out DateTimeOffset timestamp,
        out string message)
    {
        timestamp = default;
        message = string.Empty;
        if (string.IsNullOrEmpty(line) || line[0] != '[')
            return false;

        int close = line.IndexOf(']');
        if (close <= 1) return false;

        string stamp = line[1..close];
        if (DateTime.TryParseExact(
                stamp,
                ["yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var fullDate))
        {
            timestamp = new DateTimeOffset(fullDate, timeZone.GetUtcOffset(fullDate));
        }
        else if (TimeSpan.TryParseExact(stamp, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var tod))
        {
            timestamp = new DateTimeOffset(reference.Date + tod, reference.Offset);
        }
        else
        {
            return false;
        }

        int pos = close + 1;
        while (pos + 1 < line.Length && line[pos] == ' ' && line[pos + 1] == '[')
        {
            int tagClose = line.IndexOf(']', pos + 2);
            if (tagClose < 0) break;
            pos = tagClose + 1;
        }

        while (pos < line.Length && line[pos] == ' ')
            pos++;

        message = line[pos..];
        return true;
    }
}

public static class RemoteCheck
{
    public static readonly TimeSpan MatchWindow = TimeSpan.FromSeconds(15);
    public const int ListedMisses = 5;

    public static RemoteCheckItem NotInstalled(RemoteIdentity remote, string? identifier = null) =>
        new(
            RemoteCheckStatus.Fail,
            remote.DisplayName,
            string.IsNullOrWhiteSpace(identifier)
                ? "没装，其余各项无从核对"
                : $"没装（按 {identifier} 找不到），其余各项无从核对");

    public static RemoteCheckItem Installed(
        RemoteIdentity remote,
        string version,
        string verifiedVersion,
        string scopeWindow)
    {
        string note = string.Equals(version, verifiedVersion, StringComparison.OrdinalIgnoreCase)
            ? "即上次核对的版本"
            : $"上次核对的是 {verifiedVersion}";
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            remote.DisplayName,
            $"版本 {version}（{note}）；核对范围：{scopeWindow}");
    }

    public static RemoteCheckItem Sessions(
        IReadOnlyList<DateTimeOffset> began,
        IReadOnlyList<DateTimeOffset> detected,
        RemoteIdentity remote,
        string eventLabel,
        string affects,
        string retry,
        int hours,
        TimeZoneInfo? timeZone = null)
    {
        const string title = "远程记录";
        if (began.Count == 0)
        {
            return detected.Count == 0
                ? new RemoteCheckItem(
                    RemoteCheckStatus.Warn,
                    title,
                    $"最近 {hours} 小时没有远程，无从核对：{retry}再跑")
                : new RemoteCheckItem(
                    RemoteCheckStatus.Warn,
                    title,
                    $"Snug 记到 {detected.Count} 次连入，{remote.DisplayName} 日志里一次「{eventLabel}」都没有：日志写法可能改了（判在场不受影响，{affects}会受影响）");
        }

        var missed = began
            .Where(b => !detected.Any(d => (d - b).Duration() <= MatchWindow))
            .ToArray();
        string counts = $"{remote.DisplayName} {eventLabel} {began.Count} 次";
        if (missed.Length > 0)
        {
            var effectiveZone = timeZone ?? TimeZoneInfo.Local;
            string times = string.Join("、", missed.Take(ListedMisses).Select(t => FormatClock(t, effectiveZone)))
                + (missed.Length > ListedMisses ? " 等" : string.Empty);
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                title,
                $"{counts}，Snug 认出 {began.Count - missed.Length} 次；没认出的在 {times}：Snug 当时开着的话就是连接检测出了问题（对照取证材料里的 snug.log）");
        }

        return new RemoteCheckItem(RemoteCheckStatus.Ok, title, $"{counts}，Snug 都认出了");
    }

    public static int ExitCode(IEnumerable<RemoteCheckItem> items) =>
        items.Any(i => i.Status == RemoteCheckStatus.Fail) ? 1 : 0;

    public static string FormatClock(DateTimeOffset time) =>
        time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string FormatClock(DateTimeOffset time, TimeZoneInfo? timeZone)
    {
        var effective = timeZone ?? TimeZoneInfo.Local;
        return TimeZoneInfo.ConvertTime(time, effective).ToString("HH:mm", CultureInfo.InvariantCulture);
    }
}
