using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;

namespace SnugWin.Core.Remotes.CrossDesk;

public sealed record CrossDeskCheckFacts(
    int Hours,
    DateTimeOffset Since,
    string? Version,
    IReadOnlyList<int> Processes,
    IReadOnlyList<string> Programs,
    IReadOnlySet<string> FoundInProgram,
    IReadOnlyList<int>? SharingNow,
    IReadOnlyList<string>? Log,
    TimeZoneInfo TimeZone,
    IReadOnlyList<string> SnugLog,
    IReadOnlySet<uint> OnlineDisplays,
    IReadOnlySet<uint> OnlineSnugDisplays,
    IReadOnlyDictionary<string, uint>? DisplayNameMap = null);

/// <summary>
/// Compatibility self-check evaluator for CrossDesk.
/// Verifies version capability (1.7.8+ idle re-registration), running process, injector naming,
/// power/session signals, log phrases, session correlation, and display listing coverage.
/// Ported from upstream <c>CrossDeskCheck.swift</c> with Windows-specific adaptations.
/// </summary>
public static class CrossDeskCheck
{
    public static IReadOnlyList<RemoteCheckItem> Evaluate(CrossDeskCheckFacts f)
    {
        if (string.IsNullOrWhiteSpace(f.Version))
            return [RemoteCheck.NotInstalled(CrossDeskRemote.Identity, CrossDeskRemote.BundleId)];

        string window = $"最近 {f.Hours} 小时";
        var items = new List<RemoteCheckItem>
        {
            RemoteCheck.Installed(CrossDeskRemote.Identity, f.Version, CrossDeskRemote.VerifiedVersion, window)
        };

        if (EvaluateMinimum(f.Version) is { } minimum)
            items.Add(minimum);

        items.Add(EvaluateProcess(f));
        items.Add(EvaluateInjector(f));
        items.Add(EvaluateSharing(f));
        items.Add(EvaluatePhrases(f));

        var lines = f.Log?
            .Select(CrossDeskLogLine.Parse)
            .Where(l => l is not null)
            .Select(l => l!)
            .ToArray();

        items.Add(EvaluateSessions(lines, f));

        if (lines is not null && EvaluateDisplays(CrossDeskLogLine.LastListing(lines), f) is { } disp)
            items.Add(disp);

        return items;
    }

    public static IReadOnlyList<string> Recent(IEnumerable<string> lines, DateTimeOffset since, TimeZoneInfo? timeZone = null)
    {
        var effectiveZone = timeZone ?? TimeZoneInfo.Local;
        var kept = new List<string>();
        bool keep = false;
        foreach (string line in lines)
        {
            if (CrossDeskLogLine.ParseLineTimestamp(line, effectiveZone) is { } dt)
                keep = dt >= since;
            if (keep)
                kept.Add(line);
        }
        return kept;
    }

