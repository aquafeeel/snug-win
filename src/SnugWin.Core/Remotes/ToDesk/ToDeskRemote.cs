using System;
using System.Collections.Generic;
using System.IO;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.ToDesk;

/// <summary>
/// ToDesk remote-control identity and platform-specific session/capture metadata.
/// Upstream macOS baseline verified against ToDesk 5.5.0.0; local Windows binary inspected at 5.2.3.0.
/// Ported from upstream <c>ToDeskRemote.swift</c>.
/// </summary>
public static class ToDeskRemote
{
    public const string BundleId = "com.youqu.todesk.mac";
    /// <summary>Upstream macOS verified version; Windows 5.2.3.0 binary inspected locally.</summary>
    public const string VerifiedVersion = "5.5.0.0";
    public const string SessionProcess = "ToDesk_Session";
    public const string MainProcess = "ToDesk";
    public const string VideoSessionFlag = "--isVideoSession";

    public static readonly IReadOnlyList<string> ProcessNames =
    [
        "ToDesk.exe",
        "ToDesk_Session.exe",
        "ToDesk_Service.exe",
        "ToDesk_Session_Proxy.exe"
    ];

    public static readonly CaptureSource Capture = new(SessionProcess, CaptureAudio.NoSeparateStream);

    /// <summary>
    /// ToDesk mobile viewport insets (in device points):
    /// landscape phone reserves 62pt on the Dynamic Island/notch side;
    /// portrait phone keeps 0pt because phones taller than 2:1 clamp to 2:1 anyway;
    /// tablets use full screen (toolbar overlays picture; iPad untested upstream).
    /// </summary>
    public static readonly RemoteViewport Viewport = new(
        PhoneLandscape: new ViewportInsets(Horizontal: 62));

    /// <summary>
    /// ToDesk discovers displays anytime (<see cref="ScreenDiscovery.Anytime"/>), starts on the main display,
    /// and passes standard left-press/drag/up events through <c>DirectTouch</c>:
    /// mobile one-finger swipe pans locally; hold ~0.5s then drag becomes inertial scroll;
    /// long-press release sends nothing on iPhone or a click on Android (two-finger tap right-clicks).
    /// </summary>
    public static readonly RemoteIdentity Identity = new(
        LogName: "ToDesk",
        DisplayName: "ToDesk",
        ProcessNames: ProcessNames,
        ScreenDiscovery: ScreenDiscovery.Anytime,
        OpensOnMainScreen: true,
        NormalizerFactory: null,
        Viewport: Viewport);

    public static bool MatchesSessionExecutable(string? executablePath)
    {
        string? stem = ExtractFileStem(executablePath);
        return string.Equals(stem, SessionProcess, StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesWindowsHostExecutable(string? executablePath)
    {
        string? stem = ExtractFileStem(executablePath);
        return string.Equals(stem, MainProcess, StringComparison.OrdinalIgnoreCase)
               || string.Equals(stem, SessionProcess, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true when a process command line carries <c>--isVideoSession</c> without an explicit
    /// <c>=false</c> or <c>=0</c> value (verified in Windows ToDesk 5.2.3.0 <c>ToDesk.exe</c> strings).
    /// </summary>
    public static bool IsVideoSessionCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return false;

        int idx = commandLine.IndexOf(VideoSessionFlag, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            int afterIdx = idx + VideoSessionFlag.Length;
            bool validStart = idx == 0 || char.IsWhiteSpace(commandLine[idx - 1]) || commandLine[idx - 1] == '"';
            if (validStart)
            {
                if (afterIdx == commandLine.Length || char.IsWhiteSpace(commandLine[afterIdx]) || commandLine[afterIdx] == '"')
                    return true;

                if (commandLine[afterIdx] == '=')
                {
                    int valStart = afterIdx + 1;
                    int valEnd = valStart;
                    while (valEnd < commandLine.Length && !char.IsWhiteSpace(commandLine[valEnd]) && commandLine[valEnd] != '"')
                        valEnd++;

                    var val = commandLine.AsSpan(valStart, valEnd - valStart);
                    return !val.Equals("false", StringComparison.OrdinalIgnoreCase)
                           && !val.Equals("0", StringComparison.Ordinal);
                }
            }

            idx = commandLine.IndexOf(VideoSessionFlag, afterIdx, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string? ExtractFileStem(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return null;

        string normalized = executablePath.Replace('\\', '/');
        string fileName = Path.GetFileName(normalized);
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            fileName = fileName[..^4];

        return fileName;
    }
}
