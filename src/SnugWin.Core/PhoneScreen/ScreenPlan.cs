using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Config;
using SnugWin.Core.Remote;

namespace SnugWin.Core.PhoneScreen;

public sealed record ScreenWish(
    string Id,
    string Name,
    PhoneChoice Device,
    ScreenOrientation Orientation,
    ScreenFit Fit,
    ScreenBehavior Behavior,
    bool IsMain = false,
    bool Prepared = false)
{
    public bool IsTouch => Behavior == ScreenBehavior.Touch;
    public bool IsResident => IsMain || Prepared;
    public ZoomGroup ZoomGroup => Device.Kind.ZoomGroup();
}

public static class ScreenPlan
{
    public static ScreenBehavior DefaultBehavior(DeviceKind kind) =>
        kind.IsTouch() ? ScreenBehavior.Touch : ScreenBehavior.Desktop;

    public static ScreenBehavior BehaviorOf(DeviceKind kind) => DefaultBehavior(kind);

    public static ScreenBehavior BehaviorOf(ScreenConfig screen) =>
        screen.Behavior ?? DefaultBehavior(screen.Device.Kind);

    public static bool AdaptsToRemote(ScreenConfig screen) =>
        screen is not { FixedNativePixels: true, Device.Kind: DeviceKind.Phone, Orientation: ScreenOrientation.Portrait }
        && ScreenFit.FollowsViewport(screen.Device.Screen, screen.Device.Kind);

    public static ScreenFit FitOf(ScreenConfig screen, FitRemotes remotes) =>
        screen is { FixedNativePixels: true, Device.Kind: DeviceKind.Phone, Orientation: ScreenOrientation.Portrait }
            ? ScreenFit.FromNativePhone(screen.Device.Screen, remotes.ViewportFor(screen))
            : Fit(screen.Device, screen.Orientation, remotes.ViewportFor(screen), screen.BaseWidth);

    public static ScreenFit Fit(PhoneChoice device, ScreenOrientation orientation, RemoteViewport viewport, int? width = null) =>
        ScreenFit.FromDevice(device.Screen, device.Kind, orientation, viewport, width);

    public static ScreenResolution? ResolutionOf(ScreenConfig screen, FitRemotes remotes) =>
        screen is { FixedNativePixels: true, Device.Kind: DeviceKind.Phone, Orientation: ScreenOrientation.Portrait }
            ? null
            : ScreenResolution.Create(screen.Device, screen.Orientation, remotes.ViewportFor(screen));

    public static bool UsesDefaultResolution(ScreenConfig screen, FitRemotes remotes) =>
        ResolutionOf(screen, remotes) is not { } res || res.WidthFromStored(screen.BaseWidth) == res.MinWidth;

    public static string ResolutionLabel(ScreenConfig screen, FitRemotes remotes) =>
        ResolutionOf(screen, remotes) is not { } res || UsesDefaultResolution(screen, remotes)
            ? "默认"
            : res.SizeText(res.WidthFromStored(screen.BaseWidth));

    public static string SizeText(ScreenConfig screen, FitRemotes remotes)
    {
        var fit = FitOf(screen, remotes);
        var logical = fit.Size(fit.BaseWidth);
        return $"{(int)logical.Width} × {(int)logical.Height} 点";
    }

    /// <summary>
    /// Keep only the screens that suit the current controller during a remote session.
    /// Exempts resident screens (IsMain || Prepared) and non-remote standby so persistent
    /// and prepared screens are never torn down mid-session.
    /// </summary>
    public static IReadOnlyList<ScreenWish> ForController(IReadOnlyList<ScreenWish> wishes, bool wantsTouch, bool remote = true)
    {
        if (!remote || wishes.Count == 0) return wishes;
        return wishes.Where(w => w.IsResident || w.Device.Kind.IsTouch() == wantsTouch).ToList();
    }

    public static IReadOnlyList<ScreenWish> Wishes(
        AppConfig config,
        FitRemotes remotes,
        bool remote,
        bool preview = false)
    {
        bool prepared = config.KeepScreensReady && !preview;

        return config.EffectiveScreens()
            .Where(s => s.Enabled)
            .Take(ScreenConfig.Limit)
            .Where(s =>
            {
                bool isMain = string.Equals(s.Id, config.MainScreen, StringComparison.OrdinalIgnoreCase);
                return remote || preview || config.KeepScreensReady || isMain;
            })
            .Select(s =>
            {
                bool isMain = string.Equals(s.Id, config.MainScreen, StringComparison.OrdinalIgnoreCase);
                return new ScreenWish(
                    s.Id,
                    s.Name,
                    s.Device,
                    s.Orientation,
                    FitOf(s, remotes),
                    BehaviorOf(s),
                    IsMain: isMain,
                    Prepared: prepared);
            })
            .ToList();
    }
}