    private static RemoteCheckItem? EvaluateMinimum(string version) =>
        CrossDeskRemote.RelistsWhenIdle(version) switch
        {
            true => null,
            false => new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "认屏能力",
                $"{version} 只在启动时登记屏：远程中新建的 Snug 屏要重启 CrossDesk 才选得到，Snug 的重连提示对它没用；请升级到 1.7.8 及以上"),
            null => new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "认屏能力",
                $"版本号 {version} 认不出，看不出是不是 1.7.8 及以上（1.7.8 起没人连着时重新登记屏）")
        };

    private static RemoteCheckItem EvaluateProcess(CrossDeskCheckFacts f)
    {
        if (f.Processes.Count == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "进程",
                "CrossDesk 没在运行：打开后再用手机连一次");
        }
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "进程",
            $"在运行（进程 {string.Join("、", f.Processes)}）");
    }

    private static RemoteCheckItem EvaluateInjector(CrossDeskCheckFacts f)
    {
        var found = f.Programs.Where(CrossDeskRemote.MatchesInjectorExecutable).ToArray();
        if (found.Length == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "注入进程",
                $"包里没有叫 {CrossDeskRemote.InjectorProcess} 的程序：手势只接管它发来的事件，改名后手势全部退成原样放行");
        }
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "注入进程",
            $"{string.Join("、", found)}：手势按它认操作来源");
    }

    private static RemoteCheckItem EvaluateSharing(CrossDeskCheckFacts f)
    {
        string name = $"「{CrossDeskRemote.SharingAssertion}」";
        if (!f.FoundInProgram.Contains(CrossDeskRemote.SharingAssertion))
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                $"程序里找不到电源断言{name}：CrossDesk 改了名或不再建它，Snug 认不出远程（连接检测全部失效）");
        }

        if (f.SharingNow is null)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Fail,
                "会话信号",
                "查不了电源或共享状态，Snug 认不出远程");
        }

        string now = f.SharingNow.Count == 0
            ? "此刻没人远程"
            : $"此刻有人远程（进程 {string.Join("、", f.SharingNow)}）";
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "会话信号",
            $"程序里有电源断言{name}，Snug 按它判在场；{now}");
    }

    private static RemoteCheckItem EvaluatePhrases(CrossDeskCheckFacts f)
    {
        var missing = CrossDeskLogLine.Phrases.Where(p => !f.FoundInProgram.Contains(p)).ToArray();
        if (missing.Length > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "日志写法",
                $"程序里找不到 {string.Join("、", missing.Select(m => $"「{m}」"))}：日志改了写法，自检和认屏跟着失灵（判在场不受影响）");
        }
        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "日志写法",
            $"自检和认屏要认的 {CrossDeskLogLine.Phrases.Count} 句程序里都有");
    }

    private static RemoteCheckItem EvaluateSessions(IReadOnlyList<CrossDeskLogLine>? lines, CrossDeskCheckFacts f)
    {
        if (lines is null)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "远程记录",
                "读不到 CrossDesk 的日志，远程记录与认屏无从核对");
        }

        var dated = lines
            .Select(l => (Date: l.GetTimestamp(f.TimeZone), l.Event))
            .Where(x => x.Date is { } d && d >= f.Since)
            .Select(x => (Date: x.Date!.Value, x.Event))
            .ToArray();

        var began = dated
            .Where(x => x.Event is CrossDeskLogEvent.SharingBegan)
            .Select(x => x.Date)
            .ToArray();
        var detected = new SnugLogDigest(f.SnugLog, f.Since, CrossDeskRemote.Identity.LogName, f.TimeZone)
            .Detections
            .Select(d => d.Timestamp)
            .ToArray();

        var item = RemoteCheck.Sessions(
            began,
            detected,
            CrossDeskRemote.Identity,
            eventLabel: "开始共享",
            withoutEvents: "日志写法可能改了（判在场不受影响，认屏会受影响）",
            retry: "用手机连一次（切到 Snug 的屏）",
            hours: f.Hours,
            timeZone: f.TimeZone);

        if (item.Status == RemoteCheckStatus.Ok)
            item = item with { Detail = item.Detail + ReleaseDelay(dated) };

        return item;
    }

    private static string ReleaseDelay(IReadOnlyList<(DateTimeOffset Date, CrossDeskLogEvent Event)> dated)
    {
        DateTimeOffset? left = null;
        double? longest = null;
        foreach (var (date, ev) in dated)
        {
            switch (ev)
            {
                case CrossDeskLogEvent.LastControllerLeft:
                    left = date;
                    break;
                case CrossDeskLogEvent.SharingEnded:
                    if (left is { } l)
                    {
                        double sec = (date - l).TotalSeconds;
                        if (longest is null || sec > longest.Value)
                            longest = sec;
                    }
                    left = null;
                    break;
                case CrossDeskLogEvent.SharingBegan:
                case CrossDeskLogEvent.Started:
                    left = null;
                    break;
            }
        }
        return longest is { } max
            ? string.Format(CultureInfo.InvariantCulture, "；断开到放断言最长 {0:0.0} 秒（Snug 收尾晚这么久）", max)
            : string.Empty;
    }

    private static RemoteCheckItem? EvaluateDisplays(IReadOnlyList<CrossDeskLogLine> listing, CrossDeskCheckFacts f)
    {
        if (listing.Count == 0 || !listing[0].StartsListing)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Info,
                "认屏",
                "CrossDesk 最近一遍登记屏的日志已滚动掉，看不出它认到了哪几块屏");
        }

        var start = listing[0];
        var slots = new CrossDeskSlots();
        foreach (var line in listing)
            slots.Take(line);

        string clock = start.GetTimestamp(f.TimeZone) is { } dt
            ? RemoteCheck.FormatClock(dt, f.TimeZone)
            : start.Stamp;
        string when = $"CrossDesk {clock} ";

        if (slots.Displays is not { } current)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "认屏",
                $"{when}启动后没记下登记的屏：日志写法可能改了，认不出它看没看到 Snug 的屏");
        }

        // Resolve Windows display names -> DisplayIDs via DisplayNameMap (falling back to numeric DISPLAY<id> parsing).
        var resolvedSlots = new Dictionary<int, uint>();
        foreach (var kv in current)
        {
            if (ResolveSlotDisplayId(kv.Value.Name, f.DisplayNameMap) is { } did)
                resolvedSlots[kv.Key] = did;
        }

        var found = listing
            .Select(l => l.Event)
            .OfType<CrossDeskLogEvent.DisplaySlot>()
            .Select(ds => (ds.Slot, Display: ResolveSlotDisplayId(ds.Name, f.DisplayNameMap), ds.Name))
            .ToArray();

        var foundLabels = found
            .Select(x => x.Display is { } d ? $"#{d}" : x.Name)
            .ToArray();

        string listText = string.Join("、", foundLabels);
        var movedParts = new List<string>();
        foreach (var kv in resolvedSlots.OrderBy(k => k.Key))
        {
            var initial = found.FirstOrDefault(x => x.Slot == kv.Key);
            if (initial.Display is { } initId && initId != kv.Value)
                movedParts.Add($"，第 {kv.Key} 格后来改推 #{kv.Value}");
        }
        string list = listText + string.Concat(movedParts);

        var snug = f.OnlineSnugDisplays.OrderBy(x => x).ToArray();
        if (snug.Length == 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Info,
                "认屏",
                $"{when}登记了 {list}；此刻没有 Snug 的屏，待下次核对");
        }

        var snugsInfo = snug
            .Select(id =>
            {
                string? name = f.DisplayNameMap?
                    .FirstOrDefault(kv => kv.Value == id).Key
                    ?? $"DISPLAY{id}";
                return new SnugDisplayInfo(id, name, RectD.Zero);
            })
            .ToArray();
        IReadOnlyCollection<string>? onlineNames = f.OnlineDisplays
            .Select(id =>
            {
                string? mapped = f.DisplayNameMap?.FirstOrDefault(kv => kv.Value == id).Key;
                return mapped ?? $"DISPLAY{id}";
            })
            .ToArray();

        var unreachable = slots.Unreachable(snugsInfo, onlineNames);
        if (unreachable is null)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Warn,
                "认屏",
                $"{when}启动后没记下登记的屏：日志写法可能改了，认不出它看没看到 Snug 的屏");
        }

        var unseen = snug.Where(unreachable.Contains).ToArray();
        if (unseen.Length > 0)
        {
            string missing = $"{when}登记了 {list}，此刻在线的 Snug 屏 {string.Join("、", unseen.Select(id => $"#{id}"))} 不在里面";
            if (!string.IsNullOrWhiteSpace(f.Version) && CrossDeskRemote.RelistsWhenIdle(f.Version) == false)
            {
                return new RemoteCheckItem(
                    RemoteCheckStatus.Warn,
                    "认屏",
                    $"{missing}：这一版只在启动时登记，见「认屏能力」");
            }
            if (f.Processes.Count == 0)
            {
                return new RemoteCheckItem(
                    RemoteCheckStatus.Info,
                    "认屏",
                    $"{missing}；CrossDesk 没在运行，启动时会重新登记，待下次核对");
            }
            if (f.SharingNow is null)
            {
                return new RemoteCheckItem(
                    RemoteCheckStatus.Info,
                    "认屏",
                    $"{missing}；此刻查不了有没有人连着（见「会话信号」），看不出它该不该已经登记");
            }
            if (f.SharingNow.Count == 0)
            {
                return new RemoteCheckItem(
                    RemoteCheckStatus.Warn,
                    "认屏",
                    $"{missing}：没人连着时 CrossDesk 本该在屏幕变了 2 秒后重新登记，却没登记上");
            }
            return new RemoteCheckItem(
                RemoteCheckStatus.Info,
                "认屏",
                $"{missing}：是这次远程中建的，这次连接选不到；断开后 CrossDesk 会重新登记，重新连接即可");
        }

        var currentValues = new HashSet<uint>(resolvedSlots.Values);
        var renumbered = snug.Where(id => !currentValues.Contains(id)).ToArray();
        if (renumbered.Length > 0)
        {
            return new RemoteCheckItem(
                RemoteCheckStatus.Ok,
                "认屏",
                $"{when}登记了 {list}；Snug 屏 {string.Join("、", renumbered.Select(id => $"#{id}"))} 是重建后换的编号，按序号落在空出来的格上，选得到");
        }

        return new RemoteCheckItem(
            RemoteCheckStatus.Ok,
            "认屏",
            $"{when}登记了 {list}，此刻在线的 Snug 屏都有格子推");
    }

    private static uint? ResolveSlotDisplayId(string slotName, IReadOnlyDictionary<string, uint>? displayNameMap)
    {
        string norm = CrossDeskLogLine.NormalizeDisplayName(slotName);
        if (displayNameMap is not null)
        {
            if (displayNameMap.TryGetValue(slotName, out uint exact))
                return exact;
            if (displayNameMap.TryGetValue(norm, out uint byNorm))
                return byNorm;
            foreach (var kv in displayNameMap)
            {
                if (string.Equals(CrossDeskLogLine.NormalizeDisplayName(kv.Key), norm, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
        }

        if (norm.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(norm.AsSpan("DISPLAY".Length), NumberStyles.None, CultureInfo.InvariantCulture, out uint parsed))
        {
            return parsed;
        }
        return null;
    }
}
