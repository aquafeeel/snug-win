using System;
using System.Collections.Generic;
using System.Globalization;
using SnugWin.Core.PhoneScreen;

namespace SnugWin.Core.Remotes.RustDesk;

public abstract record RustDeskLogEvent
{
    /// <summary>Primary IPC server listener started (<c>src/ipc.rs:776</c>); invalidates earlier streams.</summary>
    public sealed record ServerStarted : RustDeskLogEvent;
    public sealed record StreamStarted(int Monitor) : RustDeskLogEvent;
    public sealed record StreamStopped(int Monitor) : RustDeskLogEvent;
    public sealed record StreamDisplay(
        int Monitor,
        uint? DisplayId,
        string? DeviceName = null,
        RectD? Bounds = null) : RustDeskLogEvent;
}

/// <summary>
/// Parser for RustDesk controlled-host log lines (<c>RustDesk_rCURRENT.log</c> / <c>RustDesk_r*.log</c>).
/// Supports both upstream macOS integer display IDs (<c>name:123</c>) and Windows DXGI device names
/// (<c>name:\\.\DISPLAY2</c>) with optional <c>origin: (x, y), width=W, height=H</c> bounds.
/// Ported from upstream <c>RustDeskLogLine.swift</c>.
/// </summary>
public sealed record RustDeskLogLine(DateTimeOffset Date, RustDeskLogEvent Event)
{
    internal const string ServerStartedMarker = "Started ipc server at path: ";
    internal const string StreamStartedMarker = "new video service: monitor";
    internal const string StreamStoppedMarker = "stop video service: monitor";
    internal const string StreamDisplayMarker = "#displays=";
    internal const string DisplayNameMarker = ", name:";
    internal const string CurrentMonitorMarker = ", current=";

    public static readonly IReadOnlyList<string> SessionPhrases =
    [
        "new video service: ",
        "stop video service: ",
        "Started ipc",
        " server at path: "
    ];

    public static readonly IReadOnlyList<string> DisplayPhrases =
    [
        StreamDisplayMarker,
        CurrentMonitorMarker,
        DisplayNameMarker
    ];

    /// <summary>
    /// Merges multiple log streams chronologically while preserving intra-file line order
    /// (resilient to wall-clock steps backward; equal timestamps favor earlier lists).
    /// </summary>
    public static IReadOnlyList<RustDeskLogLine> Merged(IReadOnlyList<IReadOnlyList<RustDeskLogLine>> logs)
    {
        if (logs.Count == 0)
            return Array.Empty<RustDeskLogLine>();
        if (logs.Count == 1)
            return logs[0];

        int total = 0;
        foreach (var log in logs)
            total += log.Count;
        if (total == 0)
            return Array.Empty<RustDeskLogLine>();

        var result = new List<RustDeskLogLine>(total);
        var indices = new int[logs.Count];
        while (true)
        {
            int bestList = -1;
            DateTimeOffset bestDate = default;
            for (int i = 0; i < logs.Count; i++)
            {
                int idx = indices[i];
                var list = logs[i];
                if (idx >= list.Count)
                    continue;
                var d = list[idx].Date;
                if (bestList < 0 || d < bestDate)
                {
                    bestList = i;
                    bestDate = d;
                }
            }

            if (bestList < 0)
                break;

            result.Add(logs[bestList][indices[bestList]++]);
        }

        return result;
    }

    public static RustDeskLogLine? Parse(string? line) =>
        line is null ? null : Parse(line.AsSpan());

    public static RustDeskLogLine? Parse(ReadOnlySpan<char> line)
    {
        if (line.IsEmpty || line[0] != '[')
            return null;

        int close = line.IndexOf(']');
        if (close <= 1)
            return null;

        if (!TryParseTimestamp(line[1..close], out var date))
            return null;

        var rest = line[(close + 1)..];
        var ev = ParseEvent(rest);
        return ev is null ? null : new RustDeskLogLine(date, ev);
    }

    public static string? NormalizeDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        string trimmed = name.Trim();
        return trimmed.StartsWith(@"\\.\", StringComparison.Ordinal)
            ? trimmed[4..]
            : trimmed;
    }

    private static RustDeskLogEvent? ParseEvent(ReadOnlySpan<char> rest)
    {
        if (rest.Contains(ServerStartedMarker, StringComparison.Ordinal))
            return new RustDeskLogEvent.ServerStarted();

        if (TryParseNumberAfter(rest, StreamStartedMarker, out int startedMonitor))
            return new RustDeskLogEvent.StreamStarted(startedMonitor);

        if (TryParseNumberAfter(rest, StreamStoppedMarker, out int stoppedMonitor))
            return new RustDeskLogEvent.StreamStopped(stoppedMonitor);

        if (rest.Contains(StreamDisplayMarker, StringComparison.Ordinal)
            && TryParseNumberAfter(rest, CurrentMonitorMarker, out int monitor)
            && TryParseNameToken(rest, DisplayNameMarker, out var token))
        {
            var bounds = TryParseBounds(rest);
            if (IsAllAsciiDigits(token) && uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint displayId))
                return new RustDeskLogEvent.StreamDisplay(monitor, displayId, null, bounds);

            return new RustDeskLogEvent.StreamDisplay(monitor, null, token.ToString(), bounds);
        }

