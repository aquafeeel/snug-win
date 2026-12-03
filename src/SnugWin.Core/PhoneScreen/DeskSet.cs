using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SnugWin.Core.Config;
using SnugWin.Core.Persistence;
using SnugWin.Core.Support;

namespace SnugWin.Core.PhoneScreen;

public sealed class DeskSet
{
    private readonly DeskEnvironment _env;
    private readonly SerialLane _lane = new();
    private readonly Dictionary<string, PhoneDesk> _desks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DeskTicket> _switchTickets = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ScreenWish> _wishes = new();
    private volatile bool _remote;

    public event Action? StateChanged;
    public event Action<DeskGone>? Gone;
    public event Action? TopologyChanging;

    public IReadOnlyList<ScreenWish> Wishes => _wishes;
    public ZoomSteps DefaultZoom => _env.DefaultZoom;

    public DeskSet(
        IPhoneDisplays displays,
        IWindowControl windows,
        IAppControl apps,
        SnugPaths paths,
        ITimeline? timeline = null,
        int defaultZoom = 2)
        : this(
            displays,
            windows,
            apps,
            paths,
            new ZoomSteps(Phone: defaultZoom, Tablet: ZoomSteps.DefaultTablet),
            timeline)
    {
    }

    public DeskSet(
        IPhoneDisplays displays,
        IWindowControl windows,
        IAppControl apps,
        SnugPaths paths,
        ZoomSteps defaultZoom,
        ITimeline? timeline = null)
    {
        _env = new DeskEnvironment(
            displays,
            windows,
            apps,
            timeline ?? new SystemTimeline(),
            paths,
            defaultZoom);
    }

    public PhoneDeskState? StateOf(string screenId) =>
        _desks.TryGetValue(screenId, out var desk) ? desk.State : null;

    public IReadOnlyDictionary<string, PhoneDeskState> AllStates =>
        _desks.ToDictionary(kv => kv.Key, kv => kv.Value.State, StringComparer.OrdinalIgnoreCase);

    public bool IsAnyReady => _desks.Values.Any(d => d.State.ScreenPhase == PhoneScreenPhase.Ready);
    public bool IsAnyTouchReady => _desks.Values.Any(d => d.Behavior == ScreenBehavior.Touch && d.State.ScreenPhase == PhoneScreenPhase.Ready);
    public bool HasAnyDismissedTouch => _desks.Values.Any(d => d.Behavior == ScreenBehavior.Touch && d.State.Dismissed);

    public PhoneDesk? DeskOfDisplay(uint displayId) =>
        _desks.Values.FirstOrDefault(d => d.State.DisplayId == displayId);

    public PhoneDesk? DeskForScreen(string? screenId)
    {
        if (!string.IsNullOrWhiteSpace(screenId) && _desks.TryGetValue(screenId, out var exact))
            return exact;
        return _desks.Values.FirstOrDefault(d => d.Behavior == ScreenBehavior.Touch) ?? _desks.Values.FirstOrDefault();
    }

    public void SetWishes(IReadOnlyList<ScreenWish> nextWishes)
    {
        _wishes.Clear();
        _wishes.AddRange(nextWishes);

        var nextById = nextWishes.ToDictionary(w => w.Id, StringComparer.OrdinalIgnoreCase);
        var toRemove = _desks.Keys.Where(id => !nextById.ContainsKey(id)).ToList();

        foreach (string id in toRemove)
        {
            if (_desks.TryGetValue(id, out var dead))
            {
                _switchTickets.Remove(id);
                _desks.Remove(id);
                _ = dead.ShutdownAsync();
            }
        }

        bool needsModeReconcile = false;
        foreach (var wish in nextWishes)
        {
            if (_desks.TryGetValue(wish.Id, out var existing))
            {
                existing.UpdateWishMetadata(wish.Name, wish.Fit, wish.ZoomGroup, wish.Prepared, wish.StaysOnDismiss);
                if (existing.Behavior != wish.Behavior)
                {
                    // Abort slow window-wait polling immediately and show "正在切换" synchronously
                    existing.SetWantedFlag(false);
                    if (!_switchTickets.ContainsKey(wish.Id))
                        _switchTickets[wish.Id] = existing.BeginTicket(new DeskWork(DeskWorkKind.Switching, SwitchingTo: wish.Behavior));
                    needsModeReconcile = true;
                    continue;
                }

                if (_switchTickets.Remove(wish.Id, out var cancelled))
                    existing.CancelTicket(cancelled);
                existing.SetWanted(true);
            }
            else
            {
                var desk = new PhoneDesk(
                    _env.Displays,
                    _env.Windows,
                    _env.Apps,
                    _env.Paths,
                    _env.Timeline,
                    _env.DefaultZoom.Phone,
                    wish.Fit,
                    screenId: wish.Id,
                    screenName: wish.Name,
                    behavior: wish.Behavior,
                    sharedLane: _lane,
                    prepared: wish.Prepared,
                    staysOnDismiss: wish.StaysOnDismiss,
                    sharedEnv: _env,
                    zoomGroup: wish.ZoomGroup);
                desk.StateChanged += _ => StateChanged?.Invoke();
                desk.Gone += g => Gone?.Invoke(g);
                desk.TopologyChanging += () => TopologyChanging?.Invoke();
                desk.SetRemote(_remote);
                desk.SetWanted(true);
                _desks[wish.Id] = desk;
            }
        }

        if (needsModeReconcile)
            _ = _lane.Run(ReconcileSwitchesAsync);

        StateChanged?.Invoke();
    }

