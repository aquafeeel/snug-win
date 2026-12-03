namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Device tier that selects independent default zoom levels and zoom memory.
/// Computers switched to Touch mode share the Tablet tier.
/// </summary>
public enum ZoomGroup
{
    Phone,
    Tablet
}

/// <summary>
/// Per-group default zoom steps (each step equals one Ctrl + + press).
/// </summary>
public readonly record struct ZoomSteps(int Phone = ZoomSteps.DefaultPhone, int Tablet = ZoomSteps.DefaultTablet)
{
    public const int Min = 0;
    public const int Max = 4;
    public const int DefaultPhone = 2;
    public const int DefaultTablet = 0;

    public static readonly ZoomSteps Default = new(DefaultPhone, DefaultTablet);

    public int this[ZoomGroup group] => group == ZoomGroup.Phone ? Phone : Tablet;

    public ZoomSteps With(ZoomGroup group, int steps)
    {
        var clamped = Math.Clamp(steps, Min, Max);
        return group == ZoomGroup.Phone
            ? this with { Phone = clamped }
            : this with { Tablet = clamped };
    }

    public ZoomSteps Sanitize() =>
        new(Math.Clamp(Phone, Min, Max), Math.Clamp(Tablet, Min, Max));

    public static int SanitizeOne(int steps) => Math.Clamp(steps, Min, Max);
}

public static class ZoomGroupExtensions
{
    public static ZoomGroup ZoomGroup(this DeviceKind kind) =>
        kind == DeviceKind.Phone ? PhoneScreen.ZoomGroup.Phone : PhoneScreen.ZoomGroup.Tablet;

    public static string Title(this ZoomGroup group) =>
        group == PhoneScreen.ZoomGroup.Phone ? "手机" : "平板";
}
