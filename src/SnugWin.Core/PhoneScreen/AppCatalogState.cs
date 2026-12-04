using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Config;

namespace SnugWin.Core.PhoneScreen;

public enum LibraryOwnerKind
{
    Touch,
    Desktop
}

public readonly struct LibraryOwner : IEquatable<LibraryOwner>
{
    public LibraryOwnerKind Kind { get; }
    public string ScreenId { get; }

    public LibraryOwner(LibraryOwnerKind kind, string screenId)
    {
        Kind = kind;
        ScreenId = screenId ?? string.Empty;
    }

    public static LibraryOwner Touch(string screenId) => new(LibraryOwnerKind.Touch, screenId);
    public static LibraryOwner Desktop(string screenId) => new(LibraryOwnerKind.Desktop, screenId);

    public bool Equals(LibraryOwner other) =>
        Kind == other.Kind && string.Equals(ScreenId, other.ScreenId, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is LibraryOwner other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine((int)Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(ScreenId));

    public override string ToString() => $"{Kind}/{ScreenId}";
}

/// <summary>
/// Thread-safe source of truth for running apps: maintains the canonical order
/// (pinned -> recent activation -> front-to-back window Z-order) while freezing each
/// visible Touch/Desktop library view against jumping during periodic refreshes.
/// </summary>
public sealed class AppCatalogState
{
    private readonly object _gate = new();
    private readonly Dictionary<LibraryOwner, IReadOnlyList<RunningApp>> _lists = new();
    private readonly HashSet<LibraryOwner> _activeOwners = new();
    private readonly List<int> _recent = new();
    private readonly IReadOnlyCollection<string> _excluded;

    private IReadOnlyList<RunningApp> _running = Array.Empty<RunningApp>();
    private IReadOnlyList<string> _pins;
    private IReadOnlyList<ulong> _frontToBack = Array.Empty<ulong>();
    private int _generation;

    public AppCatalogState(IReadOnlyList<string>? pins = null, IReadOnlyCollection<string>? excluded = null)
    {
        _pins = AppConfig.NormalizePinnedApps(pins);
        _excluded = excluded ?? Array.Empty<string>();
    }

    public IReadOnlyList<RunningApp> Running
    {
        get { lock (_gate) return _running; }
    }

    public IReadOnlyList<string> Pins
    {
        get { lock (_gate) return _pins; }
    }

    public IReadOnlyList<int> Recent
    {
        get { lock (_gate) return _recent.ToArray(); }
    }

    public int Generation
    {
        get { lock (_gate) return _generation; }
    }

    public bool HasActiveOwners
    {
        get { lock (_gate) return _activeOwners.Count > 0; }
    }

    public IReadOnlyList<RunningApp> RunningFor(LibraryOwner owner)
    {
        lock (_gate)
            return _lists.TryGetValue(owner, out var frozen) ? frozen : _running;
    }

    public void RecordActivated(int pid)
    {
        if (pid <= 0) return;
        lock (_gate)
        {
            _recent.RemoveAll(p => p == pid);
            _recent.Insert(0, pid);
        }
    }

    public void RecordTerminated(int pid)
    {
        if (pid <= 0) return;
        lock (_gate)
            _recent.RemoveAll(p => p == pid);
    }

    /// <summary>
    /// Marks a library view as visible. On first appearance, immediately reorders the canonical
    /// list using the latest activation history and pins so the first frame is accurate.
    /// </summary>
    public bool Want(LibraryOwner owner)
    {
        lock (_gate)
        {
            if (!_activeOwners.Add(owner))
                return false;
            ReorderLocked();
            return true;
        }
    }

    /// <summary>
    /// Releases a library view when collapsed, discarding its frozen order so next open gets fresh order.
    /// </summary>
    public bool Release(LibraryOwner owner)
    {
        lock (_gate)
        {
            bool removedFrozen = _lists.Remove(owner);
            bool removedActive = _activeOwners.Remove(owner);
            return removedFrozen || removedActive;
        }
    }

    /// <summary>
    /// Updates pinned apps and immediately re-sorts both the canonical list and every currently open list.
    /// </summary>
    public bool SetPins(IReadOnlyList<string>? pins)
    {
        var normalized = AppConfig.NormalizePinnedApps(pins);
        lock (_gate)
        {
            if (PinsEqual(_pins, normalized))
                return false;
            _pins = normalized;
            ReorderLocked();
            foreach (var owner in _lists.Keys.ToList())
                _lists[owner] = _running;
            return true;
        }
    }

    /// <summary>
    /// Applies a background refresh snapshot if generation matches. Newly opened views freeze
    /// the standard order; already open views preserve their existing order via KeepingOrder.
    /// </summary>
    public (bool Applied, bool Changed) ApplyRefresh(
        IReadOnlyList<RunningApp> fresh,
        IReadOnlyList<ulong> frontToBack,
        int expectedGeneration)
    {
        lock (_gate)
        {
            if (expectedGeneration != _generation)
                return (false, false);

            _frontToBack = frontToBack.ToArray();
            var next = AppList.Ordered(fresh, _pins, _recent, _frontToBack, _excluded);

            bool changed = !RunningAppsEqual(_running, next);
            _running = next;

            foreach (var owner in _activeOwners)
            {
                if (_lists.TryGetValue(owner, out var shown))
                {
                    var updated = AppList.KeepingOrder(shown, next);
                    if (!RunningAppsEqual(shown, updated))
                    {
                        _lists[owner] = updated;
                        changed = true;
                    }
                }
                else
                {
                    _lists[owner] = next;
                    changed = true;
                }
            }

            return (true, changed);
        }
    }

    public bool Forget(DeskGone gone)
    {
        lock (_gate)
        {
            _generation++;
            if (gone is DeskGone.App appGone)
                _recent.RemoveAll(p => p == appGone.Pid);

            var nextRunning = RemoveGone(gone, _running);
            bool changed = !RunningAppsEqual(_running, nextRunning);
            _running = nextRunning;

            foreach (var owner in _lists.Keys.ToList())
            {
                var updated = RemoveGone(gone, _lists[owner]);
                if (!RunningAppsEqual(_lists[owner], updated))
                {
                    _lists[owner] = updated;
                    changed = true;
                }
            }

            return changed;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _generation++;
            _running = Array.Empty<RunningApp>();
            _lists.Clear();
        }
    }

    private void ReorderLocked()
    {
        var next = AppList.Ordered(_running, _pins, _recent, _frontToBack, _excluded);
        if (!RunningAppsEqual(_running, next))
            _running = next;
    }

    private static IReadOnlyList<RunningApp> RemoveGone(DeskGone gone, IReadOnlyList<RunningApp> apps)
    {
        switch (gone)
        {
            case DeskGone.App appGone:
                return apps.Where(a => a.Pid != appGone.Pid).ToList();
            case DeskGone.Window winGone:
            {
                var list = new List<RunningApp>(apps.Count);
                foreach (var app in apps)
                {
                    if (app.Pid != winGone.Key.Pid)
                    {
                        list.Add(app);
                        continue;
                    }
                    var remainingWins = app.Windows.Where(w => w.Key != winGone.Key).ToList();
                    list.Add(app with { Windows = remainingWins });
                }
                return list;
            }
            default:
                return apps;
        }
    }

    private static bool PinsEqual(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    public static bool RunningAppsEqual(IReadOnlyList<RunningApp> a, IReadOnlyList<RunningApp> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Pid != b[i].Pid
                || !string.Equals(a[i].App.AppId, b[i].App.AppId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(a[i].App.Name, b[i].App.Name, StringComparison.Ordinal))
            {
                return false;
            }
            if (a[i].Windows.Count != b[i].Windows.Count) return false;
            for (int j = 0; j < a[i].Windows.Count; j++)
            {
                if (a[i].Windows[j] != b[i].Windows[j]) return false;
            }
        }
        return true;
    }
}
