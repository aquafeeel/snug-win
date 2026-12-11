using System;
using System.Collections.Generic;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.ToDesk;

public sealed record ToDeskCheckFacts(
    int Hours,
    DateTimeOffset Since,
    string? Version,
    IReadOnlyList<string> SessionPrograms,
    IReadOnlyList<CaptureStreamRecord>? Capture,
    IReadOnlyList<string> SnugLog,
    IReadOnlySet<uint> OnlineSnugDisplays,
    IReadOnlyList<string>? CaptureLinkers = null,
    TimeZoneInfo? TimeZone = null);

/// <summary>
/// Compatibility self-check evaluator for ToDesk.
/// Verifies installation version, session process presence, optional capture framework linkers,
/// and capture stream logs using <see cref="CaptureCheckRole.StreamedDisplayOnly"/>
/// (omitting the shared connection-detection check because presence relies on the session process).
/// Ported from upstream <c>ToDeskCheck.swift</c>.
/// </summary>
public static class ToDeskCheck
{
    public const string VerifiedVersion = ToDeskRemote.VerifiedVersion;
    private static readonly CaptureCheckRole Role = new CaptureCheckRole.StreamedDisplayOnly();

    public static IReadOnlyList<RemoteCheckItem> Evaluate(ToDeskCheckFacts facts)
    {
        var remote = ToDeskRemote.Identity;
        if (string.IsNullOrWhiteSpace(facts.Version))
            return [RemoteCheck.NotInstalled(remote, ToDeskRemote.BundleId)];

        var scope = new CaptureCheckScope(
            remote,
            ToDeskRemote.Capture,
            process: null,
            facts.Capture,
            facts.SnugLog,
            facts.Since,
            facts.Hours,
            facts.OnlineSnugDisplays);

        var items = new List<RemoteCheckItem>
        {
            RemoteCheck.Installed(remote, facts.Version, VerifiedVersion, scope.Window),
            EvaluateSessionProcess(facts)
        };

        if (facts.CaptureLinkers is not null)
            items.Add(CaptureCheck.EvaluateFramework(facts.CaptureLinkers, remote, Role));

        items.AddRange(CaptureCheck.EvaluateCapture(scope, Role));
        return items;
    }

    private static RemoteCheckItem EvaluateSessionProcess(ToDeskCheckFacts facts)
    {
        if (facts.SessionPrograms.Count == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话进程",
                $"包里没有叫 {ToDeskRemote.SessionProcess} / {ToDeskRemote.MainProcess} 的会话程序：连接检测与手势都按它认，改名即失效");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "会话进程",
            $"{string.Join("、", facts.SessionPrograms)}：每次连接起一个，连接检测、推流日志、手势都按它认");
    }
}
