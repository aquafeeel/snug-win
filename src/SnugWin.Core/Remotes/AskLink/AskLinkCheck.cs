using System;
using System.Collections.Generic;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.AskLink;

public sealed record AskLinkCheckFacts(
    int Hours,
    DateTimeOffset Since,
    string? Version,
    CaptureProcessInfo? Process,
    IReadOnlyList<string> Executables,
    IReadOnlyList<CaptureStreamRecord>? Capture,
    IReadOnlyList<string> SnugLog,
    IReadOnlySet<uint> OnlineSnugDisplays);

/// <summary>
/// Compatibility self-check evaluator for AskLink (连连控).
/// Shares capture stream and detection checks with <see cref="CaptureCheck"/>.
/// </summary>
public static class AskLinkCheck
{
    private const string FallbackSignal = "浮窗（有时不出）";
    private static readonly CaptureCheckRole Role = new CaptureCheckRole.Presence(FallbackSignal);

    public static IReadOnlyList<RemoteCheckItem> Evaluate(AskLinkCheckFacts facts)
    {
        var remote = AskLinkRemote.Identity;
        if (string.IsNullOrWhiteSpace(facts.Version))
            return [RemoteCheck.NotInstalled(remote, AskLinkRemote.MainProcess)];

        var scope = new CaptureCheckScope(
            remote,
            AskLinkRemote.Capture,
            facts.Process,
            facts.Capture,
            facts.SnugLog,
            facts.Since,
            facts.Hours,
            facts.OnlineSnugDisplays);

        var items = new List<RemoteCheckItem>
        {
            RemoteCheck.Installed(remote, facts.Version, AskLinkRemote.VerifiedVersion, scope.Window),
            EvaluateProcess(facts)
        };
        items.AddRange(CaptureCheck.EvaluateCapture(scope, Role));
        if (CaptureCheck.EvaluateDetection(scope, overlayLabel: "浮窗", fallback: FallbackSignal) is { } det)
            items.Add(det);
        return items;
    }

    private static RemoteCheckItem EvaluateProcess(AskLinkCheckFacts facts)
    {
        string name = AskLinkRemote.MainProcess;
        if (facts.Executables.Count == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "主程序",
                $"安装目录中没有叫 {name} 的程序：浮窗与手势都按这个进程名认，改名即失效");
        }

        string paths = string.Join("、", facts.Executables);
        if (facts.Process is null)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "主程序",
                $"已找到 {paths}；连连控没在运行，打开后再用手机连一次");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "主程序",
            $"{name} 在运行（{paths}），浮窗与手势都按它认");
    }
}
