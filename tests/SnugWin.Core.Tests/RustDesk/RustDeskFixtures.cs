using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Touch;

namespace SnugWin.Core.Tests.RustDesk;

internal static class RustDeskFixtures
{
    public sealed record Segment(string Name, IReadOnlyList<PointerEvent> Events);

    public static string FixturePath(string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "RustDesk", fileName);

    public static IReadOnlyList<string> LoadLogLines(string name)
    {
        string path = FixturePath(name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ? name : $"{name}.log");
        var text = File.ReadAllText(path, Encoding.UTF8);
        var result = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length > 0)
                result.Add(line);
        }
        return result;
    }

    public static IReadOnlyList<Segment> LoadRecording(string name)
    {
        var kinds = new Dictionary<string, PointerEventKind>(StringComparer.Ordinal)
        {
            ["move"] = PointerEventKind.Move,
            ["Ldown"] = PointerEventKind.LeftDown,
            ["Ldrag"] = PointerEventKind.LeftDrag,
            ["Lup"] = PointerEventKind.LeftUp,
            ["Rdown"] = PointerEventKind.RightDown,
            ["Rup"] = PointerEventKind.RightUp
        };

        var segments = new List<(string Name, List<PointerEvent> Events)> { (string.Empty, new List<PointerEvent>()) };
        foreach (string line in LoadLogLines(name))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                segments.Add((line[2..], new List<PointerEvent>()));
                continue;
            }

            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 3
                || !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double time)
                || !kinds.TryGetValue(fields[1], out var kind))
            {
                continue;
            }

            string coord = fields[2];
            if (!coord.StartsWith('(') || !coord.EndsWith(')'))
                throw new InvalidDataException($"Invalid coordinate token: {coord}");

            string[] xy = coord[1..^1].Split(',');
            if (xy.Length != 2
                || !double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
            {
                throw new InvalidDataException($"Invalid coordinate values: {coord}");
            }

            segments[^1].Events.Add(new PointerEvent(kind, new PointD(x, y), time));
        }

        var result = new List<Segment>();
        foreach (var (segName, evs) in segments)
        {
            if (evs.Count > 0 || !string.IsNullOrEmpty(segName))
                result.Add(new Segment(segName, evs));
        }
        return result;
    }
}

internal sealed class RustDeskRun
{
    public RustDeskTouch Touch { get; } = new();
    public List<TouchInput> Inputs { get; } = new();
    public List<PointerEvent> Ignored { get; } = new();
    public List<string> Problems { get; } = new();
    private TouchGrammar _grammar = new();

    public IReadOnlyList<TouchInputKind> Kinds => Inputs.ConvertAll(i => i.Kind);

    public void Feed(IEnumerable<PointerEvent> events)
    {
        foreach (var ev in events)
        {
            var n = Touch.Normalize(ev);
            Take(n.Before, synthesized: true);
            if (n.Current is { } current)
                Take([current], synthesized: false);
            else
                Ignored.Add(ev);
        }
    }

    private void Take(IEnumerable<TouchInput> next, bool synthesized)
    {
        foreach (var input in next)
        {
            Inputs.Add(input);
            if (_grammar.Check(input, synthesized) is { } problem)
                Problems.Add(problem);
        }
    }
}
