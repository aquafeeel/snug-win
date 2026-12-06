using System;
using System.Collections.Generic;
using System.IO;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.CrossDesk;

/// <summary>
/// CrossDesk identity and observation builder.
/// Presence on Windows is driven by <c>crossdesk.log</c>'s symmetric power-inhibitor lifecycle
/// (<see cref="CrossDeskLogEvent.SharingBegan"/> / <see cref="CrossDeskLogEvent.SharingEnded"/>)
/// gated by live CrossDesk process presence, because Windows offers no unprivileged API
/// to query per-process power requests without spawning elevated <c>powercfg</c>.
/// </summary>
public static class CrossDeskRemote
{
    public const string BundleId = "cn.crossdesk.app";
    public const string VerifiedVersion = "v1.7.8-1-20261201";
    public static readonly int[] MinimumVersion = [1, 7, 8];
    public const string InjectorProcess = "CrossDesk";
    public const string SharingAssertion = "CrossDesk is sharing the desktop";

    public static readonly IReadOnlyList<string> ProcessNames =
    [
        "CrossDesk.exe",
        "crossdesk_service.exe",
        "crossdesk_session_helper.exe",
        "crossdesk_privacy_cursor_helper.exe",
        "crossdesk_updater.exe"
    ];

    /// <summary>
    /// CrossDesk 1.7.8+ viewport insets (in device points):
    /// portrait phone only leaves top safe area, so >2:1 phones still clamp to 2:1 (no explicit inset);
    /// landscape phone leaves ~62pt horizontal safe areas on each side;
    /// tablets leave 24pt top status bar + 20pt bottom home indicator in both orientations.
    /// </summary>
    public static readonly RemoteViewport Viewport = new(
        PhoneLandscape: new ViewportInsets(Horizontal: 2 * 62),
        TabletPortrait: new ViewportInsets(Vertical: 24 + 20),
        TabletLandscape: new ViewportInsets(Vertical: 24 + 20));

    public static readonly RemoteIdentity Identity = new(
        LogName: "CrossDesk",
        DisplayName: "CrossDesk",
        ProcessNames: ProcessNames,
        ScreenDiscovery: ScreenDiscovery.PerConnection,
        OpensOnMainScreen: false,
        NormalizerFactory: static () => new CrossDeskTouch(),
        Viewport: Viewport);

    /// <summary>
    /// Returns whether the supplied CrossDesk version string supports idle display re-listing
    /// (<c>&gt;= 1.7.8</c>); <c>null</c> if the version cannot be parsed.
    /// </summary>
    public static bool? RelistsWhenIdle(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;

        int i = 0;
        while (i < version.Length && !char.IsAsciiDigit(version[i]))
            i++;

        int start = i;
        while (i < version.Length && (char.IsAsciiDigit(version[i]) || version[i] == '.'))
            i++;

        if (i <= start)
            return null;

        var rawParts = version[start..i].Split('.', StringSplitOptions.RemoveEmptyEntries);
        var numbers = new List<int>(rawParts.Length);
        foreach (string part in rawParts)
        {
            if (int.TryParse(part, out int num))
                numbers.Add(num);
        }

        if (numbers.Count < MinimumVersion.Length)
            return null;

        int max = Math.Max(numbers.Count, MinimumVersion.Length);
        for (int k = 0; k < max; k++)
        {
            int a = k < numbers.Count ? numbers[k] : 0;
            int b = k < MinimumVersion.Length ? MinimumVersion[k] : 0;
            if (a != b)
                return a > b;
        }
        return true;
    }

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

    public static RemoteObservation Observation(
        bool running,
        bool sharing,
        IReadOnlySet<uint>? unreachable = null,
        string? slotSummary = null,
        bool logReadable = true)
    {
        bool present = running && sharing;
        string state = !running
            ? "CrossDesk进程=未运行"
            : !logReadable
                ? "CrossDesk日志=读不到"
                : sharing
                    ? "共享抑制=有"
                    : "共享抑制=无";
        string evidence = string.IsNullOrEmpty(slotSummary) ? state : $"{state} 槽位=[{slotSummary}]";

        // Report unreachable displays only while actively sharing: once idle, CrossDesk 1.7.8+
        // automatically re-lists online displays, and reporting when idle triggers spurious reconnect prompts.
        return new RemoteObservation(
            Present: present,
            Controllers: Array.Empty<string>(),
            StreamedDisplay: null,
            Evidence: evidence,
            UnreachableDisplays: present ? unreachable : null);
    }
}

/// <summary>
/// Guardrails for silent idle auto-restart when CrossDesk cannot see newly created virtual screens:
/// waits for screen stabilization (debounce), never restarts during an active remote episode,
/// enforces a cooldown, and caps consecutive retries until unseen state clears or screen set changes.
/// </summary>
public sealed class IdleAutoRestartPolicy
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(2.5);
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(45);
    public const int DefaultMaxAttempts = 2;

    private readonly TimeSpan _debounce;
    private readonly TimeSpan _cooldown;
    private readonly int _maxAttempts;

    private DateTimeOffset? _unseenSince;
    private DateTimeOffset _lastAttemptAt = DateTimeOffset.MinValue;
    private string _lastScreenSignature = string.Empty;
    private int _attempts;

    public IdleAutoRestartPolicy(
        TimeSpan? debounce = null,
        TimeSpan? cooldown = null,
        int maxAttempts = DefaultMaxAttempts)
    {
        _debounce = debounce ?? DefaultDebounce;
        _cooldown = cooldown ?? DefaultCooldown;
        _maxAttempts = Math.Max(1, maxAttempts);
    }

    public int Attempts => _attempts;

    public bool ShouldRestart(
        DateTimeOffset now,
        bool enabled,
        bool elevated,
        bool unseenCrossDesk,
        bool anyRemoteActive,
        bool anyScreenReady,
        bool restartInFlight,
        string screenSignature)
    {
        if (!string.Equals(screenSignature, _lastScreenSignature, StringComparison.Ordinal))
        {
            _lastScreenSignature = screenSignature;
            _attempts = 0;
            _unseenSince = null;
        }

        if (!unseenCrossDesk)
        {
            _unseenSince = null;
            _attempts = 0;
            return false;
        }

        if (!enabled || !elevated || anyRemoteActive || !anyScreenReady || restartInFlight)
        {
            _unseenSince = null;
            return false;
        }

        _unseenSince ??= now;
        if (now - _unseenSince.Value < _debounce)
            return false;
        if (_attempts >= _maxAttempts)
            return false;
        if (_lastAttemptAt != DateTimeOffset.MinValue && now - _lastAttemptAt < _cooldown)
            return false;

        return true;
    }

    public void RecordAttempt(DateTimeOffset now)
    {
        _attempts++;
        _lastAttemptAt = now;
        _unseenSince = null;
    }
}
