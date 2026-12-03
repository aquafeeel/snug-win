using System;
using System.Collections.Generic;
using System.Linq;

using SnugWin.Core.PhoneScreen;

namespace SnugWin.Core.Remote;

public enum HelpReasonIcon
{
    Power,
    Link,
    Check,
    Rotate,
    Switch,
    Touch,
    Desktop
}

public sealed record HelpReasonItem(
    HelpReasonIcon Icon,
    string Title,
    string Detail);

public sealed record HelpPopoverContent(
    string Title,
    IReadOnlyList<HelpReasonItem> Reasons,
    string? Footnote = null);

/// <summary>
/// Builds concise UI copy and shared "为什么？" popover models for virtual screen readiness
/// and multi-screen guidance. Ported from upstream <c>ReadyNotice</c> &amp; <c>HelpPopover</c>.
/// </summary>
public static class ReadyNotice
{
    public static readonly HelpPopoverContent ManyScreens = new(
        Title: "可以开几块屏",
        Reasons:
        [
            new(HelpReasonIcon.Rotate, "横竖切换", "同一台设备横竖各设一块屏幕，在远控中切换"),
            new(HelpReasonIcon.Switch, "换设备", "使用另一台设备时，直接选择为其准备的屏幕")
        ]);

    public static readonly HelpPopoverContent Modes = new(
        Title: "两种模式",
        Reasons:
        [
            new(HelpReasonIcon.Touch, ScreenBehavior.Touch.ModeTitle(), ScreenBehavior.Touch.Brief()),
            new(HelpReasonIcon.Desktop, ScreenBehavior.Desktop.ModeTitle(), ScreenBehavior.Desktop.Brief())
        ],
        Footnote: ScreenBehaviorExtensions.DefaultsText);

    public static string Detail(IReadOnlyList<RemoteIdentity> remotes)
    {
        string need = JoinNames(remotes, static d => d != ScreenDiscovery.Anytime);
        string skip = JoinNames(remotes, static d => d == ScreenDiscovery.Anytime);

        var parts = new List<string>(2);
        if (!string.IsNullOrEmpty(need)) parts.Add($"{need} 需开启");
        if (!string.IsNullOrEmpty(skip)) parts.Add($"{skip} 无需");
        return parts.Count > 0 ? string.Join("；", parts) : "SnugWin 启动时即建立屏幕";
    }

    public static HelpPopoverContent Why(IReadOnlyList<RemoteIdentity> remotes)
    {
        var reasons = new List<HelpReasonItem>(3);
        foreach (var discovery in new[] { ScreenDiscovery.AtLaunch, ScreenDiscovery.PerConnection, ScreenDiscovery.Anytime })
        {
            string title = JoinNames(remotes, d => d == discovery);
            if (string.IsNullOrEmpty(title)) continue;
            reasons.Add(discovery switch
            {
                ScreenDiscovery.AtLaunch => new HelpReasonItem(
                    HelpReasonIcon.Power,
                    title,
                    "启动时才识别新屏幕，重启后生效"),
                ScreenDiscovery.PerConnection => new HelpReasonItem(
                    HelpReasonIcon.Link,
                    title,
                    "连接时才识别新屏幕，下次连接生效"),
                _ => new HelpReasonItem(
                    HelpReasonIcon.Check,
                    title,
                    "随时识别新屏幕，无需开启")
            });
        }

        return new HelpPopoverContent(
            Title: "谁需要提前准备",
            Reasons: reasons,
            Footnote: "开启后屏幕常驻，无人远程时也在线");
    }

    public static string Confirm(IReadOnlyList<string> launchOnly, IReadOnlyList<string> perConnection)
    {
        var next = new List<string>(2);
        if (launchOnly.Count > 0)
            next.Add($"重启 {string.Join("、", launchOnly)} 后生效");
        if (perConnection.Count > 0)
            next.Add($"{string.Join("、", perConnection)} 下次连接生效");

        return "已开启的屏幕常驻，无人远程时也在线。"
            + (next.Count == 0 ? string.Empty : string.Join("；", next) + "。");
    }

    private static string JoinNames(IReadOnlyList<RemoteIdentity> remotes, Func<ScreenDiscovery, bool> match) =>
        string.Join("、", remotes.Where(r => match(r.ScreenDiscovery)).Select(r => r.DisplayName));
}
