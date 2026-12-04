using System;
using System.Collections.Generic;
using System.Linq;

namespace SnugWin.Core.PhoneScreen;

public sealed record LetterGroup(string Letter, IReadOnlyList<AppInfo> Apps);

public sealed record AppSearchResult(IReadOnlyList<AppInfo> Apps, IReadOnlyList<WindowInfo> Windows)
{
    public bool IsEmpty => Apps.Count == 0 && Windows.Count == 0;
}

public abstract record AppAction
{
    public sealed record Pull(WindowInfo Window) : AppAction;
    public sealed record Open(AppInfo App) : AppAction;
}

/// <summary>
/// Port of SnugCore AppList: ordering running apps by pinned status, recent activation, and Z-order,
/// splitting installed apps into pinned/others, keeping order while visible, grouping A-Z/#,
/// searching by pinyin/initials, and choosing Pull vs Open.
/// </summary>
public static class AppList
{
    public static IReadOnlyList<RunningApp> Ordered(
        IReadOnlyList<RunningApp> apps,
        IReadOnlyList<string> pins,
        IReadOnlyList<int> recent,
        IReadOnlyList<ulong> frontToBack,
        IReadOnlyCollection<string>? excluding = null)
    {
        var windowRank = new Dictionary<ulong, int>(frontToBack.Count);
        for (int i = 0; i < frontToBack.Count; i++)
            windowRank.TryAdd(frontToBack[i], i);

        var pinRank = new Dictionary<string, int>(pins.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pins.Count; i++)
        {
            string? raw = pins[i];
            if (!string.IsNullOrWhiteSpace(raw))
                pinRank.TryAdd(raw.Trim(), i);
        }

        var recentRank = new Dictionary<int, int>(recent.Count);
        for (int i = 0; i < recent.Count; i++)
            recentRank.TryAdd(recent[i], i);

        int Position(WindowInfo w) => windowRank.TryGetValue(w.Key.Handle, out int pos) ? pos : int.MaxValue;

        var listed = new List<RunningApp>(apps.Count);
        foreach (var app in apps)
        {
            if (IsExcluded(app.App.AppId, excluding))
                continue;

            var sortedWins = app.Windows
                .Select((w, idx) => (Window: w, Pos: Position(w), Index: idx))
                .OrderBy(x => x.Pos)
                .ThenBy(x => x.Index)
                .Select(x => x.Window)
                .ToList();
            listed.Add(app with { Windows = sortedWins });
        }

        return listed
            .Select((a, idx) =>
            {
                int pinPos = 0;
                bool isPinned = !string.IsNullOrWhiteSpace(a.App.AppId)
                                && pinRank.TryGetValue(a.App.AppId.Trim(), out pinPos);
                bool isRecent = recentRank.TryGetValue(a.Pid, out int recPos);
                int topWindowPos = a.Windows.Count > 0 ? Position(a.Windows[0]) : int.MaxValue;
                return (
                    App: a,
                    PinGroup: isPinned ? 0 : 1,
                    PinRank: isPinned ? pinPos : 0,
                    UsageGroup: isRecent ? 0 : 1,
                    UsageRank: isRecent ? recPos : topWindowPos,
                    Index: idx);
            })
            .OrderBy(x => x.PinGroup)
            .ThenBy(x => x.PinRank)
            .ThenBy(x => x.UsageGroup)
            .ThenBy(x => x.UsageRank)
            .ThenBy(x => x.Index)
            .Select(x => x.App)
            .ToList();
    }

    public static (IReadOnlyList<AppInfo> Pinned, IReadOnlyList<AppInfo> Others) SplitPinned(
        IReadOnlyList<AppInfo> installed,
        IReadOnlyList<string> pins)
    {
        if (pins.Count == 0 || installed.Count == 0)
            return (Array.Empty<AppInfo>(), installed);

        var byId = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in installed)
            byId.TryAdd(app.AppId, app);

        var seenPins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pinned = new List<AppInfo>();
        foreach (string rawPin in pins)
        {
            if (string.IsNullOrWhiteSpace(rawPin)) continue;
            string pin = rawPin.Trim();
            if (!seenPins.Add(pin)) continue;
            if (byId.TryGetValue(pin, out var found))
                pinned.Add(found);
        }

        if (pinned.Count == 0)
            return (Array.Empty<AppInfo>(), installed);

