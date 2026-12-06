using SnugWin.Core.PhoneScreen;

namespace SnugWin.Core.Remote;

/// <summary>
/// Total horizontal and vertical points reserved by a remote client on a touch device
/// (toolbars, status bar, dynamic island/safe-area bars, etc.).
/// </summary>
public readonly record struct ViewportInsets(double Horizontal = 0, double Vertical = 0)
{
    public static readonly ViewportInsets None = default;
}

/// <summary>
/// Area a remote client reserves for chrome/safe-areas on touch devices (in device points).
/// Declared per remote on <see cref="RemoteIdentity.Viewport"/>; computer displays ignore it
/// and mirror their own bounds.
/// </summary>
public readonly record struct RemoteViewport(
    ViewportInsets PhonePortrait = default,
    ViewportInsets PhoneLandscape = default,
    ViewportInsets TabletPortrait = default,
    ViewportInsets TabletLandscape = default)
{
    public static readonly RemoteViewport FullScreen = default;

    public ViewportInsets Insets(DeviceKind kind, ScreenOrientation orientation) => (kind, orientation) switch
    {
        (DeviceKind.Phone, ScreenOrientation.Portrait) => PhonePortrait,
        (DeviceKind.Phone, ScreenOrientation.Landscape) => PhoneLandscape,
        (DeviceKind.Tablet, ScreenOrientation.Portrait) => TabletPortrait,
        (DeviceKind.Tablet, ScreenOrientation.Landscape) => TabletLandscape,
        _ => ViewportInsets.None
    };
}
