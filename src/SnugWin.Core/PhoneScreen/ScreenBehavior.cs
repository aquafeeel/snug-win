using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Controls how windows and touch gestures behave on a virtual screen.
/// </summary>
[JsonConverter(typeof(ScreenBehaviorConverter))]
public enum ScreenBehavior
{
    Touch,
    Desktop
}

/// <summary>
/// JSON converter for non-nullable <see cref="ScreenBehavior"/> values.
/// </summary>
public sealed class ScreenBehaviorConverter : JsonConverter<ScreenBehavior>
{
    public override ScreenBehavior Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            string.Equals(reader.GetString(), "desktop", StringComparison.OrdinalIgnoreCase))
        {
            return ScreenBehavior.Desktop;
        }

        if (reader.TokenType != JsonTokenType.String && reader.TokenType != JsonTokenType.Null)
        {
            reader.Skip();
        }

        return ScreenBehavior.Touch;
    }

    public override void Write(Utf8JsonWriter writer, ScreenBehavior value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value == ScreenBehavior.Touch ? "touch" : "desktop");
}

/// <summary>
/// Represents a single row in the Touch vs Desktop comparison table.
/// </summary>
public sealed record ModeComparisonRow(string Aspect, string Touch, string Desktop);

/// <summary>
/// Tolerant JSON converter for nullable <see cref="ScreenBehavior"/> values.
/// Unknown string values fall back to <c>null</c> (deferring to device-kind default)
/// instead of failing screen deserialization.
/// </summary>
public sealed class LenientScreenBehaviorConverter : JsonConverter<ScreenBehavior?>
{
    public override ScreenBehavior? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
            {
                var value = reader.GetString();
                if (string.Equals(value, "touch", StringComparison.OrdinalIgnoreCase))
                    return ScreenBehavior.Touch;
                if (string.Equals(value, "desktop", StringComparison.OrdinalIgnoreCase))
                    return ScreenBehavior.Desktop;
                return null;
            }
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, ScreenBehavior? value, JsonSerializerOptions options)
    {
        if (!value.HasValue)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value.Value == ScreenBehavior.Touch ? "touch" : "desktop");
    }
}

public static class ScreenBehaviorExtensions
{
    public static string WireName(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch ? "touch" : "desktop";

    public static string Title(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch ? "触摸" : "桌面";

    public static string ModeTitle(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch ? "触摸模式" : "桌面模式";

    public static string DefaultKinds(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch ? "手机、平板" : "电脑";

    public static string Summary(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch
            ? "单窗口铺满 · 触控手势 · 字号调节"
            : "多窗口排布 · 如同外接显示器";

    public static string Brief(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch
            ? $"单个窗口铺满，转换触控手势，{ZoomBook.AppKinds}可调整字号。适合用手指或触控笔操作"
            : "多个窗口自由排布，点按与拖动按鼠标处理，不调整字号。适合用键盘、鼠标或触控板操作";

    public const string DesktopZoomShortcut = "Ctrl + + / Ctrl + -";

    public const string DefaultsText = "手机、平板默认触摸，电脑默认桌面。";

    public static IReadOnlyList<ModeComparisonRow> Comparison { get; } =
    [
        new("适合", "用手指或触控笔直接操作，一次专注一个 App", "使用键盘、鼠标或触控板，同时查看多个窗口"),
        new("窗口", "单个窗口铺满整块屏幕", "多个窗口自由排布，保持原有大小"),
        new("操作", "单指滑动滚动 · 长按选择 · 长按松开右键", "点按与拖动按鼠标处理，不转换手势"),
        new("字号", $"{ZoomBook.AppKinds}可单独调整，手机上默认放大", $"不调整，可在 App 中按 {DesktopZoomShortcut} 缩放")
    ];

    public static IReadOnlyList<ModeComparisonRow> ComparisonFor(this ScreenBehavior behavior) =>
        behavior == ScreenBehavior.Touch ? TouchComparison : DesktopComparison;

    private static readonly IReadOnlyList<ModeComparisonRow> TouchComparison =
    [
        new("适合", "用手指或触控笔直接操作，一次专注一个 App", ""),
        new("窗口", "单个窗口铺满整块屏幕", ""),
        new("操作", "单指滑动滚动 · 长按选择 · 长按松开右键", ""),
        new("字号", $"{ZoomBook.AppKinds}可单独调整，手机上默认放大", "")
    ];

    private static readonly IReadOnlyList<ModeComparisonRow> DesktopComparison =
    [
        new("适合", "", "使用键盘、鼠标或触控板，同时查看多个窗口"),
        new("窗口", "", "多个窗口自由排布，保持原有大小"),
        new("操作", "", "点按与拖动按鼠标处理，不转换手势"),
        new("字号", "", $"不调整，可在 App 中按 {DesktopZoomShortcut} 缩放")
    ];
}
