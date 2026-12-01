using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.AskLink;

/// <summary>
/// Single-tick observation of AskLink signals: floating overlay window and capture stream state.
/// </summary>
public sealed record AskLinkSignals(
    bool OverlayVisible,
    CaptureSample Capture)
{
    public bool IsPresent => OverlayVisible || Capture.Active == true;

    /// <summary>
    /// Displays that are currently online but unreachable in this AskLink connection.
    /// AskLink locks the monitor slot count at connection time and indexes online displays
    /// as [main first, remaining sorted by display ID ascending].
    /// </summary>
    public IReadOnlySet<uint>? Unreachable(IReadOnlySet<uint>? online, uint? main)
    {
        if (!IsPresent || Capture.Listed is not { } listed || online is null)
            return null;

        var ordered = online
            .OrderBy(id => main.HasValue && id == main.Value ? 0 : 1)
            .ThenBy(id => id)
            .ToArray();

        var reachable = new HashSet<uint>(ordered.Take(listed.Count));
        if (Capture.Display is { } shown)
            reachable.Add(shown);

        var unreachable = new HashSet<uint>();
        foreach (uint id in online)
        {
            if (!reachable.Contains(id))
                unreachable.Add(id);
        }
        return unreachable;
    }

    public RemoteObservation ToObservation(
        IReadOnlySet<uint>? online = null,
        uint? main = null,
        IReadOnlySet<uint>? unreachableOverride = null) =>
        new(
            Present: IsPresent,
            Controllers: Array.Empty<string>(),
            StreamedDisplay: Capture.Display,
            Evidence: ToString(),
            UnreachableDisplays: unreachableOverride ?? Unreachable(online, main));

    public override string ToString()
    {
        string streaming = Capture.Active switch
        {
            true => "是",
            false => "否",
            null => "未知"
        };
        string listed = Capture.Listed is { Count: > 0 } l
            ? " 连上时列出=" + string.Join("、", l.OrderBy(id => id).Select(id => $"#{id}"))
            : string.Empty;
        return $"overlay={(OverlayVisible ? "是" : "否")} capture={streaming}{listed}";
    }
}