        return null;
    }

    private static bool TryParseNumberAfter(ReadOnlySpan<char> text, string marker, out int value)
    {
        value = 0;
        int idx = text.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
            return false;

        var after = text[(idx + marker.Length)..];
        int len = 0;
        while (len < after.Length && char.IsAsciiDigit(after[len]))
            len++;

        return len > 0 && int.TryParse(after[..len], NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseSignedInt(ReadOnlySpan<char> text, out int value, out int consumed)
    {
        value = 0;
        consumed = 0;
        int pos = 0;
        while (pos < text.Length && text[pos] == ' ')
            pos++;

        int signStart = pos;
        if (pos < text.Length && (text[pos] == '-' || text[pos] == '+'))
            pos++;

        int digitStart = pos;
        while (pos < text.Length && char.IsAsciiDigit(text[pos]))
            pos++;

        if (pos == digitStart)
            return false;

        if (!int.TryParse(text[signStart..pos], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return false;

        consumed = pos;
        return true;
    }

    private static RectD? TryParseBounds(ReadOnlySpan<char> rest)
    {
        int originIdx = rest.IndexOf("origin:", StringComparison.Ordinal);
        if (originIdx < 0)
            return null;

        var afterOrigin = rest[(originIdx + "origin:".Length)..];
        int openParen = afterOrigin.IndexOf('(');
        if (openParen < 0)
            return null;

        var inside = afterOrigin[(openParen + 1)..];
        if (!TryParseSignedInt(inside, out int x, out int c1))
            return null;

        var afterX = inside[c1..].TrimStart();
        if (afterX.IsEmpty || afterX[0] != ',')
            return null;

        var beforeY = afterX[1..];
        if (!TryParseSignedInt(beforeY, out int y, out int c2))
            return null;

        var afterY = beforeY[c2..].TrimStart();
        if (afterY.IsEmpty || afterY[0] != ')')
            return null;

        if (!TryParseNumberAfter(rest, "width=", out int width) || width <= 0)
            return null;
        if (!TryParseNumberAfter(rest, "height=", out int height) || height <= 0)
            return null;

        return new RectD(x, y, width, height);
    }

    private static bool TryParseNameToken(ReadOnlySpan<char> text, string marker, out ReadOnlySpan<char> token)
    {
        token = default;
        int idx = text.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
            return false;

        var after = text[(idx + marker.Length)..].TrimStart();
        int len = 0;
        while (len < after.Length && !char.IsWhiteSpace(after[len]) && after[len] != ',')
            len++;

        if (len == 0)
            return false;

        token = after[..len];
        return true;
    }

    private static bool IsAllAsciiDigits(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
            return false;
        foreach (char c in span)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }
        return true;
    }

    private static bool TryParseTimestamp(ReadOnlySpan<char> stamp, out DateTimeOffset timestamp)
    {
        timestamp = default;

        int sp1 = stamp.IndexOf(' ');
        if (sp1 <= 0) return false;
        var dateSpan = stamp[..sp1];

        var rem1 = stamp[(sp1 + 1)..];
        int sp2 = rem1.IndexOf(' ');
        if (sp2 <= 0) return false;
        var timeSpan = rem1[..sp2];
        var offsetSpan = rem1[(sp2 + 1)..];
        if (offsetSpan.IsEmpty || rem1[(sp2 + 1)..].Contains(' '))
            return false;

        // Date: yyyy-MM-dd
        int d1 = dateSpan.IndexOf('-');
        if (d1 <= 0) return false;
        int d2Rel = dateSpan[(d1 + 1)..].IndexOf('-');
        if (d2Rel <= 0) return false;
        int d2 = d1 + 1 + d2Rel;

        if (!int.TryParse(dateSpan[..d1], NumberStyles.None, CultureInfo.InvariantCulture, out int year)
            || !int.TryParse(dateSpan[(d1 + 1)..d2], NumberStyles.None, CultureInfo.InvariantCulture, out int month)
            || !int.TryParse(dateSpan[(d2 + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int day))
        {
            return false;
        }

        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        // Time: HH:mm:ss.frac
        int dot = timeSpan.IndexOf('.');
        if (dot <= 0 || dot == timeSpan.Length - 1) return false;
        var hmsSpan = timeSpan[..dot];
        var fracSpan = timeSpan[(dot + 1)..];
        if (!IsAllAsciiDigits(fracSpan)) return false;

        int c1 = hmsSpan.IndexOf(':');
        if (c1 <= 0) return false;
        int c2Rel = hmsSpan[(c1 + 1)..].IndexOf(':');
        if (c2Rel <= 0) return false;
        int c2 = c1 + 1 + c2Rel;

        if (!int.TryParse(hmsSpan[..c1], NumberStyles.None, CultureInfo.InvariantCulture, out int hour)
            || !int.TryParse(hmsSpan[(c1 + 1)..c2], NumberStyles.None, CultureInfo.InvariantCulture, out int minute)
            || !int.TryParse(hmsSpan[(c2 + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int second))
        {
            return false;
        }

        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 59)
            return false;

        if (!long.TryParse(fracSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long fracValue))
            return false;

        // Offset: ±HH:mm
        char signChar = offsetSpan[0];
        if (signChar != '+' && signChar != '-')
            return false;

        var offsetBody = offsetSpan[1..];
        int oc = offsetBody.IndexOf(':');
        if (oc <= 0) return false;

        if (!int.TryParse(offsetBody[..oc], NumberStyles.None, CultureInfo.InvariantCulture, out int offHour)
            || !int.TryParse(offsetBody[(oc + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int offMinute)
            || offHour > 14 || offMinute > 59)
        {
            return false;
        }

        var offset = new TimeSpan(offHour, offMinute, 0);
        if (signChar == '-')
            offset = -offset;
        if (offset < TimeSpan.FromHours(-14) || offset > TimeSpan.FromHours(14))
            return false;

        double fracSeconds = fracValue / Math.Pow(10, fracSpan.Length);
        long fracTicks = (long)Math.Round(fracSeconds * TimeSpan.TicksPerSecond);
        var dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).AddTicks(fracTicks);
        timestamp = new DateTimeOffset(dt, offset);
        return true;
    }
}
