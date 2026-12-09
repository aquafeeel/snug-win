using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SnugWin.Core.Persistence;
using SnugWin.Core.Support;
using SnugWin.Core.Touch;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Touch-mode screen controller: hosts a single full-screen window with optional
/// reserved home bar area, tracks per-group auto zoom, and handles left-behind/replacement recovery.
/// </summary>
internal sealed class TouchDesk : IDeskMode
{
    private const double ReplaceWait = 10.0;

    private readonly DeskCore _core;
    private readonly DeskEnvironment _env;
    private readonly RestoreRecordStore<PhoneRecord> _ledger;

    private DeskPlacement? _placement;
    private bool _listVisible = true;
    private CloseButton? _closeButton;
    private (int Pid, HashSet<WindowKey> Known, double Until)? _replaced;

    public ScreenBehavior Behavior => ScreenBehavior.Touch;
    public ZoomGroup ZoomGroup { get; set; }
    public RestoreRecordStore<PhoneRecord> Ledger => _ledger;
    public DeskPlacement? Placement => _placement;
    public WindowKey? PlacedWindowKey => _placement?.Window.Key;
    public bool ListVisible => _listVisible;
    public bool HasPendingReturns => _replaced is not null || _env.LeftBehind.Entries.Count > 0;
    public bool AwaitsReturn => _core.Wanted && _placement is null && _core.DisplayId is not null;

    public IReadOnlySet<WindowKey> Held =>
        _placement is { } p ? new HashSet<WindowKey> { p.Window.Key } : new HashSet<WindowKey>();

    public TouchDesk(DeskCore core, ZoomGroup zoomGroup)
    {
        _core = core;
        _env = core.Env;
        ZoomGroup = zoomGroup;
        _ledger = new RestoreRecordStore<PhoneRecord>(core.Paths.RecordFileForScreen(core.ScreenId));
    }

    public void InitializeState() => SyncMode();

    private void SyncMode()
    {
        var placed = _placement is { } p ? new PlacedWindow(p.Window, p.Record.Zoom) : null;
        _core.UpdateMode(new DeskModeState.Touch(placed, _listVisible, _closeButton));
    }

    private void SetPlacement(DeskPlacement? next)
    {
        var oldKey = _placement?.Window.Key;
        _placement = next;
        if (next?.Window.Key != oldKey)
            _closeButton = null;
        SyncMode();
    }

    public int WantedWidth =>
        _placement is { } p && !_listVisible ? p.ScreenWidth : _core.CurrentScreenFit.BaseWidth;

    public Task MatchWidthAsync()
    {
        if (_core.DisplayId is not { } id) return Task.CompletedTask;
        return _core.SwitchWidthAsync(id, WantedWidth);
    }

