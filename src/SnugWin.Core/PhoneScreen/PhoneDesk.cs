using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SnugWin.Core.Persistence;
using SnugWin.Core.Support;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Per-virtual-screen coordinator managing display hardware lifecycle (create, reactivate,
/// reshape, retire, circuit breaker, topology settle) and routing window operations to
/// either <see cref="TouchDesk"/> or <see cref="DesktopDesk"/> via <see cref="DeskCore"/>.
/// </summary>
public sealed class PhoneDesk
{
    private const double RecheckDelay = 1.5;
    private const double TopologySettle = 1.0;
    private static readonly double[] RetryDelays = [5, 15, 30];
    private const double WindowPoll = 0.1;
    private const double LaunchWait = 30.0;
    private const double WindowWait = 10.0;
    private const double WatchPoll = 0.25;
    private const double QuitWait = 10.0;
    private const double CloseWait = 5.0;
    private const double AnswerGrace = 2.0;
    private const double StalledFollow = 60.0;
    private const double StalledPoll = 1.0;
    private const double DisplayRecoveryDebounce = 1.0;
    private static readonly double[] DisplayRecoveryDelays = [5.0, 15.0, 30.0];

    private readonly DeskEnvironment _env;
    private readonly DeskCore _core;
    private readonly SerialLane _lane;

    private IDeskMode _mode;
    private TouchDesk? _touch => _mode as TouchDesk;
    private DesktopDesk? _desktop => _mode as DesktopDesk;

    private volatile bool _remote;
    private bool _prepared;
    private (uint Id, double BornAt)? _display;
    private Retiring? _retiring;
    private bool _persistOwed;
    private bool _settling;
    private int _recheckGeneration;
    private volatile Task? _pendingRecheckTask;
    private double? _offlineSince;
    private double _offlineRetryAt;
    private int _offlineAttempts;
    private bool _offlineRebuildUsed;
    private bool _recoveringDisplay;
    private CancellationTokenSource? _pendingRetryCts;
    private volatile Task? _pendingRetryTask;
    private int _failures;
    private bool _circuitBreakerTripped;
    private bool _verifying;
    private bool _checkingReturns;
    private readonly Dictionary<WatchedKey, CancellationTokenSource> _watches = new();

    public string ScreenId => _core.ScreenId;
    public string ScreenName => _core.ScreenName;
    public ScreenBehavior Behavior => _mode.Behavior;
    public bool Prepared => _prepared;
    public bool Wanted => _core.Wanted;
    public ZoomGroup ZoomGroup => _touch?.ZoomGroup ?? ZoomGroup.Tablet;
    public WindowKey? PlacedWindowKey => _touch?.PlacedWindowKey;
    public PhoneDeskState State => _core.State;
    public int DefaultZoom => _env.DefaultZoom[ZoomGroup];
    public ScreenFit Fit => _core.Fit;

    public event Action<PhoneDeskState>? StateChanged;
    public event Action<DeskGone>? Gone;
    public event Action? TopologyChanging;

    public PhoneDesk(
        IPhoneDisplays displays,
        IWindowControl windows,
        IAppControl apps,
        SnugPaths paths,
        ITimeline? timeline = null,
        int defaultZoom = 2,
        ScreenFit? fit = null,
        string? screenId = null,
        string? screenName = null,
        ScreenBehavior behavior = ScreenBehavior.Touch,
        SerialLane? sharedLane = null,
        ZoomBook? sharedZoomBook = null,
        JsonFileStore<ZoomBook>? sharedZoomFile = null,
        LeftBehindBook? sharedLeftBehind = null,
        JsonFileStore<LeftBehindBook>? sharedLeftBehindFile = null,
        bool prepared = false,
        bool staysOnDismiss = false,
        DeskEnvironment? sharedEnv = null,
        ZoomGroup? zoomGroup = null)
    {
        var effectiveTimeline = timeline ?? new SystemTimeline();
        var effectiveFit = fit ?? ScreenFit.Standard;
        string effectiveId = screenId ?? Config.ScreenConfig.LegacyPhoneId;
        string effectiveName = string.IsNullOrWhiteSpace(screenName) ? PhoneScreenSpec.Name : screenName;
        var effectiveZoomGroup = zoomGroup ?? effectiveFit.Kind.ZoomGroup();

        _env = sharedEnv ?? new DeskEnvironment(
            displays,
            windows,
            apps,
            effectiveTimeline,
            paths,
            new ZoomSteps(Phone: defaultZoom, Tablet: ZoomSteps.DefaultTablet),
            sharedZoomBook,
            sharedZoomFile,
            sharedLeftBehind,
            sharedLeftBehindFile);

        DeskModeState initialModeState = behavior == ScreenBehavior.Touch
            ? new DeskModeState.Touch()
            : new DeskModeState.Desktop();

        _core = new DeskCore(effectiveId, effectiveName, effectiveFit, _env, initialModeState, staysOnDismiss);
        _core.StateChanged += s => StateChanged?.Invoke(s);
        _lane = sharedLane ?? new SerialLane();
        _prepared = prepared;

        _mode = CreateMode(behavior, effectiveZoomGroup);
    }

    private IDeskMode CreateMode(ScreenBehavior behavior, ZoomGroup zoomGroup)
    {
        if (behavior == ScreenBehavior.Touch)
        {
            var touch = new TouchDesk(_core, zoomGroup);
            touch.InitializeState();
            return touch;
        }
        var desktop = new DesktopDesk(_core);
        desktop.InitializeState();
        return desktop;
    }

    internal DeskTicket BeginTicket(DeskWork work) => _core.Begin(work);
    internal void CancelTicket(DeskTicket ticket) => _core.Cancel(ticket);
    internal void SetWantedFlag(bool on) => _core.Wanted = on;
    internal DeskHandover? Lend(WindowKey key) => _mode.Lend(key);
    internal Task MatchWidthAsync() => _mode.MatchWidthAsync();

    public void SetWanted(bool on)
    {
        if (on == _core.Wanted) return;
        _core.Wanted = on;
        _circuitBreakerTripped = false;
        if (!on)
        {
            CancelRetry();
            _core.State = _core.State with { Dismissed = false };
        }
        else
        {
            _failures = 0;
            if (_core.State.ScreenPhase == PhoneScreenPhase.Failed)
                _core.State = _core.State with { ScreenPhase = PhoneScreenPhase.Preparing, Notice = null };
        }
        _ = _lane.Run(ReconcileDisplayAsync);
    }

    public void ResetCircuitBreaker()
    {
        _circuitBreakerTripped = false;
        _failures = 0;
        if (_core.State.Notice is DeskNotice.CircuitBreakerTripped)
            _core.SetNotice(null);
        if (_core.Wanted && !_core.State.Dismissed && _display is null)
            _ = _lane.Run(ReconcileDisplayAsync);
    }

    public void DismissScreen()
    {
        if (!_core.Wanted || _core.State.Dismissed) return;
        if (_core.State.StaysOnDismiss)
        {
            var ticket = _core.Begin(new DeskWork(DeskWorkKind.Dismissing));
            Log.Info($"在终端上退出了屏（{_core.ScreenName}）：这次远程的远控只在启动时认屏，撤了再建它就选不到，只还原窗口、屏留着");
            _ = _lane.Run(async () =>
            {
                _core.Start(ticket);
                try
                {
                    await KeepOnDismissAsync();
                }
                finally
                {
                    _core.End();
                }
            });
            return;
        }

        _core.State = _core.State with { Dismissed = true, Notice = null };
        var dismissTicket = _core.Begin(new DeskWork(DeskWorkKind.Dismissing));
        Log.Info($"在终端上退出了屏幕「{_core.ScreenName}」：放回窗口、撤屏，本次远程连接不再新建");
        _ = _lane.Run(async () =>
        {
            _core.Start(dismissTicket);
            try
            {
                await ReconcileDisplayAsync();
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void ReenterScreen()
    {
        if (!_core.Wanted || !_core.State.Dismissed) return;
        _circuitBreakerTripped = false;
        _failures = 0;
        _core.State = _core.State with { Dismissed = false, Notice = null };
        Log.Info($"同会话重新进入屏幕「{_core.ScreenName}」：恢复建屏");
        _ = _lane.Run(ReconcileDisplayAsync);
    }

    public void Pull(WindowInfo window) => Pull(window, null);

    public void Pull(WindowInfo window, Func<WindowKey, PhoneRecord?>? transferFromOtherScreen)
    {
        Func<WindowKey, DeskHandover?>? adapter = transferFromOtherScreen is null
            ? null
            : key => transferFromOtherScreen(key) is { } r ? new DeskHandover(r, () => { }) : null;
        PullWithHandover(window, adapter, afterHandoverAsync: null);
    }

    internal void PullWithHandover(
        WindowInfo window,
        Func<WindowKey, DeskHandover?>? handoverProvider,
        Func<Task>? afterHandoverAsync)
    {
        if (_core.State.Quitting.Contains(window.Key.Pid))
        {
            Log.Info($"{window.AppName} 正在退出，不放 {window.Label}");
            return;
        }
        var ticket = _core.Begin(new DeskWork(DeskWorkKind.Placing, window.Label));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                var handover = handoverProvider?.Invoke(window.Key);
                await _mode.PlaceAsync(window, zoom: true, handover: handover);
                if (afterHandoverAsync is not null)
                    await afterHandoverAsync();
            }
            finally
            {
                _core.End();
            }
        });
    }

    internal Task<bool> FocusAsync(WindowInfo window)
    {
        if (_desktop is { } d) return d.FocusAsync(window);
        return Task.FromResult(false);
    }

    public void PutBackBrought(WindowKey key)
    {
        if (_desktop is not { } d || !d.HasBrought(key)) return;
        var ticket = _core.Begin(new DeskWork(DeskWorkKind.PuttingBack));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                await d.PutBackBroughtAsync(key);
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void UpdateWish(
        string name,
        ScreenFit fit,
        ScreenBehavior behavior,
        bool prepared = false,
        bool staysOnDismiss = false,
        ZoomGroup? zoomGroup = null)
    {
        UpdateWishMetadata(name, fit, zoomGroup ?? fit.Kind.ZoomGroup(), prepared, staysOnDismiss);
        if (behavior != _mode.Behavior)
        {
            // Direct callers outside DeskSet still get safe mode transition queued cleanly
            var nextGroup = zoomGroup ?? fit.Kind.ZoomGroup();
            var ticket = _core.Begin(new DeskWork(DeskWorkKind.Switching, SwitchingTo: behavior));
            _ = _lane.Run(async () => await SwitchModeAsync(behavior, nextGroup, () => _core.Wanted, ticket));
        }
    }

    internal void UpdateWishMetadata(
        string name,
        ScreenFit fit,
        ZoomGroup zoomGroup,
        bool prepared,
        bool staysOnDismiss)
    {
        if (!string.IsNullOrWhiteSpace(name))
            _core.ScreenName = name;
        _prepared = prepared;
        _core.SetStaysOnDismiss(staysOnDismiss);
        if (_touch is { } touch)
            touch.ZoomGroup = zoomGroup;
        SetFit(fit);
    }

    internal async Task ResetToBaseWidthAsync()
    {
        if (_core.DisplayId is not { } id) return;
        await _core.SwitchWidthAsync(id, _core.CurrentScreenFit.BaseWidth);
    }

    internal async Task VacateActiveModeAsync()
    {
        await _mode.VacateAsync();
        if (_mode.Behavior == ScreenBehavior.Desktop)
            await _core.EvacuateStrayWindowsAsync(_mode.Held);
    }

    internal async Task SwitchModeAsync(
        ScreenBehavior targetBehavior,
        ZoomGroup nextZoomGroup,
        Func<bool> shouldCommit,
        DeskTicket? ticket)
    {
        if (ticket is { } t)
            _core.Start(t);
        else
            _core.Start(new DeskWork(DeskWorkKind.Switching, SwitchingTo: targetBehavior));

        Log.Info($"屏幕「{_core.ScreenName}」（{_core.ScreenId}）切换至{targetBehavior.ModeTitle()}：先放回窗口");
        await VacateActiveModeAsync();
        await ResetToBaseWidthAsync();
        _core.End();

        if (!shouldCommit())
        {
            Log.Info($"屏幕「{_core.ScreenName}」切换途中已切回{_mode.Behavior.ModeTitle()}，不更换模式");
            return;
        }

        InstallMode(targetBehavior, nextZoomGroup);
    }

    internal void InstallMode(ScreenBehavior targetBehavior, ZoomGroup zoomGroup)
    {
        // Invalidate any stale tickets left on the replaced desk mode so old tickets never linger
        _core.ClearQueuedTickets();
        _mode = CreateMode(targetBehavior, zoomGroup);
        _core.Wanted = true;
    }

    internal Task ReturnWindowIfPlacedAsync(int pid)
    {
        return _lane.Run(async () =>
        {
            if (_touch is { Placement: { } p } touch && p.Window.Key.Pid == pid)
            {
                await touch.ReturnToOriginalAsync(p);
                await touch.MatchWidthAsync();
            }
        });
    }

    internal Task ReturnBroughtIfPidAsync(int pid)
    {
        return _lane.Run(async () =>
        {
            if (_desktop is not { } d) return;
            foreach (var key in d.BroughtKeysForPid(pid))
                await d.PutBackBroughtAsync(key);
        });
    }

    public void Open(AppInfo app)
    {
        var ticket = _core.Begin(new DeskWork(DeskWorkKind.Opening, app.Name));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                await OpenWindowAsync(app, newWindowIn: null);
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void NewWindow(RunningApp app)
    {
        if (_core.State.Quitting.Contains(app.Pid))
        {
            Log.Info($"{app.App.Name} 正在退出，不新建窗口");
            return;
        }
        var ticket = _core.Begin(new DeskWork(DeskWorkKind.Opening, app.App.Name));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                await OpenWindowAsync(app.App, newWindowIn: app.Pid);
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void Quit(RunningApp app)
    {
        if (_core.State.Quitting.Contains(app.Pid)) return;
        _core.SetNotice(null);
        _core.UpdateQuitting(set => { set.Add(app.Pid); return set; });

        _ = _lane.Run(async () =>
        {
            if (_touch is { Placement: { } p } touch && p.Window.Key.Pid == app.Pid)
            {
                if (!await touch.ReturnToOriginalAsync(p))
                {
                    Log.Warn($"{p.Window.Label} 放不回去，先不退出 {app.App.Name}");
                    RemoveQuitting(app.Pid);
                    _core.SetNotice(new DeskNotice.WindowUnresponsive(p.Window.AppName));
                    return;
                }
                await touch.MatchWidthAsync();
            }
            else if (_desktop is { } d)
            {
                foreach (var key in d.BroughtKeysForPid(app.Pid))
                    await d.PutBackBroughtAsync(key);
            }

            Log.Info($"请 {app.App.Name} 退出");
            if (!await _env.Apps.QuitAsync(app.Pid))
            {
                RemoveQuitting(app.Pid);
                _core.SetNotice(new DeskNotice.WindowUnresponsive(app.App.Name));
                return;
            }
            WatchQuit(app);
        });
    }

    public void ForceQuit(int pid, string appName)
    {
        Unwatch(WatchedKey.ForQuit(pid));
        _core.SetNotice(null);
        Log.Warn($"强制退出 {appName}（pid {pid}）");
        _ = _lane.Run(async () =>
        {
            if (!await _env.Apps.ForceQuitAsync(pid))
                _core.SetNotice(new DeskNotice.WindowUnresponsive(appName));
        });
    }

    public void Close(WindowInfo window)
    {
        var key = WatchedKey.ForClose(window.Key);
        if (_watches.ContainsKey(key)) return;
        _core.SetNotice(null);
        _core.UpdateClosing(set => { set.Add(window.Key); return set; });

        _ = _lane.Run(async () =>
        {
            if (_touch is { Placement: { } p } touch && p.Window.Key == window.Key)
            {
                if (!await touch.ReturnToOriginalAsync(p, restoringState: false))
                {
                    Log.Warn($"{p.Window.Label} 放不回去，先不关");
                    RemoveClosing(window.Key);
                    _core.SetNotice(new DeskNotice.WindowUnresponsive(p.Window.AppName));
                    return;
                }
                await touch.MatchWidthAsync();
            }

            if ((await _env.Windows.LookAsync(window.Key))?.FullScreen == true)
                await _env.Windows.SetFullScreenAsync(window.Key, false);

            bool wasShown = await _env.Windows.IsShownAsync(window.Key);
            if (!await _env.Windows.CloseAsync(window.Key))
            {
                var notice = await _env.UnreachableAsync(window);
                Log.Warn($"关不了 {window.Label}");
                RemoveClosing(window.Key);
                _core.SetNotice(notice);
                return;
            }
            Log.Info($"关闭 {window.Label}");
            WatchClose(window, hides: wasShown);
        });
    }

    public void ClosePlaced(ulong windowHandle)
    {
        if (_touch?.Placement is not { } p || p.Window.Key.Handle != windowHandle) return;
        Log.Info($"手机上点了 {p.Window.Label} 的关闭按钮：先放回原位再关");
        Close(p.Window);
    }

    public void DismissNotice()
    {
        if (_core.State.Notice is DeskNotice.QuitStalled(_, int pid))
            Unwatch(WatchedKey.ForQuit(pid));
        _core.SetNotice(null);
    }

    public void ShowList()
    {
        if (_touch is not { } touch) return;
        touch.ShowListOnly();
        _ = _lane.Run(() => touch.MatchWidthAsync());
    }

    public void ReturnToPlaced()
    {
        if (_touch is not { Placement: not null } touch) return;
        var ticket = _core.Begin(new DeskWork(DeskWorkKind.Placing, touch.Placement.Window.Label));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                await touch.RevealAsync();
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void PutBack()
    {
        if (_touch is not { Placement: not null } touch) return;
        var ticket = _core.Begin(new DeskWork(DeskWorkKind.PuttingBack));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                if (touch.Placement is { } p && !await touch.ReturnToOriginalAsync(p))
                    _core.SetNotice(new DeskNotice.WindowUnresponsive(p.Window.AppName));
                await touch.MatchWidthAsync();
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void Zoom(int delta)
    {
        if (_touch is not { } touch) return;
        if (_core.State.Placed is not { } placed || !placed.Zoomable) return;
        int clamped = (placed.Zoom + delta).Clamp(ZoomBook.MinSteps, ZoomBook.MaxSteps);
        if (clamped == placed.Zoom) return;

        var ticket = _core.Begin(new DeskWork(DeskWorkKind.Zooming));
        _ = _lane.Run(async () =>
        {
            _core.Start(ticket);
            try
            {
                await touch.ZoomAsync(delta);
            }
            finally
            {
                _core.End();
            }
        });
    }

    public void SetDefaultZoom(int steps) => SetDefaultZoom(steps, ZoomGroup.Phone);

    public void SetDefaultZoom(int steps, ZoomGroup group)
    {
        _env.DefaultZoom = _env.DefaultZoom.With(group, steps);
        if (_env.ZoomBook.Forget(group))
            _env.SaveZoomBook();
    }

    public void SetFit(ScreenFit fit)
    {
        if (Equals(fit, _core.Fit)) return;
        _core.Fit = fit;
        if (_core.State.ScreenPhase == PhoneScreenPhase.Off) return;
        DeskTicket? ticket = _core.State.Work is null && _display is not null
            ? _core.Begin(new DeskWork(DeskWorkKind.Reshaping))
            : null;

        _ = _lane.Run(async () =>
        {
            if (ticket is { } t)
                _core.Start(t);
            try
            {
                if (_display is { } d && !Equals(_env.Displays.FitOf(d.Id), _core.Fit))
                {
                    if (ticket is null)
                        _core.Start(new DeskWork(DeskWorkKind.Reshaping));
                    await ReshapeAsync(d.Id);
                }
            }
            finally
            {
                if (_core.State.Work?.Kind == DeskWorkKind.Reshaping)
                    _core.End();
            }
        });
    }

    public void DisplaysChanged()
    {
        if (_circuitBreakerTripped) return;
        if (_display is not null)
            SettleDisplays();
        else if (_core.State.ScreenPhase != PhoneScreenPhase.Suspended)
            return;

        int gen = ++_recheckGeneration;
        _pendingRecheckTask = Task.Run(async () =>
        {
            await _env.Timeline.SleepAsync(RecheckDelay);
            if (gen != _recheckGeneration || _circuitBreakerTripped) return;
            await _lane.Run(RecheckAsync);
        });
    }

    public void VerifyPlacement()
    {
        if (_mode.Held.Count == 0 || _core.State.Work is not null || _verifying) return;
        _verifying = true;
        _ = _lane.Run(async () =>
        {
            try
            {
                await _mode.VerifyAsync();
            }
            finally
            {
                _verifying = false;
            }
        });
    }

    public void SetRemote(bool on)
    {
        if (on == _remote) return;
        _remote = on;
        if (!on) SettleDisplays();
    }

    public void SettleDisplays()
    {
        if (_circuitBreakerTripped) return;
        if (_core.Wanted && !_core.State.Dismissed && !_recoveringDisplay)
        {
            bool retryCreate = _display is null
                && _core.State.ScreenPhase == PhoneScreenPhase.Suspended
                && !_env.Displays.IsRemoteExclusiveDisplayActive();
            bool checkDisplay = _display is not null
                && _core.State.ScreenPhase is PhoneScreenPhase.Ready or PhoneScreenPhase.Suspended;
            if (retryCreate || checkDisplay)
            {
                _recoveringDisplay = true;
                _ = _lane.Run(async () =>
                {
                    try
                    {
                        if (_display is null) await ReconcileDisplayAsync();
                        else await RecoverOfflineDisplayAsync();
                    }
                    finally { _recoveringDisplay = false; }
                });
            }
        }

        if ((_retiring is null && !_persistOwed) || _settling) return;
        _settling = true;
        _ = _lane.Run(async () =>
        {
            try
            {
                if (_retiring is { } r)
                {
                    if (_env.Displays.IsOnline(r.Id)) return;
                    _retiring = null;
                    Log.Info($"撤掉的手机屏 #{r.Id} 已下线");
                    await SettleAsync(r.Before, "撤屏", r.Permanently);
                }

                if (!_persistOwed || _remote || _display is not null) return;
                var others = _env.Displays.OtherDisplays();
                if (others.Any(o => o.Asleep)) return;
                _persistOwed = false;
                foreach (var other in others)
                    await _env.Displays.SetModeAsync(other.DisplayId, other.Mode, permanently: true);
            }
            finally
            {
                _settling = false;
            }
        });
    }

    public void Recover() => _ = _lane.Run(RecoverOwnLeftoversAsync);

    internal async Task RecoverOwnLeftoversAsync()
    {
        var skip = _mode.Held;
        await DesktopDesk.RecoverFileAsync(_env, _env.Paths.BroughtFileForScreen(ScreenId), skip);
        var ledger = new RestoreRecordStore<PhoneRecord>(_env.Paths.RecordFileForScreen(ScreenId));
        _ = await DeskCore.PutBackLeftoverFromLedgerAsync(_env, ledger, _core.SetNotice, skip);
    }

    public void CheckReturns()
    {
        if (_touch is not { HasPendingReturns: true } touch || _core.State.Work is not null || _checkingReturns)
            return;
        _checkingReturns = true;
        _ = _lane.Run(async () =>
        {
            try
            {
                await touch.FollowReplacementAsync();
                await touch.TakeBackReturnedAsync();
            }
            finally
            {
                _checkingReturns = false;
            }
        });
    }

    public async Task ShutdownAsync()
    {
        _core.Wanted = false;
        CancelRetry();
        await _lane.Run(ReconcileDisplayAsync);
    }

    internal async Task IdleAsync()
    {
        while (true)
        {
            var retry = _pendingRetryTask;
            if (retry is not null)
            {
                try { await retry; } catch { }
            }
            var recheck = _pendingRecheckTask;
            if (recheck is not null)
            {
                try { await recheck; } catch { }
            }
            await _lane.DrainAsync();
            if (ReferenceEquals(_pendingRetryTask, retry)
                && ReferenceEquals(_pendingRecheckTask, recheck)
                && _watches.Count == 0)
                break;
        }
    }

    private void SetDisplay((uint Id, double BornAt)? next)
    {
        _display = next;
        _core.DisplayId = next?.Id;
    }

    private Task ReconcileDisplayAsync()
    {
        if (_circuitBreakerTripped) return Task.CompletedTask;
        if (!_core.Wanted || _core.State.Dismissed)
        {
            if (_core.State.ScreenPhase != PhoneScreenPhase.Off) return RemoveScreenAsync();
            return Task.CompletedTask;
        }
        if (_display is null)
            return AddScreenAsync();
        return Task.CompletedTask;
    }

    private async Task RecoverOfflineDisplayAsync()
    {
        if (!_core.Wanted || _core.State.Dismissed || _display is not { } current
            || _core.State.ScreenPhase is not (PhoneScreenPhase.Ready or PhoneScreenPhase.Suspended)) return;

        bool online = _env.Displays.IsAttachedToDesktop(current.Id);
        if (online && _offlineSince is null) return;

        if (!online)
        {
            if (_offlineSince is null)
            {
                _offlineSince = _env.Timeline.Now;
                Log.Warn($"虚拟屏「{_core.ScreenName}」#{current.Id} 已脱离活动桌面，暂停使用");
                _core.State = _core.State with { ScreenPhase = PhoneScreenPhase.Suspended };
            }
            if (_env.Displays.IsRemoteExclusiveDisplayActive()
                || _env.Timeline.Now - _offlineSince.Value < DisplayRecoveryDebounce
                || _env.Timeline.Now < _offlineRetryAt
                || _offlineAttempts > DisplayRecoveryDelays.Length)
                return;

            try
            {
                int restoreWidth = _touch?.WantedWidth ?? _core.CurrentScreenFit.BaseWidth;
                await _env.Displays.TryReactivateAsync(current.Id, restoreWidth);
                online = _env.Displays.IsAttachedToDesktop(current.Id);
            }
            catch (Exception ex)
            {
                Log.Warn($"虚拟屏「{_core.ScreenName}」#{current.Id} 恢复失败：{ex.Message}");
            }
            if (!_core.Wanted || _core.State.Dismissed) return;
            if (!online)
            {
                if (_env.Displays.IsRemoteExclusiveDisplayActive()) return;
                if (_offlineAttempts < DisplayRecoveryDelays.Length)
                {
                    double delay = DisplayRecoveryDelays[_offlineAttempts++];
                    _offlineRetryAt = _env.Timeline.Now + delay;
                    Log.Warn($"虚拟屏「{_core.ScreenName}」#{current.Id} 尚未恢复；{delay:0} 秒后重试");
                }
                else if (!_offlineRebuildUsed)
                {
                    _offlineRebuildUsed = true;
                    Log.Warn($"虚拟屏「{_core.ScreenName}」#{current.Id} 无法回接，撤掉旧记录并重新创建");
                    await RemoveScreenAsync(resetRebuildBudget: false);
                    if (_core.Wanted && !_core.State.Dismissed) await AddScreenAsync();
                }
                else
                {
                    _offlineAttempts++;
                    Log.Warn($"虚拟屏「{_core.ScreenName}」#{current.Id} 未能恢复，本次连接停止重试");
                }
                return;
            }
        }

        _offlineSince = null;
        _offlineAttempts = 0;
        _offlineRetryAt = 0;
        _core.State = _core.State with { ScreenPhase = PhoneScreenPhase.Ready };
        Log.Info($"虚拟屏「{_core.ScreenName}」#{current.Id} 已恢复到活动桌面");
        await _mode.RecheckAsync();
    }

    private async Task AddScreenAsync()
    {
        if (_env.Displays.IsRemoteExclusiveDisplayActive())
        {
            if (_core.State.ScreenPhase != PhoneScreenPhase.Suspended)
                Log.Info("UU 超级屏独占桌面，暂停创建虚拟屏");
            _core.State = _core.State with { ScreenPhase = PhoneScreenPhase.Suspended, DisplayId = null };
            return;
        }
        _offlineSince = null;
        _offlineAttempts = 0;
        _offlineRetryAt = 0;
        _core.State = _core.State with { ScreenPhase = PhoneScreenPhase.Preparing };
        if (_retiring is { } old)
        {
            _retiring = null;
            Log.Warn($"上一块虚拟屏 #{old.Id} 还没下线就又要加屏，放弃旧的善后记录");
        }
        var before = await CaptureSurroundingsAsync("加屏");
        TopologyChanging?.Invoke();
        try
        {
            uint id = await _env.Displays.CreateAsync(_core.Fit, _core.ScreenName);
            SetDisplay((id, _env.Timeline.Now));
            _failures = 0;
            await SettleAsync(before, "加屏", permanently: false);
            _core.State = _core.State with
            {
                Notice = null,
                ScreenPhase = PhoneScreenPhase.Ready,
                DisplayId = id
            };
            Log.Info($"虚拟屏「{_core.ScreenName}」#{id} 已就绪（{_env.Displays.WidthOf(id)?.ToString() ?? "?"} 宽）");
        }
        catch (Exception ex)
        {
            SetDisplay(null);
            _core.State = _core.State with { ScreenPhase = PhoneScreenPhase.Failed, DisplayId = null };
            Log.Error($"加虚拟屏失败：{ex.Message}");
            var nowOtherIds = _env.Displays.OtherDisplays().Select(o => o.DisplayId).ToHashSet();
            bool lostOther = before.Others.Any(o => !nowOtherIds.Contains(o.DisplayId));
            if (lostOther || ex is PhoneScreenException { IsSafetyAbort: true })
            {
                Log.Error("检测到显示拓扑异常（原有显示器丢失或身份安全中止），停止本次会话加屏重试");
                return;
            }
            ScheduleRetry();
        }
    }

    private void ScheduleRetry()
    {
        _pendingRetryCts?.Cancel();
        _pendingRetryCts = null;
        if (_failures >= RetryDelays.Length)
        {
            _circuitBreakerTripped = true;
            _core.State = _core.State with
            {
                ScreenPhase = PhoneScreenPhase.Failed,
                Notice = new DeskNotice.CircuitBreakerTripped()
            };
            Log.Error($"虚拟屏「{_core.ScreenName}」连续创建失败 {_failures} 次，熔断保护已触发；下次远程连接或重新启用时恢复");
            return;
        }
        double delay = RetryDelays[_failures++];
        Log.Info($"{delay:0} 秒后重试创建虚拟屏「{_core.ScreenName}」（第 {_failures}/{RetryDelays.Length} 次）");
        var cts = new CancellationTokenSource();
        _pendingRetryCts = cts;
        _pendingRetryTask = Task.Run(async () =>
        {
            try
            {
                await _env.Timeline.SleepAsync(delay, cts.Token);
                if (!cts.IsCancellationRequested && _core.Wanted && !_circuitBreakerTripped)
                    await _lane.Run(ReconcileDisplayAsync);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void CancelRetry(bool resetFailures = true)
    {
        _pendingRetryCts?.Cancel();
        _pendingRetryCts = null;
        if (resetFailures) _failures = 0;
    }

    private async Task RemoveScreenAsync(bool resetRebuildBudget = true)
    {
        _offlineSince = null;
        _offlineAttempts = 0;
        _offlineRetryAt = 0;
        if (resetRebuildBudget) _offlineRebuildUsed = false;

        await _mode.VacateAsync();
        if (Behavior == ScreenBehavior.Desktop)
            await _core.EvacuateStrayWindowsAsync(_mode.Held);
        await RetireDisplayAsync();
        foreach (var cts in _watches.Values) cts.Cancel();
        _watches.Clear();

        _core.State = _core.State with
        {
            ScreenPhase = PhoneScreenPhase.Off,
            DisplayId = null,
            Notice = null,
            Quitting = new HashSet<int>(),
            Closing = new HashSet<WindowKey>()
        };
    }

    private async Task KeepOnDismissAsync()
    {
        await _mode.ReturnAllAsync();
        await _core.EvacuateStrayWindowsAsync(_mode.Held);
        await _mode.MatchWidthAsync();
        _touch?.ShowListOnly();
        _core.SetNotice(new DeskNotice.KeptOnDismiss());
    }

    internal async Task EndSessionKeepScreenAsync()
    {
        if (_remote || !_core.Wanted || !_prepared || _display is not { } d || !_env.Displays.IsOnline(d.Id))
            return;
        await _mode.ReturnAllAsync();
        await _core.EvacuateStrayWindowsAsync(_mode.Held);
        await _mode.MatchWidthAsync();
        _touch?.ShowListOnly();
    }

    internal async Task ReturnWindowsOnInterruptAsync()
    {
        if (!_core.Wanted || _display is not { } d || !_env.Displays.IsOnline(d.Id))
            return;
        await _mode.ReturnAllAsync();
        await _core.EvacuateStrayWindowsAsync(_mode.Held);
        await _mode.MatchWidthAsync();
        _touch?.ShowListOnly();
    }

    private async Task RetireDisplayAsync()
    {
        if (_display is not { } d) return;
        double age = _env.Timeline.Now - d.BornAt;
        if (age < PhoneScreenSpec.MinimumLifetime.TotalSeconds)
            await _env.Timeline.SleepAsync(PhoneScreenSpec.MinimumLifetime.TotalSeconds - age);

        var goneBounds = _env.Displays.BoundsOf(d.Id);
        var before = await CaptureSurroundingsAsync("撤屏");
        TopologyChanging?.Invoke();
        bool offline = await _env.Displays.RetireAsync(d.Id);
        SetDisplay(null);

        if (goneBounds is { } screen)
        {
            var filtered = new Dictionary<WindowKey, RectD>();
            foreach (var kv in before.Windows)
            {
                if (!screen.Contains(kv.Value.Center))
                    filtered[kv.Key] = kv.Value;
            }
            before = before with { Windows = filtered };
        }

        if (_remote) _persistOwed = true;
        var pending = new Retiring(d.Id, before, !_remote);
        if (offline)
        {
            await SettleAsync(pending.Before, "撤屏", pending.Permanently);
            Log.Info($"已撤掉手机屏 #{d.Id}");
        }
        else
        {
            _retiring = pending;
            Log.Info($"手机屏 #{d.Id} 尚未下线，稍后自动善后");
        }
    }

    private async Task<Surroundings> CaptureSurroundingsAsync(string beforeWhat)
    {
        var others = _env.Displays.OtherDisplays();
        Log.Info($"{beforeWhat}前别的屏：{(others.Count == 0 ? "没有" : string.Join("、", others.Select(o => $"{o.FriendlyName} {o.Mode}")))}");
        var snug = new Dictionary<uint, RectD>();
        if (_display is { } active && _env.Displays.BoundsOf(active.Id) is { } bounds)
            snug[active.Id] = bounds;
        return new Surroundings(await _env.Windows.SnapshotAsync(), others, snug);
    }

    private async Task SettleAsync(Surroundings before, string afterWhat, bool permanently)
    {
        await _env.Timeline.SleepAsync(TopologySettle);
        var nowMap = _env.Displays.OtherDisplays().ToDictionary(o => o.DisplayId, o => o.Mode);
        var drifted = new List<(OtherDisplay Was, DisplayModeInfo Now)>();
        foreach (var was in before.Others)
        {
            if (!nowMap.TryGetValue(was.DisplayId, out var cur))
                Log.Warn($"{afterWhat}后原显示器 {was.FriendlyName} 不在活动桌面中");
            else if (!cur.IsSameAs(was.Mode))
                drifted.Add((was, cur));
        }

        if (drifted.Count > 0)
        {
            Log.Info($"{afterWhat}时系统改变了其它屏幕模式，恢复中");
            TopologyChanging?.Invoke();
            foreach (var (was, _) in drifted)
                await _env.Displays.SetModeAsync(was.DisplayId, was.Mode, permanently);
            await _env.Timeline.SleepAsync(TopologySettle);
        }

        await RestorePositionsAsync(before, afterWhat);

        var wasBounds = new Dictionary<uint, RectD>();
        foreach (var o in before.Others)
            wasBounds.TryAdd(o.DisplayId, o.Bounds);
        var nowBounds = new Dictionary<uint, RectD>();
        foreach (var o in _env.Displays.OtherDisplays())
            nowBounds.TryAdd(o.DisplayId, o.Bounds);
        foreach (var (id, bounds) in before.Snug)
        {
            wasBounds[id] = bounds;
            if (_env.Displays.BoundsOf(id) is { } currentBounds)
                nowBounds[id] = currentBounds;
        }

        var windows = ScreenSet.Following(before.Windows, wasBounds, nowBounds);
        await _env.Windows.RestoreAsync(windows, _touch?.PlacedWindowKey);
    }

    private async Task RestorePositionsAsync(Surroundings before, string afterWhat)
    {
        var others = _env.Displays.OtherDisplays();
        var snug = _env.Displays.ActiveSnugBounds().ToList();
        if (_display is { } active && _env.Displays.BoundsOf(active.Id) is { } activeBounds
            && !snug.Contains(activeBounds))
        {
            snug.Add(activeBounds);
        }

        var drift = ScreenSet.Drift(before.Others, others, snug);
        var names = new Dictionary<uint, string>();
        var nowOrigins = new Dictionary<uint, PointD>();
        foreach (var o in others)
        {
            names.TryAdd(o.DisplayId, o.FriendlyName);
            nowOrigins.TryAdd(o.DisplayId, o.Bounds.Origin);
        }

        if (drift.Yielded.Count > 0)
        {
            var yieldedNames = string.Join("、", drift.Yielded.Select(id => names.TryGetValue(id, out var n) ? n : $"#{id}"));
            Log.Info($"{afterWhat}时系统挪了 {yieldedNames}，摆回去会和别的屏叠上（在给 Snug 的屏让地方），不摆");
        }
        if (drift.Moves.Count == 0) return;

        var detail = string.Join("、", drift.Moves.OrderBy(kv => kv.Key).Select(kv =>
        {
            var name = names.TryGetValue(kv.Key, out var n) ? n : $"#{kv.Key}";
            var cur = nowOrigins.TryGetValue(kv.Key, out var pt) ? pt : PointD.Zero;
            return $"{name} ({(int)cur.X},{(int)cur.Y}) -> ({(int)kv.Value.X},{(int)kv.Value.Y})";
        }));
        Log.Info($"{afterWhat}时系统把别的屏摆到了给这组屏幕记的位置，摆回{afterWhat}前的相对位置（{detail}）");
        TopologyChanging?.Invoke();
        if (await _env.Displays.PlaceDisplaysAsync(drift.Moves))
            await _env.Timeline.SleepAsync(TopologySettle);
    }

    private async Task ReshapeAsync(uint id)
    {
        var oldFit = _env.Displays.FitOf(id);
        bool ratioChanged = oldFit is null || Math.Abs(oldFit.Ratio - _core.Fit.Ratio) > 1e-4;
        if (!await _env.Displays.ReshapeAsync(id, _core.Fit))
        {
            await HandleReshapeFailureAsync(id);
            return;
        }
        if (ratioChanged)
            _core.SetNotice(new DeskNotice.Reshaped());
        await _mode.RefitAsync();
    }

    private async Task HandleReshapeFailureAsync(uint id)
    {
        var notice = new DeskNotice.ReshapeFailed();
        if (_env.Displays.IsOnline(id) && _env.Displays.FitOf(id) is not null && _env.Displays.BoundsOf(id) is not null)
        {
            Log.Warn($"虚拟屏 #{id} 没能换成新比例（{_core.Fit}），下次加屏时按新的建");
            _core.SetNotice(notice);
            return;
        }

        Log.Warn($"虚拟屏 #{id} 换比例失败，原屏已不在线或不可用，重新启用时再建");
        CancelRetry();
        var record = _touch?.DetachRecordOnReshapeFailure();
        if (_env.Displays.IsOnline(id))
            await RetireDisplayAsync();
        SetDisplay(null);
        _core.State = _core.State with
        {
            ScreenPhase = PhoneScreenPhase.Failed,
            DisplayId = null,
            Notice = notice
        };
        if (record is not null && _touch is { } touch)
        {
            if (await _env.Windows.ExistsAsync(record.Window))
                _ = await _core.PutBackAsync(record, touch.Ledger);
            else
                await DeskCore.LeaveBehindAsync(_env, record, touch.Ledger, _core.SetNotice);
        }
    }

    private Task RecheckAsync()
    {
        if (_circuitBreakerTripped) return Task.CompletedTask;
        if (_core.Wanted && !_core.State.Dismissed)
        {
            if (_display is null && _core.State.ScreenPhase == PhoneScreenPhase.Suspended)
                return ReconcileDisplayAsync();
            if (_display is { } current
                && (!_env.Displays.IsAttachedToDesktop(current.Id) || _core.State.ScreenPhase == PhoneScreenPhase.Suspended))
                return RecoverOfflineDisplayAsync();
        }
        return _mode.RecheckAsync();
    }

    private async Task OpenWindowAsync(AppInfo app, int? newWindowIn)
    {
        double started = _env.Timeline.Now;
        if (_core.ReadyDisplay($"打开 {app.Name}", withHomeBar: Behavior == ScreenBehavior.Touch) is null)
        {
            _core.SetNotice(new DeskNotice.ScreenNotReady());
            return;
        }

        int? knownPid = newWindowIn ?? await _env.Apps.PidOfAsync(app);
        if (knownPid is { } kp && _core.State.Quitting.Contains(kp))
        {
            Log.Info($"{app.Name} 正在退出，不打开");
            return;
        }

        var before = new HashSet<WindowKey>();
        if (knownPid is { } kp2)
        {
            foreach (var w in await _env.Windows.ShownWindowsAsync(kp2))
                before.Add(w.Key);
        }
        if (newWindowIn is null)
        {
            foreach (var w in await _env.Apps.AppWindowsAsync(app, knownPid))
                before.Add(w.Key);
        }

        int pid;
        if (newWindowIn is { } runningPid)
        {
            if (!await _env.Apps.NewWindowAsync(runningPid))
            {
                Log.Warn($"{app.Name} 无法新建窗口");
                _core.SetNotice(new DeskNotice.NoNewWindow(app.Name));
                return;
            }
            pid = runningPid;
        }
        else
        {
            if (await _env.Apps.OpenAsync(app) is not { } openedPid)
            {
                Log.Warn($"打不开 {app.Name}");
                _core.SetNotice(new DeskNotice.OpenFailed(app.Name));
                return;
            }
            pid = openedPid;
        }

        double wait = knownPid is null ? LaunchWait : WindowWait;
        double deadline = _env.Timeline.Now + wait;
        double exitGraceDeadline = _env.Timeline.Now + 3.0;
        while (_core.Wanted)
        {
            var pidWindows = await _env.Windows.ShownWindowsAsync(pid);
            var appWindows = newWindowIn is null
                ? await _env.Apps.AppWindowsAsync(app, pid)
                : Array.Empty<WindowInfo>();
            var appeared = pidWindows.Concat(appWindows).FirstOrDefault(w => !before.Contains(w.Key));
            if (appeared is not null)
            {
                Log.Info($"{app.Name}（{_env.Timeline.Now - started:0.1}s）出现 {appeared.Label}，放上「{_core.ScreenName}」");
                _core.Advance(new DeskWork(DeskWorkKind.Placing, appeared.Label));
                await _mode.PlaceAsync(appeared);
                return;
            }
            bool running = await _env.Apps.IsRunningAsync(pid);
            if (newWindowIn is null
                && appWindows.Count > 0
                && ((!running && _env.Timeline.Now >= exitGraceDeadline) || (knownPid is not null && _env.Timeline.Now >= started + 2.0)))
            {
                var existing = appWindows[0];
                Log.Info($"{app.Name}（{_env.Timeline.Now - started:0.1}s）沿用已有窗口 {existing.Label}，放上「{_core.ScreenName}」");
                _core.Advance(new DeskWork(DeskWorkKind.Placing, existing.Label));
                await _mode.PlaceAsync(existing);
                return;
            }
            if (!running && _env.Timeline.Now >= exitGraceDeadline && appWindows.Count == 0)
            {
                Log.Warn($"{app.Name} 打开后已退出");
                _core.SetNotice(new DeskNotice.OpenFailed(app.Name));
                return;
            }
            if (_env.Timeline.Now >= deadline)
            {
                Log.Warn($"{app.Name} 打开超时无窗口");
                _core.SetNotice(new DeskNotice.NoWindow(app.Name));
                return;
            }
            await _env.Timeline.SleepAsync(WindowPoll);
        }
    }

    private void WatchQuit(RunningApp app)
    {
        Watch(WatchedKey.ForQuit(app.Pid), async ct =>
        {
            try
            {
                var answer = await AwaitAnswerAsync(app.Pid, QuitWait, async () => !await _env.Apps.IsRunningAsync(app.Pid), ct);
                if (ct.IsCancellationRequested) return;
                switch (answer)
                {
                    case AnswerKind.Done:
                        Log.Info($"{app.App.Name} 已退出");
                        Gone?.Invoke(new DeskGone.App(app.Pid));
                        break;
                    case AnswerKind.Canceled:
                        Log.Info($"{app.App.Name} 没退出（用户取消）");
                        break;
                    case AnswerKind.Stalled:
                        Log.Warn($"{app.App.Name} 退出超时");
                        var stalled = new DeskNotice.QuitStalled(app.App.Name, app.Pid);
                        _core.SetNotice(stalled);
                        RemoveQuitting(app.Pid);
                        double until = _env.Timeline.Now + StalledFollow;
                        while (!ct.IsCancellationRequested && _env.Timeline.Now < until && await _env.Apps.IsRunningAsync(app.Pid))
                            await _env.Timeline.SleepAsync(StalledPoll, ct);
                        if (!ct.IsCancellationRequested && !await _env.Apps.IsRunningAsync(app.Pid))
                        {
                            Log.Info($"{app.App.Name} 后来自己退出了");
                            Gone?.Invoke(new DeskGone.App(app.Pid));
                            if (Equals(_core.State.Notice, stalled))
                                _core.SetNotice(null);
                        }
                        break;
                }
            }
            finally
            {
                RemoveQuitting(app.Pid);
            }
        });
    }

    private void WatchClose(WindowInfo window, bool hides)
    {
        Watch(WatchedKey.ForClose(window.Key), async ct =>
        {
            try
            {
                var answer = await AwaitAnswerAsync(window.Key.Pid, CloseWait, async () =>
                {
                    if (!await _env.Windows.ExistsAsync(window.Key)) return true;
                    return hides && !await _env.Windows.IsShownAsync(window.Key);
                }, ct);
                if (ct.IsCancellationRequested) return;
                switch (answer)
                {
                    case AnswerKind.Done:
                        Log.Info($"{window.Label} 已关闭");
                        Gone?.Invoke(new DeskGone.Window(window.Key));
                        break;
                    case AnswerKind.Canceled:
                        Log.Info($"{window.Label} 没关（用户取消）");
                        break;
                    case AnswerKind.Stalled:
                        Log.Warn($"{window.Label} 关闭超时");
                        _core.SetNotice(new DeskNotice.WindowUnresponsive(window.AppName));
                        break;
                }
            }
            finally
            {
                RemoveClosing(window.Key);
            }
        });
    }

    private void Watch(WatchedKey key, Func<CancellationToken, Task> body)
    {
        if (_watches.TryGetValue(key, out var prev)) prev.Cancel();
        var cts = new CancellationTokenSource();
        _watches[key] = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await body(cts.Token);
            }
            finally
            {
                if (!cts.IsCancellationRequested)
                    _watches.Remove(key);
            }
        });
    }

    private void Unwatch(WatchedKey key)
    {
        if (_watches.Remove(key, out var cts)) cts.Cancel();
    }

    private enum AnswerKind { Done, Canceled, Stalled }

    private async Task<AnswerKind> AwaitAnswerAsync(int pid, double seconds, Func<Task<bool>> done, CancellationToken ct)
    {
        double deadline = _env.Timeline.Now + seconds;
        WindowKey? asked = null;
        double? answeredAt = null;
        while (!ct.IsCancellationRequested)
        {
            if (await done()) return AnswerKind.Done;
            if (await _env.Windows.AskingWindowAsync(pid) is { } asking)
            {
                answeredAt = null;
                if (asking.Key != asked)
                {
                    asked = asking.Key;
                    Log.Info($"{asking.AppName} 在询问，把 {asking.Label} 放上虚拟屏");
                    await PlaceAskingAsync(asking, ct);
                }
            }
            else if (asked is not null)
            {
                answeredAt ??= _env.Timeline.Now;
                if (_env.Timeline.Now - answeredAt.Value >= AnswerGrace) return AnswerKind.Canceled;
            }
            else if (_env.Timeline.Now >= deadline)
            {
                return AnswerKind.Stalled;
            }
            await _env.Timeline.SleepAsync(WatchPoll, ct);
        }
        return AnswerKind.Canceled;
    }

    private async Task PlaceAskingAsync(WindowInfo window, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        await _lane.Run(async () =>
        {
            _core.Start(new DeskWork(DeskWorkKind.Placing, window.Label));
            try
            {
                await _mode.PlaceAsync(window, zoom: false);
            }
            finally
            {
                _core.End();
            }
        });
    }

    private void RemoveQuitting(int pid) =>
        _core.UpdateQuitting(set => { set.Remove(pid); return set; });

    private void RemoveClosing(WindowKey key) =>
        _core.UpdateClosing(set => { set.Remove(key); return set; });

    private sealed record Surroundings(
        Dictionary<WindowKey, RectD> Windows,
        IReadOnlyList<OtherDisplay> Others,
        IReadOnlyDictionary<uint, RectD> Snug);
    private sealed record Retiring(uint Id, Surroundings Before, bool Permanently);

    private readonly record struct WatchedKey(bool IsQuit, int Pid, WindowKey Window)
    {
        public static WatchedKey ForQuit(int pid) => new(true, pid, default);
        public static WatchedKey ForClose(WindowKey key) => new(false, 0, key);
    }
}
