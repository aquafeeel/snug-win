using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using SnugWin.Core.PhoneScreen;

namespace SnugWin.Core.Config;

public sealed record ScreenConfig
{
    public const int Limit = 4;
    public const string LegacyPhoneId = "00000000-0000-0000-0000-000000000001";

    [JsonPropertyName("id")]
    public string Id { get; init; } = Guid.NewGuid().ToString("D");

    [JsonPropertyName("orientation")]
    public ScreenOrientation Orientation { get; init; } = ScreenOrientation.Portrait;

    [JsonPropertyName("device")]
    public PhoneChoice Device { get; init; } = PhoneChoice.Standard;

    [JsonPropertyName("fixedNativePixels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(NativePixelsOptInConverter))]
    public bool FixedNativePixels { get; init; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; } = true;

    [JsonPropertyName("name")]
    public string Name { get; init; } = PhoneScreenSpec.Name;

    [JsonPropertyName("baseWidth")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BaseWidth { get; init; }

    [JsonPropertyName("behavior")]
    [JsonConverter(typeof(LenientScreenBehaviorConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScreenBehavior? Behavior { get; init; }

    [JsonIgnore]
    public ScreenBehavior EffectiveBehavior => Behavior ?? ScreenPlan.DefaultBehavior(Device.Kind);

    public ScreenResolution? Resolution =>
        FixedNativePixels && Device.Kind == DeviceKind.Phone && Orientation == ScreenOrientation.Portrait
            ? null
            : ScreenResolution.Create(Device, Orientation);

    public bool UsesDefaultResolution =>
        Resolution is not { } res || res.WidthFromStored(BaseWidth) == res.MinWidth;

    public string ResolutionLabel =>
        Resolution is not { } res || UsesDefaultResolution
            ? "默认"
            : res.SizeText(res.WidthFromStored(BaseWidth));

    /// <summary>
    /// Switches device model. Resets custom BaseWidth back to default only when the device actually changes;
    /// re-selecting the same model preserves the user's chosen resolution.
    /// </summary>
    public ScreenConfig WithDevice(PhoneChoice device)
    {
        if (Equals(device, Device)) return this;
        var nextOrientation = device.Kind == DeviceKind.Computer
            ? ScreenOrientation.Landscape
            : Orientation;
        return this with
        {
            Device = device,
            Orientation = nextOrientation,
            BaseWidth = null
        };
    }

    public ScreenConfig WithBehavior(ScreenBehavior behavior)
    {
        if (EffectiveBehavior == behavior) return this;
        return this with { Behavior = behavior };
    }

    public static ScreenConfig LegacyPhone(PhoneChoice phone, bool enabled = true) => new()
    {
        Id = LegacyPhoneId,
        Orientation = ScreenOrientation.Portrait,
        Device = phone with { Kind = DeviceKind.Phone },
        Enabled = enabled,
        Name = PhoneScreenSpec.Name
    };

    public static string SuggestedName(PhoneChoice device, ScreenOrientation orientation)
    {
        string baseName = device.Model ?? $"{device.Kind.DisplayName()}";
        if (orientation == device.Kind.UsualOrientation())
            return baseName;
        return $"{baseName} {orientation.DisplayName()}";
    }

    public ScreenConfig Sanitize()
    {
        var id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("D") : Id.Trim();
        var kind = Enum.IsDefined(Device.Kind) ? Device.Kind : DeviceKind.Phone;
        var screen = Device.Screen.IsValid ? Device.Screen : PhoneChoice.Standard.Screen;
        var orientation = kind == DeviceKind.Computer
            ? ScreenOrientation.Landscape
            : (Enum.IsDefined(Orientation) ? Orientation : kind.UsualOrientation());
        var name = string.IsNullOrWhiteSpace(Name)
            ? SuggestedName(Device with { Kind = kind, Screen = screen }, orientation)
            : Name.Trim();
        int? baseWidth = kind == DeviceKind.Computer || BaseWidth is <= 0 ? null : BaseWidth;
        return this with
        {
            Id = id,
            Orientation = orientation,
            Device = Device with { Kind = kind, Screen = screen },
            Name = name,
            BaseWidth = baseWidth
        };
    }
}

// A malformed opt-in must not quarantine the user's other screen settings.
internal sealed class NativePixelsOptInConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        bool enabled = reader.TokenType == JsonTokenType.True;
        reader.Skip();
        return enabled;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
        writer.WriteBooleanValue(value);
}