    public async Task PlaceAsync(WindowInfo window, bool zoom = true, DeskHandover? handover = null)
    {
        double started = _env.Timeline.Now;
        if (_core.ReadyDisplay($"放 {window.Label}", withHomeBar: true) is not { } id)
        {
            _core.SetNotice(new DeskNotice.ScreenNotReady());
            return;
        }
        if (_placement?.Window.Key == window.Key)
        {
            await RevealAsync();
            return;
        }
        if (await _core.ReachAsync(window) is null) return;

        if (_placement is { } cur && !await ReturnToOriginalAsync(cur))
        {
            Log.Warn($"{cur.Window.Label} 放不回去，先不换成 {window.Label}");
            _core.SetNotice(new DeskNotice.WindowUnresponsive(cur.Window.AppName));
            return;
        }
        if (await DeskCore.PutBackLeftoverFromLedgerAsync(_env, _ledger, _core.SetNotice) is { } stuck)
        {
            Log.Warn($"{stuck.Label} 还放不回去，先不放 {window.Label}");
            _core.SetNotice(new DeskNotice.WindowUnresponsive(stuck.App));
            return;
        }
        if (await _core.ReachAsync(window) is not { } look) return;

        var known = (await _env.Windows.ShownWindowsAsync(window.Key.Pid))
            .Select(w => w.Key)
            .Where(k => k != window.Key)
            .ToHashSet();

        PhoneRecord? transferred = handover?.Record;
        int? owedIdx = transferred is null ? _env.LeftBehind.Match(window, look.Frame) : null;
        PhoneRecord record;
        if (transferred is not null)
        {
            record = transferred with { Window = window.Key };
            Log.Info($"{window.Label} 直接跨屏转移，沿用原始还原坐标");
        }
        else if (owedIdx is { } idx)
        {
            record = _env.LeftBehind.Entries[idx].ReturnedAs(window.Key);
        }
        else
        {
            record = new PhoneRecord
            {
                Window = window.Key,
                App = window.AppName,
                Label = window.Label,
                Original = _env.OriginalFrame(look.Frame, id),
                WasFullScreen = look.FullScreen,
                WasMinimized = look.Minimized,
                AppId = window.AppId,
                Title = window.Title
            };
        }

        var next = new DeskPlacement(
            window,
            record,
            _core.CurrentScreenFit.BaseWidth,
            known,
            asking: !zoom,
            sheetWidth: WidthHolding(look.Sheet));
        if (!DeskCore.WriteRecord(next.Record, _ledger))
        {
            _core.SetNotice(new DeskNotice.RecordUnwritable());
            return;
        }
        handover?.Release();

        if (owedIdx is { } removeIdx)
        {
            Log.Info($"{window.Label} 带着触摸屏上的样子回来了，接着放");
            _env.LeftBehind.RemoveAt(removeIdx);
            _env.SaveLeftBehind();
        }
        if (look.Minimized) await _env.Windows.SetMinimizedAsync(window.Key, false);
        if (look.FullScreen)
        {
            await _env.Windows.SetFullScreenAsync(window.Key, false);
            if (transferred is null && owedIdx is null && (await _env.Windows.LookAsync(window.Key))?.Frame is { } windowed)
            {
                next.Record.Original = _env.OriginalFrame(windowed, id);
                DeskCore.WriteRecord(next.Record, _ledger);
            }
        }

        SetPlacement(next);
        if (await FillAsync(next, id) is not { } got)
        {
            var notice = await _env.UnreachableAsync(window);
            Log.Warn($"{window.Label} 挪不上触摸屏，放回去");
            SetPlacement(null);
            await _core.PutBackAsync(next.Record, _ledger);
            await MatchWidthAsync();
            _core.SetNotice(notice);
            return;
        }

        SetPlacement(next);
        await _env.Windows.FocusAsync(window.Key);
        _listVisible = false;
        SyncMode();
        Log.Info($"{window.Label} 放上屏「{_core.ScreenName}」（{_env.Timeline.Now - started:0.0}s）：原位 {next.Record.Original.Short}，当前 {got.Short}");

        int steps = _env.ZoomBook.StepsFor(window.AppId, ZoomGroup, _env.DefaultZoom) - next.Record.Zoom;
        if (!zoom || steps == 0) return;
        _core.Advance(new DeskWork(DeskWorkKind.Zooming));
        await _env.Timeline.SleepAsync(DeskCore.SettleDelay);
        await ChangeZoomAsync(steps);
    }

    public DeskHandover? Lend(WindowKey window)
    {
        if (_placement is not { } p || p.Window.Key != window) return null;
        return new DeskHandover(p.Record, () =>
        {
            SetPlacement(null);
            _listVisible = true;
            SyncMode();
            DeskCore.SettleLedger(_ledger);
        });
    }

    public async Task<RectD?> FillAsync(DeskPlacement p, uint id)
    {
        if (!await _core.SwitchWidthAsync(id, p.ScreenWidth)) return null;
        if (_env.Displays.WindowAreaOf(id, withHomeBar: true) is not { } area) return null;
        if (await _env.Windows.MoveAsync(p.Window.Key, area) is not { } got) return null;

        var bounds = _env.Displays.BoundsOf(id) ?? area;
        if (!DeskCore.OriginOnScreen(got, bounds) && _env.Displays.MainArea() is { } mainArea)
        {
            Log.Info($"{p.Window.Label} 首次未能落到目标屏（实际 {got.Short}），经主屏中转再放");
            var relay = new RectD(
                mainArea.X + Math.Max(0, (mainArea.Width - Math.Min(mainArea.Width, area.Width)) / 2),
                mainArea.Y + Math.Max(0, (mainArea.Height - Math.Min(mainArea.Height, area.Height)) / 2),
                Math.Min(mainArea.Width, Math.Max(400, got.Width)),
                Math.Min(mainArea.Height, Math.Max(300, got.Height)));
            _ = await _env.Windows.MoveAsync(p.Window.Key, relay);
            if (await _env.Windows.MoveAsync(p.Window.Key, area) is not { } retried) return null;
            got = retried;
        }

        if (!DeskCore.OriginOnScreen(got, bounds))
        {
            Log.Info($"{p.Window.Label} 原点未能落到目标屏（实际 {got.Short}，目标 {bounds.Short}），放弃放置");
            return null;
        }

        p.Settled = (got, p.ScreenWidth);
        p.Record.Filled = got;
        DeskCore.WriteRecord(p.Record, _ledger);

        if (p.Asking)
        {
            _closeButton = null;
        }
        else
        {
            var cbRect = await _env.Windows.CloseButtonAsync(p.Window.Key);
            _closeButton = cbRect is { } r ? new CloseButton(r, p.Window.Key.Handle, got) : null;
        }
        SyncMode();

        bool placedAtOrigin = Math.Abs(got.MinX - area.MinX) < 2 && Math.Abs(got.MinY - area.MinY) < 2;
        if (!placedAtOrigin || _env.Displays.WidthOf(id) is not { } current) return got;
        int nextWidth = _core.CurrentScreenFit.WidthToFit(got.Size, area.Size, current);
        if (nextWidth <= current || nextWidth == p.Width) return got;

        Log.Info($"{p.Window.Label} 在 {current} 宽铺不满（实际 {got.Short}），换到 {nextWidth} 宽");
        p.Width = nextWidth;
        return await FillAsync(p, id);
    }

