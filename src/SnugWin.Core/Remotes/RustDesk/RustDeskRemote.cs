using System;
using System.Collections.Generic;
using System.IO;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.RustDesk;

/// <summary>
/// RustDesk identity and observation builder (self-hosted ID / relay servers only;
/// verified against RustDesk 1.5.3). Ported from upstream <c>RustDeskRemote.swift</c>.
/// </summary>
public static class RustDeskRemote
{
    public const string BundleId = "com.carriez.rustdesk";
    public const string VerifiedVersion = "1.5.3";
    public const string InjectorProcess = "RustDesk";

    public static readonly IReadOnlyList<string> ProcessNames =
    [
        "rustdesk.exe"
    ];

    /// <summary>
    /// RustDesk 1.5.3 viewport insets (in device points, CanvasModel.getSize):
    /// landscape phone leaves ~62pt horizontal safe areas on each side; portrait phones taller than 2:1
    /// clamp to 2:1 regardless of top safe-area inset; tablets use full screen (toolbar overlays picture).
    /// </summary>
    public static readonly RemoteViewport Viewport = new(
        PhoneLandscape: new ViewportInsets(Horizontal: 2 * 62));

    public static readonly RemoteIdentity Identity = new(
        LogName: "RustDesk",
        DisplayName: "RustDesk",
        ProcessNames: ProcessNames,
        ScreenDiscovery: ScreenDiscovery.Anytime,
        OpensOnMainScreen: true,
        NormalizerFactory: static () => new RustDeskTouch(),
        Viewport: Viewport);

    public static bool MatchesInjectorExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return false;

        string normalized = executablePath.Replace('\\', '/');
        string fileName = Path.GetFileName(normalized);
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            fileName = fileName[..^4];

        return string.Equals(fileName, InjectorProcess, StringComparison.OrdinalIgnoreCase);
    }

    public static RemoteObservation Observation(int? connections, uint? streamed)
    {
        bool present = (connections ?? 0) > 0;
        uint? shown = present ? streamed : null;
        string countText = connections is { } c ? $"桌面连接={c}" : "桌面连接=读不到";
        string evidence = shown is { } d ? $"{countText} 推流=#{d}" : countText;
        return new RemoteObservation(
            Present: present,
            Controllers: Array.Empty<string>(),
            StreamedDisplay: shown,
            Evidence: evidence,
            UnreachableDisplays: null);
    }

    /// <summary>
    /// Fallback observation used on Windows RustDesk 1.5.3+ when the named-pipe server rejects
    /// external client executables (<c>authorize_windows_main_ipc_connection</c>), deriving session
    /// presence from active <see cref="RustDeskStreams"/> tracked in controlled-host logs.
    /// </summary>
    public static RemoteObservation ObservationFromStreams(int activeStreams, uint? streamed)
    {
        bool present = activeStreams > 0;
        uint? shown = present ? streamed : null;
        string baseEvidence = $"日志推流={activeStreams}（IPC已退避）";
        string evidence = shown is { } d ? $"{baseEvidence} 推流=#{d}" : baseEvidence;
        return new RemoteObservation(
            Present: present,
            Controllers: Array.Empty<string>(),
            StreamedDisplay: shown,
            Evidence: evidence,
            UnreachableDisplays: null);
    }
}