    private async Task ReconcileSwitchesAsync()
    {
        await Task.Yield();

        var target = _wishes.ToList();
        foreach (var wish in target)
        {
            if (!_desks.TryGetValue(wish.Id, out var desk) || desk.Behavior == wish.Behavior)
                continue;

            DeskTicket? ticket = _switchTickets.Remove(wish.Id, out var popped) ? popped : null;
            await desk.SwitchModeAsync(
                wish.Behavior,
                wish.ZoomGroup,
                () =>
                {
                    var latest = _wishes.FirstOrDefault(w => string.Equals(w.Id, wish.Id, StringComparison.OrdinalIgnoreCase));
                    if (latest is null || latest.Behavior == desk.Behavior)
                    {
                        if (latest is not null && !desk.Wanted)
                            desk.SetWantedFlag(true);
                        return false;
                    }
                    return true;
                },
                ticket);
        }
    }

    public void SetRemote(bool on)
    {
        bool wasRemote = _remote;
        _remote = on;
        foreach (var desk in _desks.Values)
        {
            if (!wasRemote && on)
                desk.ResetCircuitBreaker();
            desk.SetRemote(on);
        }
        if (wasRemote && !on)
        {
            foreach (var desk in _desks.Values)
                desk.DismissNotice();
            _ = _lane.Run(EndSessionAsync);
            SettleDisplays();
        }
    }

    private async Task EndSessionAsync()
    {
        await Task.Yield();
        if (_remote) return;
        foreach (var wish in _wishes.ToList())
        {
            if (_remote) return;
            if (!wish.Prepared || wish.IsMain) continue;
            if (!_desks.TryGetValue(wish.Id, out var desk)) continue;
            await desk.EndSessionKeepScreenAsync();
        }
        if (_remote) return;
        foreach (var desk in _desks.Values.ToList())
            desk.DismissNotice();
    }

    public void ResetCircuitBreaker()
    {
        foreach (var desk in _desks.Values)
            desk.ResetCircuitBreaker();
    }

    public void SetDefaultZoom(int steps) => SetDefaultZoom(steps, ZoomGroup.Phone);

    public void SetDefaultZoom(int steps, ZoomGroup group)
    {
        _env.DefaultZoom = _env.DefaultZoom.With(group, steps);
        if (_env.ZoomBook.Forget(group))
            _env.SaveZoomBook();
    }