    public async Task RevealAsync()
    {
        if (_core.DisplayId is not { } id || _placement is not { } p) return;
        var look = await _env.Windows.LookAsync(p.Window.Key);
        if (look is null && await _env.Windows.WithdrawnAsync(p.Window.Key))
        {
            await LostOutsideAsync(p, "被 App 收起来了（点关闭只是收起来），算在外部关闭");
            return;
        }
        if (look is not null)
        {
            p.SheetWidth = WidthHolding(look.Sheet);
            SetPlacement(p);
        }
        await _core.SwitchWidthAsync(id, p.ScreenWidth);
        await RefillAsync("回到窗口");
        _listVisible = false;
        SyncMode();
        await _env.Windows.FocusAsync(p.Window.Key);
    }

    public Task RecheckAsync()
    {
        if (_listVisible) return MatchWidthAsync();
        return RefillAsync("屏幕配置变了");
    }

    public async Task RefillAsync(string reason)
    {
        if (_core.DisplayId is not { } id || _placement is not { } p) return;
        var look = await _env.Windows.LookAsync(p.Window.Key);
        if (look is null) return;
        p.SheetWidth = WidthHolding(look.Sheet);
        SetPlacement(p);
        bool moved = p.Settled is null || !look.Frame.Matches(p.Settled.Value.Frame);
        if (!moved && p.Settled?.Width == p.ScreenWidth && _env.Displays.WidthOf(id) == p.ScreenWidth) return;
        string what = moved ? $"变成了 {look.Frame.Short}" : $"该用 {p.ScreenWidth} 宽这一档";
        Log.Info($"{reason}，{p.Window.Label} {what}，重新铺满");
        await FillAsync(p, id);
        SetPlacement(p);
    }

    private double CoordinateScale(uint id, ScreenFit fit, int current)
    {
        var from = fit.Size(current);
        if (from.Width <= 0 || _env.Displays.BoundsOf(id) is not { Width: > 0 } bounds)
            return 1.0;
        double scale = bounds.Width / from.Width;
        return scale > 0 ? scale : 1.0;
    }

    private int? WidthHolding(SizeD? sheet)
    {
        if (sheet is not { } s
            || _core.DisplayId is not { } id
            || _env.Displays.WindowAreaOf(id, withHomeBar: true) is not { } area
            || _env.Displays.WidthOf(id) is not { } current)
            return null;

        var fit = _core.CurrentScreenFit;
        double scale = CoordinateScale(id, fit, current);
        return fit.WidthHolding(s, area.Size, current, scale);
    }

    private async Task FollowSheetAsync()
    {
        if (_core.DisplayId is not { } id || _placement is not { } p) return;
        var look = await _env.Windows.LookAsync(p.Window.Key);
        if (look is null || _listVisible || !ReferenceEquals(_placement, p)) return;
        int was = p.ScreenWidth;
        p.SheetWidth = WidthHolding(look.Sheet);
        SetPlacement(p);
        if (p.ScreenWidth == was) return;

        if (look.Sheet is { } sheet)
            Log.Info($"{p.Window.Label} 挂着的附属弹窗（{(int)sheet.Width}×{(int)sheet.Height}）要 {p.ScreenWidth} 宽的屏，换档重新铺满");
        else
            Log.Info($"{p.Window.Label} 的附属弹窗收起了，换回 {p.ScreenWidth} 宽重新铺满");

        await FillAsync(p, id);
        SetPlacement(p);
    }

    public async Task RefitAsync()
    {
        if (_core.DisplayId is not { } id || _placement is not { } p) return;
        p.Width = _core.CurrentScreenFit.BaseWidth;
        p.SheetWidth = _listVisible ? null : WidthHolding((await _env.Windows.LookAsync(p.Window.Key))?.Sheet);
        p.Settled = null;
        if (!_listVisible)
        {
            Log.Info($"换了比例或分辨率，{p.Window.Label} 按新档位重新铺满");
            await FillAsync(p, id);
        }
        SetPlacement(p);
    }

