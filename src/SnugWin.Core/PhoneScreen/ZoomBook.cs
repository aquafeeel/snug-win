using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SnugWin.Core.PhoneScreen;

public enum ZoomScope
{
    LiveWindow,
    RestoredWindow,
    Workspace,
    App
}

public sealed class ZoomBook
{
    public const int MinSteps = -4;
    public const int MaxSteps = 8;

    /// <summary>
    /// Human-readable category name for all zoomable apps, shared with UI copy
    /// and pinned against <see cref="ZoomableApps"/> in unit tests.
    /// </summary>
    public const string AppKinds = "终端与代码编辑器";

    /// <summary>
    /// Windows apps supporting Ctrl+= / Ctrl+- zoom (matched by lowercase executable / app ID).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, ZoomScope> ZoomableApps =
        new Dictionary<string, ZoomScope>(StringComparer.OrdinalIgnoreCase)
        {
            ["WindowsTerminal.exe"] = ZoomScope.LiveWindow,
            ["wt.exe"] = ZoomScope.LiveWindow,
            ["wezterm-gui.exe"] = ZoomScope.LiveWindow,
            ["alacritty.exe"] = ZoomScope.LiveWindow,
            ["mintty.exe"] = ZoomScope.LiveWindow,
            ["Code.exe"] = ZoomScope.Workspace,
            ["Code - Insiders.exe"] = ZoomScope.Workspace,
            ["Cursor.exe"] = ZoomScope.Workspace,
            ["Windsurf.exe"] = ZoomScope.Workspace,
            ["Zed.exe"] = ZoomScope.App,
        };

    private Dictionary<string, int> _remembered = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _tablet = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("remembered")]
    public Dictionary<string, int> Remembered
    {
        get => _remembered;
        set => _remembered = value is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(value, StringComparer.OrdinalIgnoreCase);
    }

    [JsonPropertyName("tablet")]
    public Dictionary<string, int> Tablet
    {
        get => _tablet;
        set => _tablet = value is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(value, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsZoomable(string? appId) => ScopeOf(appId) is not null;

    public static ZoomScope? ScopeOf(string? appId) =>
        appId is not null && ZoomableApps.TryGetValue(appId, out var scope) ? scope : null;

    public int StepsFor(string? appId, int defaultSteps) =>
        StepsFor(appId, ZoomGroup.Phone, new ZoomSteps(Phone: defaultSteps));

    public int StepsFor(string? appId, ZoomGroup group, ZoomSteps defaults)
    {
        if (appId is null || !IsZoomable(appId)) return 0;
        var bucket = BucketFor(group);
        int raw = bucket.TryGetValue(appId, out int v) ? v : defaults[group];
        return raw.Clamp(MinSteps, MaxSteps);
    }

    public void Remember(int steps, string appId) => Remember(steps, appId, ZoomGroup.Phone);

    public void Remember(int steps, string appId, ZoomGroup group)
    {
        BucketFor(group)[appId] = steps.Clamp(MinSteps, MaxSteps);
    }

    public bool Forget(ZoomGroup group)
    {
        var bucket = BucketFor(group);
        if (bucket.Count == 0) return false;
        bucket.Clear();
        return true;
    }

    public void ForgetAll()
    {
        Remembered.Clear();
        Tablet.Clear();
    }

    private Dictionary<string, int> BucketFor(ZoomGroup group) =>
        group == ZoomGroup.Phone ? Remembered : Tablet;
}