        var others = installed.Where(a => !seenPins.Contains(a.AppId)).ToList();
        return (pinned, others);
    }

    public static IReadOnlyList<RunningApp> KeepingOrder(
        IReadOnlyList<RunningApp> shown,
        IReadOnlyList<RunningApp> fresh)
    {
        var latestByPid = new Dictionary<int, RunningApp>(fresh.Count);
        foreach (var app in fresh)
            latestByPid.TryAdd(app.Pid, app);

        var known = new HashSet<int>();
        var kept = new List<RunningApp>();
        foreach (var old in shown)
        {
            if (!latestByPid.TryGetValue(old.Pid, out var updated)) continue;
            known.Add(old.Pid);
            kept.Add(updated with { Windows = KeepingWindowOrder(old.Windows, updated.Windows) });
        }

        foreach (var item in fresh)
        {
            if (!known.Contains(item.Pid))
                kept.Add(item);
        }
        return kept;
    }

    private static IReadOnlyList<WindowInfo> KeepingWindowOrder(
        IReadOnlyList<WindowInfo> shown,
        IReadOnlyList<WindowInfo> fresh)
    {
        var latest = new Dictionary<WindowKey, WindowInfo>();
        foreach (var w in fresh)
            latest.TryAdd(w.Key, w);

        var known = new HashSet<WindowKey>();
        var result = new List<WindowInfo>();
        foreach (var old in shown)
        {
            if (latest.TryGetValue(old.Key, out var cur))
            {
                known.Add(old.Key);
                result.Add(cur);
            }
        }
        foreach (var w in fresh)
        {
            if (!known.Contains(w.Key))
                result.Add(w);
        }
        return result;
    }

    public static IReadOnlyList<AppInfo> Sorted(
        IEnumerable<AppInfo> apps,
        IReadOnlyCollection<string>? excluding = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return apps
            .Where(a => !IsExcluded(a.AppId, excluding) && seen.Add(a.AppId))
            .OrderBy(a => PinyinSearch.SortKey(a.Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal static bool IsExcluded(string? appId, IReadOnlyCollection<string>? excluding)
    {
        if (string.IsNullOrWhiteSpace(appId) || excluding is null || excluding.Count == 0)
            return false;
        foreach (string rawPattern in excluding)
        {
            string pattern = rawPattern?.Trim() ?? string.Empty;
            if (pattern.Length == 0) continue;
            if (pattern.EndsWith('*'))
            {
                if (appId.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (string.Equals(appId, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static IReadOnlyList<LetterGroup> GroupedByLetter(IReadOnlyList<AppInfo> sortedApps)
    {
        var groups = new Dictionary<string, List<AppInfo>>(StringComparer.Ordinal);
        foreach (var app in sortedApps)
        {
            string key = PinyinSearch.SortKey(app.Name);
            string letter = key.Length > 0 && char.IsAsciiLetter(key[0])
                ? char.ToUpperInvariant(key[0]).ToString()
                : "#";
            if (!groups.TryGetValue(letter, out var list))
            {
                list = new List<AppInfo>();
                groups[letter] = list;
            }
            list.Add(app);
        }

        return groups
            .OrderBy(kv => kv.Key == "#" ? 1 : 0)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new LetterGroup(kv.Key, kv.Value))
            .ToList();
    }

    public static AppSearchResult Search(
        string query,
        IReadOnlyList<AppInfo> installed,
        IReadOnlyList<RunningApp> running)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new AppSearchResult(Array.Empty<AppInfo>(), Array.Empty<WindowInfo>());

        var installedIds = installed.Select(a => a.AppId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = installed.Concat(
            running.Where(r => !installedIds.Contains(r.App.AppId)).Select(r => r.App));

        var apps = candidates
            .Select((a, idx) => (App: a, Score: Math.Max(PinyinSearch.Score(a.Name, query), PinyinSearch.Score(a.AppId, query)), Index: idx))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Index)
            .Select(x => x.App)
            .ToList();

        var windows = running
            .SelectMany(r => r.Windows)
            .Where(w => PinyinSearch.Matches(w.Title, query))
            .ToList();

        return new AppSearchResult(apps, windows);
    }

    public static AppAction ActionFor(AppInfo app, IReadOnlyList<RunningApp> running)
    {
        foreach (var entry in running)
        {
            if (string.Equals(entry.App.AppId, app.AppId, StringComparison.OrdinalIgnoreCase)
                && entry.Windows.Count > 0)
            {
                return new AppAction.Pull(entry.Windows[0]);
            }
        }
        return new AppAction.Open(app);
    }
}
