using System.Collections.Generic;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.AskLink;

/// <summary>
/// AskLink (连连控) remote-control identity and capture characteristics.
/// </summary>
public static class AskLinkRemote
{
    public const string VerifiedVersion = "4.4.0";
    public const string MainProcess = "AskLink";

    public static readonly IReadOnlyList<string> ProcessNames =
    [
        "AskLink.exe",
        "AskLinkService.exe",
        "AskLinkServer.exe",
        "AskLinkHost.exe",
        "AskLinkDaemon.exe"
    ];

    public static readonly CaptureSource Capture = new(MainProcess, CaptureAudio.NoSeparateStream);

    /// <summary>
    /// AskLink viewport (full screen in both orientations; client hides status and navigation bars in-session).
    /// </summary>
    public static readonly RemoteViewport Viewport = RemoteViewport.FullScreen;

    /// <summary>
    /// AskLink enumerates displays once at connection time (PerConnection) and starts on the main display.
    /// In touch mode on mobile, single-finger swipe pans locally and hold-then-drag sends left-press/drag/up,
    /// which passes cleanly through DirectTouch to become momentum scrolling.
    /// </summary>
    public static readonly RemoteIdentity Identity = new(
        LogName: "AskLink",
        DisplayName: "连连控",
        ProcessNames: ProcessNames,
        ScreenDiscovery: ScreenDiscovery.PerConnection,
        OpensOnMainScreen: true,
        NormalizerFactory: null,
        Viewport: Viewport);
}
