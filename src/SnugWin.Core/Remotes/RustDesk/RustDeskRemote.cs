using System;
using System.Collections.Generic;
using System.IO;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.RustDesk;

/// <summary>
/// RustDesk identity and observation builder (self-hosted ID / relay servers only;
/// verified against RustDesk 1.5.5, log format unchanged from 1.5.3).
/// Ported from upstream <c>RustDeskRemote.swift</c>.
/// </summary>
public static class RustDeskRemote
{
    public const string BundleId = "com.carriez.rustdesk";
    public const string VerifiedVersion = "1.5.5";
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

    public static string UnwritableLogs(IReadOnlyList<string> directories) =>
        $"{string.Join("、", directories)} 写不进（多半目录权限异常或被高权限创建）：RustDesk 记不了日志，SnugWin 认不出它的远程，挪开或修复该目录权限后再重开 RustDesk 即可";

    /// <summary>
    /// Builds a neutral observation from merged controlled-host log streams.
    /// Any active video stream establishes presence; unreadable or unwritable logs never report present.
    /// </summary>
    public static RemoteObservation Observation(RustDeskStreams streams, bool readable, uint? resolvedDisplay = null)
    {
        if (!readable)
        {
            return new RemoteObservation(
                Present: false,
                Controllers: Array.Empty<string>(),
                StreamedDisplay: null,
                Evidence: "日志读不到",
                UnreachableDisplays: null);
        }

        bool present = streams.Active.Count > 0;
        uint? shown = streams.Active.Count == 1 ? (resolvedDisplay ?? streams.Streamed) : null;
        string baseEvidence = $"推流={streams.Active.Count}路";
        string evidence = shown is { } d ? $"{baseEvidence} #{d}" : baseEvidence;
        return new RemoteObservation(
            Present: present,
            Controllers: Array.Empty<string>(),
            StreamedDisplay: shown,
            Evidence: evidence,
            UnreachableDisplays: null);
    }
}
