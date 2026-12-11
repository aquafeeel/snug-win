using System;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.ToDesk;

/// <summary>
/// Single-tick observation of ToDesk signals: active desktop session process and optional capture sample.
/// Presence relies solely on the session process; capture contributes only streamed display identification.
/// Ported from upstream <c>ToDeskSignals.swift</c>.
/// </summary>
public sealed record ToDeskSignals(
    bool SessionRunning,
    CaptureSample Capture)
{
    public RemoteObservation ToObservation() =>
        new(
            Present: SessionRunning,
            Controllers: Array.Empty<string>(),
            StreamedDisplay: Capture.Display,
            Evidence: ToString(),
            UnreachableDisplays: null);

    public override string ToString()
    {
        string streaming = Capture.Active switch
        {
            true => "是",
            false => "否",
            null => "未知"
        };
        return $"session={(SessionRunning ? "是" : "否")} capture={streaming}";
    }
}