    public PhoneRecord? DetachRecordOnReshapeFailure()
    {
        var record = _placement?.Record;
        _placement = null;
        _replaced = null;
        _listVisible = true;
        _closeButton = null;
        SyncMode();
        return record;
    }

    public async Task<bool> ReturnToOriginalAsync(DeskPlacement p, bool restoringState = true)
    {
        if (await _core.PutBackAsync(p.Record, _ledger, restoringState) is { } left)
        {
            p.Record = left;
            SetPlacement(p);
            return false;
        }
        SetPlacement(null);
        _listVisible = true;
        SyncMode();
        return true;
    }

    public Task<bool> ReturnCurrentAsync(bool restoringState = true) =>
        _placement is { } p ? ReturnToOriginalAsync(p, restoringState) : Task.FromResult(true);

    public async Task ReturnAllAsync() => _ = await ReturnCurrentAsync();

    public async Task VacateAsync()
    {
        await ReturnAllAsync();
        _placement = null;
        _closeButton = null;
        _listVisible = true;
        _replaced = null;
        SyncMode();
        _core.SetNotice(null);
    }

    public void ShowListOnly()
    {
        _listVisible = true;
        SyncMode();
    }

    public async Task ZoomAsync(int delta)
    {
        if (await ChangeZoomAsync(delta) && _placement is { } p && p.Window.AppId is { } appId)
        {
            _env.ZoomBook.Remember(p.Record.Zoom, appId, ZoomGroup);
            _env.SaveZoomBook();
        }
    }

    private async Task<bool> ChangeZoomAsync(int delta)
    {
        if (_placement is not { } p) return false;
        int beforeZoom = p.Record.Zoom;
        int target = (beforeZoom + delta).Clamp(ZoomBook.MinSteps, ZoomBook.MaxSteps);
        if (target == beforeZoom) return false;

        p.Record.Zoom = target;
        if (!DeskCore.WriteRecord(p.Record, _ledger))
        {
            p.Record.Zoom = beforeZoom;
            _core.SetNotice(new DeskNotice.RecordUnwritable());
            return false;
        }
        if (!await _env.Windows.ZoomAsync(p.Window.Key, target - beforeZoom))
        {
            p.Record.Zoom = beforeZoom;
            DeskCore.WriteRecord(p.Record, _ledger);
            _core.SetNotice(await _env.UnreachableAsync(p.Window));
            return false;
        }
        SetPlacement(p);
        Log.Info($"{p.Window.Label} 字号 {(target > 0 ? "+" : "")}{target} 级");
        await _env.Timeline.SleepAsync(DeskCore.SettleDelay);
        if (!_listVisible) await RefillAsync("字号改了");
        return true;
    }

    public async Task VerifyAsync()
    {
        if (_placement is not { } p) return;
        if (!await _env.Windows.ExistsAsync(p.Window.Key))
        {
            await LostOutsideAsync(p, "在外部关闭");
            return;
        }
        if (_listVisible) return;
        if (await _env.Windows.IsShownAsync(p.Window.Key))
        {
            await FollowSheetAsync();
            return;
        }
        await _env.Timeline.SleepAsync(DeskCore.UnshownConfirm);
        if (_listVisible || _placement is not { } still || still.Window.Key != p.Window.Key)
            return;
        if (!await _env.Windows.ExistsAsync(p.Window.Key))
        {
            await LostOutsideAsync(p, "在外部关闭");
            return;
        }
        if (await _env.Windows.IsShownAsync(p.Window.Key))
        {
            Log.Info($"屏上的 {p.Window.Label} 一时没显示（进出全屏时会这样），再看已经显示，不回资源库");
            return;
        }
        if (await _env.Windows.WithdrawnAsync(p.Window.Key))
        {
            await LostOutsideAsync(p, "被 App 收起来了（点关闭只是收起来），算在外部关闭");
            return;
        }
        Log.Info($"屏上的 {p.Window.Label} 不在屏上了（最小化或 App 被隐藏），回到 App 资源库");
        _listVisible = true;
        SyncMode();
        await MatchWidthAsync();
    }

