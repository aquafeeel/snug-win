namespace SnugWin.Core.PhoneScreen;

public sealed record DisplayDrift(
    IReadOnlyDictionary<uint, PointD> Moves,
    IReadOnlyList<uint> Yielded)
{
    public static readonly DisplayDrift Empty = new(
        new Dictionary<uint, PointD>(),
        Array.Empty<uint>());
}

/// <summary>
/// Pure relative display layout restoration and window-following math ported from upstream v2.14.1.
/// </summary>
public static class ScreenSet
{
    /// <summary>
    /// Computes which non-Snug displays drifted out of their relative layout and should move back,
    /// skipping any move that would overlap another display or an active Snug display.
    /// </summary>
    public static DisplayDrift Drift(
        IReadOnlyList<OtherDisplay> was,
        IReadOnlyList<OtherDisplay> now,
        IReadOnlyList<RectD> snug)
    {
        var current = new Dictionary<uint, RectD>();
        foreach (var d in now)
        {
            if (d.Bounds.Width > 0 && d.Bounds.Height > 0)
                current.TryAdd(d.DisplayId, d.Bounds);
        }

        var before = new Dictionary<uint, RectD>();
        uint? zeroAnchor = null;
        foreach (var d in was)
        {
            if (d.Bounds.Width <= 0 || d.Bounds.Height <= 0 || !current.ContainsKey(d.DisplayId))
                continue;
            if (before.TryAdd(d.DisplayId, d.Bounds) && zeroAnchor is null && d.Bounds.Origin == PointD.Zero)
                zeroAnchor = d.DisplayId;
        }

        if (before.Count <= 1)
            return DisplayDrift.Empty;

        uint anchor = zeroAnchor ?? before.Keys.Min();
        if (!before.TryGetValue(anchor, out var from) || !current.TryGetValue(anchor, out var to))
            return DisplayDrift.Empty;

        double dx = to.MinX - from.MinX;
        double dy = to.MinY - from.MinY;

        var targets = new Dictionary<uint, RectD>();
        foreach (var (id, rect) in before)
        {
            if (id == anchor) continue;
            var target = rect.OffsetBy(dx, dy);
            if (current[id].Origin != target.Origin)
                targets[id] = target;
        }

        var yielded = new List<uint>();
        while (true)
        {
            uint? blocked = null;
            foreach (var (id, target) in targets.OrderBy(kv => kv.Key))
            {
                bool hits = false;
                foreach (var kv in current)
                {
                    if (kv.Key != id && !targets.ContainsKey(kv.Key) && Overlaps(kv.Value, target))
                    {
                        hits = true;
                        break;
                    }
                }
                if (!hits)
                {
                    foreach (var kv in targets)
                    {
                        if (kv.Key != id && Overlaps(kv.Value, target))
                        {
                            hits = true;
                            break;
                        }
                    }
                }
                if (!hits)
                {
                    foreach (var s in snug)
                    {
                        if (s.Width > 0 && s.Height > 0 && Overlaps(s, target))
                        {
                            hits = true;
                            break;
                        }
                    }
                }
                if (hits)
                {
                    blocked = id;
                    break;
                }
            }

            if (blocked is not { } b) break;
            targets.Remove(b);
            yielded.Add(b);
        }

        return new DisplayDrift(
            targets.ToDictionary(kv => kv.Key, kv => kv.Value.Origin),
            yielded);
    }

    public static bool Overlaps(RectD a, RectD b)
    {
        double left = Math.Max(a.MinX, b.MinX);
        double right = Math.Min(a.MaxX, b.MaxX);
        double top = Math.Max(a.MinY, b.MinY);
        double bottom = Math.Min(a.MaxY, b.MaxY);
        return right > left && bottom > top;
    }

    /// <summary>
    /// Shifts remembered window frames by the translation of the display that held their center.
    /// </summary>
    public static Dictionary<WindowKey, RectD> Following(
        IReadOnlyDictionary<WindowKey, RectD> windows,
        IReadOnlyDictionary<uint, RectD> from,
        IReadOnlyDictionary<uint, RectD> to)
    {
        var moved = new List<(RectD Was, double Dx, double Dy)>();
        foreach (var (id, was) in from)
        {
            if (was.Width <= 0 || was.Height <= 0) continue;
            if (!to.TryGetValue(id, out var now) || now.Origin == was.Origin) continue;
            moved.Add((was, now.MinX - was.MinX, now.MinY - was.MinY));
        }

        if (moved.Count == 0)
            return new Dictionary<WindowKey, RectD>(windows);

        var result = new Dictionary<WindowKey, RectD>(windows.Count);
        foreach (var (key, frame) in windows)
        {
            var center = frame.Center;
            bool shifted = false;
            foreach (var (was, dx, dy) in moved)
            {
                if (center.X >= was.MinX && center.X < was.MaxX &&
                    center.Y >= was.MinY && center.Y < was.MaxY)
                {
                    result[key] = frame.OffsetBy(dx, dy);
                    shifted = true;
                    break;
                }
            }
            if (!shifted)
                result[key] = frame;
        }

        return result;
    }
}
