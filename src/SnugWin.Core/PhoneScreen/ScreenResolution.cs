using System;
using SnugWin.Core.Remote;

namespace SnugWin.Core.PhoneScreen;

public enum ResolutionClarityKind
{
    Soft,
    Sharpest,
    Beyond
}

public readonly record struct ResolutionClarity(ResolutionClarityKind Kind, int Percent = 100)
{
    public bool IsSharp => Kind != ResolutionClarityKind.Soft;

    public string Text => Kind switch
    {
        ResolutionClarityKind.Soft => $"画面略软 · 像素为屏幕的 {Percent}%",
        ResolutionClarityKind.Sharpest => "最清晰 · 像素与屏幕一致",
        _ => "最清晰 · 继续右移仅增加显示空间"
    };

    public string ShortText => Kind == ResolutionClarityKind.Soft ? "画面略软" : "最清晰";
}

/// <summary>
/// Adjustable resolution range and clarity model for phone and tablet screens (upstream Snug v2.10.0 #54, #66).
/// Computer screens mirror their own resolution and return null from <see cref="Create"/>.
/// </summary>
public sealed record ScreenResolution
{
    private readonly ScreenFit _standard;

    /// <summary>Minimum (default) logical width in points.</summary>
    public int MinWidth { get; }

    /// <summary>Maximum selectable logical width in points.</summary>
    public int MaxWidth { get; }

    /// <summary>The logical width where 2x streamed pixels match the controlling device's screen, if within (MinWidth, MaxWidth].</summary>
    public int? Sharpest { get; }

    /// <summary>Controlling device's pixel count across this screen's width, or null when unknown (e.g. aspect-ratio only).</summary>
    public int? Pixels { get; }

    public double Ratio => _standard.Ratio;
    public ScreenOrientation Orientation => _standard.Orientation;
    public DeviceKind Kind => _standard.Kind;

    private ScreenResolution(int minWidth, int maxWidth, int? sharpest, int? pixels, ScreenFit standard)
    {
        MinWidth = minWidth;
        MaxWidth = maxWidth;
        Sharpest = sharpest;
        Pixels = pixels;
        _standard = standard;
    }

    /// <summary>Returns null for computer screens (which mirror their native resolution).</summary>
    public static ScreenResolution? Create(PhoneChoice device, ScreenOrientation orientation, RemoteViewport viewport)
    {
        if (!device.Kind.IsTouch()) return null;
        var standard = ScreenFit.FromDevice(device.Screen, device.Kind, orientation, viewport);
        int min = standard.BaseWidth;
        int max = standard.Widths.Count > 0 ? standard.Widths[^1] : standard.BaseWidth;
        var held = ScreenFit.Held(device.Screen, device.Kind, orientation);
        var area = ScreenFit.Area(device.Screen, device.Kind, orientation, viewport);
        double pixelsPerPoint = device.Screen.Width / Math.Min(held.Width, held.Height);
        int across = (int)Math.Round(Math.Min(area.Width, area.Height / standard.Ratio) * pixelsPerPoint, MidpointRounding.AwayFromZero);
        int half = across / 2;
        int? pixels = half >= min ? across : null;
        int? sharpest = min < half && half <= max ? half : null;
        return new ScreenResolution(min, max, sharpest, pixels, standard);
    }

    public SizeD Size(int width) => _standard.Size(width);

    public (int PixelWidth, int PixelHeight) PixelSize(int width) => _standard.PixelSize(width);

    public ResolutionClarity? ClarityAt(int width)
    {
        if (Pixels is not { } px) return null;
        int doubled = width * 2;
        if (Math.Abs(doubled - px) <= 1)
            return new ResolutionClarity(ResolutionClarityKind.Sharpest);
        return doubled < px
            ? new ResolutionClarity(ResolutionClarityKind.Soft, doubled * 100 / px)
            : new ResolutionClarity(ResolutionClarityKind.Beyond);
    }

    /// <summary>
    /// Snaps a continuous slider value onto ScreenFit.Step increments starting at MinWidth,
    /// magnetically snapping to Sharpest while keeping both endpoints reachable.
    /// </summary>
    public int Snapped(double value)
    {
        int lower = MinWidth;
        int upper = MaxWidth;
        double step = ScreenFit.Step;
        if (value <= lower) return lower;
        if (value >= upper) return upper;
        int grid = Math.Clamp(
            lower + (int)Math.Round((value - lower) / step, MidpointRounding.AwayFromZero) * ScreenFit.Step,
            lower,
            upper);
        if (Sharpest is { } s && (Math.Abs(value - s) < step || Math.Abs(grid - s) < ScreenFit.Step))
            return s;
        return grid;
    }

    /// <summary>Steps up or down by one discrete notch, skipping over magnetic snap traps.</summary>
    public int Stepped(int width, bool up)
    {
        double step = up ? ScreenFit.Step : -ScreenFit.Step;
        int next = Snapped(width + step);
        return next != width ? next : Snapped(width + 2 * step);
    }

    /// <summary>Value to persist in config: null represents default width.</summary>
    public int? Stored(int width) => width == MinWidth ? null : width;

    /// <summary>Resolves a stored config value into a valid width within [MinWidth, MaxWidth].</summary>
    public int WidthFromStored(int? stored) => Math.Clamp(stored ?? MinWidth, MinWidth, MaxWidth);

    public string SizeText(int width)
    {
        var s = Size(width);
        return $"{(int)s.Width} × {(int)s.Height} 点";
    }

    public string Readout(int width) =>
        SizeText(width) + (width == MinWidth ? "（默认）" : string.Empty);

    public bool Equals(ScreenResolution? other) =>
        other is not null
        && MinWidth == other.MinWidth
        && MaxWidth == other.MaxWidth
        && Sharpest == other.Sharpest
        && Pixels == other.Pixels
        && _standard.Equals(other._standard);

    public override int GetHashCode() => HashCode.Combine(MinWidth, MaxWidth, Sharpest, Pixels, _standard);
}