    private async Task LostOutsideAsync(DeskPlacement p, string how)
    {
        Log.Info($"屏上的 {p.Window.Label}（窗口 {p.Window.Key.Handle}）{how}，回到 App 资源库");
        SetPlacement(null);
        _listVisible = true;
        SyncMode();
        var known = new HashSet<WindowKey>(p.Known) { p.Window.Key };
        _replaced = (p.Window.Key.Pid, known, _env.Timeline.Now + ReplaceWait);
        await DeskCore.LeaveBehindAsync(_env, p.Record, _ledger, _core.SetNotice);
        await MatchWidthAsync();
    }

    public async Task FollowReplacementAsync()
    {
        if (_replaced is not { } r) return;
        if (_placement is not null || _env.Timeline.Now >= r.Until)
        {
            _replaced = null;
            return;
        }
        if (_core.DisplayId is null) return;
        var next = (await _env.Windows.ShownWindowsAsync(r.Pid)).FirstOrDefault(w => !r.Known.Contains(w.Key));
        if (next is null) return;
        Log.Info($"{next.AppName} 换了个窗口，接着放上触摸屏：{next.Label}");
        if (await PlaceOnItsOwnAsync(next)) _replaced = null;
    }

    public async Task TakeBackReturnedAsync()
    {
        _env.LeftBehind.Prune(DateTimeOffset.Now);
        await RepayAppWideZoomAsync();
        var skip = new HashSet<WindowKey>();
        if (_placement is { } pl) skip.Add(pl.Window.Key);
        if (_ledger.Pending() is { } pend) skip.Add(pend.Window);

        var appIds = _env.LeftBehind.Entries.Select(e => e.Record.AppId).Where(id => id is not null).Distinct().ToList();
        foreach (var appId in appIds)
        {
            foreach (int pid in await _env.Apps.PidsAsync(appId!))
            {
                var frames = await _env.Windows.FramesAsync(pid);
                var candidates = frames.Where(kv => !skip.Contains(kv.Key) && _env.LeftBehind.Awaits(appId!, kv.Key, kv.Value.Size))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                if (candidates.Count == 0) continue;
                foreach (var win in await _env.Windows.ShownWindowsAsync(pid))
                {
                    if (!candidates.TryGetValue(win.Key, out var frame)) continue;
                    if (_env.LeftBehind.Match(win, frame) is not { } idx) continue;
                    await TakeBackAsync(idx, win, frame);
                    return;
                }
            }
        }
    }

    private async Task TakeBackAsync(int index, WindowInfo window, RectD frame)
    {
        if (_core.Wanted && _placement is null && _core.DisplayId is { } id && _env.Displays.BoundsOf(id)?.Contains(frame.Center) == true)
        {
            await PlaceOnItsOwnAsync(window);
            return;
        }
        var entry = _env.LeftBehind.Entries[index];
        var owed = entry.ReturnedAs(window.Key);
        if (owed.Zoom != 0)
        {
            if (!await _env.Windows.ZoomAsync(window.Key, -owed.Zoom)) return;
            entry.Record.Zoom = 0;
            _env.SaveLeftBehind();
        }
        if ((await _env.Windows.LookAsync(window.Key))?.FullScreen == true)
            await _env.Windows.SetFullScreenAsync(window.Key, false);
        if (await _env.Windows.MoveAsync(window.Key, owed.Original) is not { } got) return;
        string how = entry.Record.Window == window.Key ? "同一个窗口" : "换了编号，大小是 Snug 铺成的";
        _env.LeftBehind.RemoveAt(index);
        _env.SaveLeftBehind();
        Log.Info($"{window.Label}（窗口 {window.Key.Handle}，{how}）回来了，放回原位 {got.Short}");
    }

    private async Task<bool> PlaceOnItsOwnAsync(WindowInfo window)
    {
        if (_core.State.Work is not null) return false;
        _core.Start(new DeskWork(DeskWorkKind.Placing, window.Label));
        try
        {
            await PlaceAsync(window);
        }
        finally
        {
            if (_core.State.Work?.Kind is DeskWorkKind.Placing or DeskWorkKind.Zooming)
                _core.End();
        }
        return true;
    }

    private async Task RepayAppWideZoomAsync()
    {
        bool changed = false;
        for (int i = 0; i < _env.LeftBehind.Entries.Count; i++)
        {
            var e = _env.LeftBehind.Entries[i];
            if (e.Scope != ZoomScope.App || e.Record.Zoom == 0) continue;
            if (await _env.Apps.IsRunningAsync(e.Record.Window.Pid))
            {
                if ((await _env.Windows.ShownWindowsAsync(e.Record.Window.Pid)).Count == 0 || !await DeskCore.RepayAppZoomAsync(_env, e.Record))
                    continue;
            }
            e.Record.Zoom = 0;
            changed = true;
        }
        if (changed) _env.SaveLeftBehind();
    }
}