    public void Recover()
    {
        _ = _lane.Run(async () =>
        {
            foreach (var desk in _desks.Values.ToList())
                await desk.RecoverOwnLeftoversAsync();

            var handled = _desks.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in _env.Paths.EnumeratePendingScreenIds())
            {
                if (handled.Contains(id)) continue;
                await DesktopDesk.RecoverFileAsync(_env, _env.Paths.BroughtFileForScreen(id));
                var ledger = new RestoreRecordStore<PhoneRecord>(_env.Paths.RecordFileForScreen(id));
                _ = await DeskCore.PutBackLeftoverFromLedgerAsync(_env, ledger);
            }
        });
    }

    public void VerifyPlacement()
    {
        foreach (var desk in _desks.Values)
            desk.VerifyPlacement();
    }

    /// <summary>
    /// On remote disconnect (entering reconnect grace), immediately restore windows on non-main
    /// virtual screens back to the physical desktop while keeping displays online for fast reconnect.
    /// </summary>
    public void ReturnWindowsOnInterrupt()
    {
        _ = _lane.Run(async () =>
        {
            foreach (var wish in _wishes.ToList())
            {
                if (wish.IsMain) continue;
                if (!_desks.TryGetValue(wish.Id, out var desk)) continue;
                if (desk.State.Placed is null && desk.State.Brought.Count == 0) continue;
                await desk.ReturnWindowsOnInterruptAsync();
            }
        });
    }

    /// <summary>
    /// Safety net: if no remote session is active, reclaim any windows left placed or brought
    /// on non-main prepared virtual screens back to the physical desktop so nothing gets stranded.
    /// </summary>
    public void ReclaimIdlePreparedScreens()
    {
        if (_remote) return;
        bool anyStranded = false;
        foreach (var wish in _wishes)
        {
            if (!wish.Prepared || wish.IsMain) continue;
            if (_desks.TryGetValue(wish.Id, out var desk)
                && (desk.State.Placed is not null || desk.State.Brought.Count > 0)
                && desk.State.Work is null)
            {
                anyStranded = true;
                break;
            }
        }
        if (anyStranded)
            _ = _lane.Run(EndSessionAsync);
    }

    public void CheckReturns()
    {
        foreach (var desk in _desks.Values)
            desk.CheckReturns();
    }

    public void SettleDisplays()
    {
        foreach (var desk in _desks.Values)
            desk.SettleDisplays();
    }

    public void DisplaysChanged()
    {
        foreach (var desk in _desks.Values)
            desk.DisplaysChanged();
    }

    public void ShowList(string? screenId = null) => DeskForScreen(screenId)?.ShowList();
    public void ReturnToPlaced(string? screenId = null) => DeskForScreen(screenId)?.ReturnToPlaced();
    public void PutBack(string? screenId = null) => DeskForScreen(screenId)?.PutBack();
    public void PutBackBrought(string screenId, WindowKey key) => DeskForScreen(screenId)?.PutBackBrought(key);
    public void Zoom(string screenId, int delta) => DeskForScreen(screenId)?.Zoom(delta);
    public void Open(string screenId, AppInfo app) => DeskForScreen(screenId)?.Open(app);
    public void NewWindow(string screenId, RunningApp app) => DeskForScreen(screenId)?.NewWindow(app);
    public void Close(string screenId, WindowInfo window) => DeskForScreen(screenId)?.Close(window);
    public void DismissScreen(string screenId) => DeskForScreen(screenId)?.DismissScreen();
    public void DismissNotice(string screenId) => DeskForScreen(screenId)?.DismissNotice();

    public void Focus(string screenId, WindowInfo window)
    {
        if (!_desks.TryGetValue(screenId, out var desk)) return;
        if (desk.State.Quitting.Contains(window.Key.Pid) || desk.State.Closing.Contains(window.Key))
        {
            Log.Info($"{window.AppName} 正在退出或关窗口，不切换到 {window.Label}");
            return;
        }
        desk.DismissNotice();
        _ = _lane.Run(async () =>
        {
            if (!await desk.FocusAsync(window))
            {
                Log.Info($"切换到 {window.Label}：已不在屏（{screenId}）上，改成放过来");
                Pull(screenId, window);
            }
        });
    }

    public void ReenterAllDismissedTouch()
    {
        foreach (var desk in _desks.Values.Where(d => d.Behavior == ScreenBehavior.Touch && d.State.Dismissed))
            desk.ReenterScreen();
    }

    public void ReenterScreen(string? screenId = null)
    {
        if (screenId is not null)
        {
            DeskForScreen(screenId)?.ReenterScreen();
            return;
        }
        ReenterAllDismissedTouch();
    }

    public void Pull(string targetScreenId, WindowInfo window)
    {
        var target = DeskForScreen(targetScreenId);
        if (target is null) return;

        PhoneDesk? lender = null;
        bool released = false;
        DeskHandover? FindHandover(WindowKey key)
        {
            foreach (var other in _desks.Values)
            {
                if (ReferenceEquals(other, target)) continue;
                if (other.Lend(key) is { } h)
                {
                    lender = other;
                    return new DeskHandover(h.Record, () =>
                    {
                        released = true;
                        h.Release();
                    });
                }
            }
            return null;
        }

        target.PullWithHandover(window, FindHandover, afterHandoverAsync: async () =>
        {
            if (released && lender is not null)
                await lender.MatchWidthAsync();
        });
    }

    public async void Quit(string screenId, RunningApp app)
    {
        foreach (var desk in _desks.Values)
        {
            if (desk.PlacedWindowKey is { } k && k.Pid == app.Pid && !string.Equals(desk.ScreenId, screenId, StringComparison.OrdinalIgnoreCase))
                await desk.ReturnWindowIfPlacedAsync(app.Pid).ConfigureAwait(false);
            await desk.ReturnBroughtIfPidAsync(app.Pid).ConfigureAwait(false);
        }
        DeskForScreen(screenId)?.Quit(app);
    }

    public void ForceQuit(string screenId, int pid, string appName) =>
        DeskForScreen(screenId)?.ForceQuit(pid, appName);

    public void ClosePlaced(ulong windowHandle)
    {
        foreach (var desk in _desks.Values)
        {
            if (desk.PlacedWindowKey?.Handle == windowHandle)
            {
                desk.ClosePlaced(windowHandle);
                return;
            }
        }
    }

    public async Task ShutdownAsync()
    {
        var list = _desks.Values.ToList();
        _desks.Clear();
        _wishes.Clear();
        _switchTickets.Clear();
        foreach (var desk in list)
            await desk.ShutdownAsync().ConfigureAwait(false);
    }

    internal async Task IdleAsync()
    {
        await _lane.DrainAsync();
        foreach (var desk in _desks.Values.ToList())
            await desk.IdleAsync();
        await _lane.DrainAsync();
    }
}
