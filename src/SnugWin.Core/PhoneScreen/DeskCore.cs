using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SnugWin.Core.Persistence;
using SnugWin.Core.Support;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Queued operation handle used so queued mode-switch / dismissal / reshape actions display
/// immediately and can be cancelled cleanly if toggled back before execution.
/// </summary>
public readonly record struct DeskTicket(int Number);

/// <summary>
/// Mode-agnostic core state, ticket queue, display coordinate helpers, and ledger restoration
/// shared by <see cref="TouchDesk"/> and <see cref="DesktopDesk"/>.
/// </summary>
internal sealed class DeskCore
{
    internal const double SettleDelay = 0.3;
    internal const double UnshownConfirm = 1.0;

    private readonly object _workLock = new();
    private PhoneDeskState _state;
    private int _issued;
    private readonly List<(DeskTicket Ticket, DeskWork Work)> _queued = new();
    private DeskWork? _running;

    public string ScreenId { get; }
    public string ScreenName { get; set; }
    public ScreenFit Fit { get; set; }
    public DeskEnvironment Env { get; }
    public uint? DisplayId { get; set; }
    public bool Wanted { get; set; }

    public IPhoneDisplays Displays => Env.Displays;
    public IWindowControl Windows => Env.Windows;
    public IAppControl Apps => Env.Apps;
    public ITimeline Timeline => Env.Timeline;
    public SnugPaths Paths => Env.Paths;

    public event Action<PhoneDeskState>? StateChanged;

    public DeskCore(string screenId, string screenName, ScreenFit fit, DeskEnvironment env, DeskModeState initialMode, bool staysOnDismiss)
    {
        ScreenId = screenId;
        ScreenName = screenName;
        Fit = fit;
        Env = env;
        _state = new PhoneDeskState
        {
            Mode = initialMode,
            StaysOnDismiss = staysOnDismiss
        };
    }

    public PhoneDeskState State
    {
        get => _state;
        set
        {
            if (Equals(_state, value)) return;
            _state = value;
            StateChanged?.Invoke(value);
        }
    }

    public ScreenFit CurrentScreenFit =>
        DisplayId is { } id && Displays.FitOf(id) is { } f ? f : Fit;

    public void UpdateMode(DeskModeState mode) =>
        State = State with { Mode = mode };

    public void SetNotice(DeskNotice? notice) =>
        State = State with { Notice = notice };

    public void SetStaysOnDismiss(bool staysOnDismiss) =>
        State = State with { StaysOnDismiss = staysOnDismiss };

    public void UpdateQuitting(Func<HashSet<int>, HashSet<int>> mutate)
    {
        var next = mutate(new HashSet<int>(State.Quitting));
        State = State with { Quitting = next };
    }

    public void UpdateClosing(Func<HashSet<WindowKey>, HashSet<WindowKey>> mutate)
    {
        var next = mutate(new HashSet<WindowKey>(State.Closing));
        State = State with { Closing = next };
    }

    public DeskTicket Begin(DeskWork work)
    {
        DeskTicket ticket;
        DeskWork shown;
        lock (_workLock)
        {
            _issued++;
            ticket = new DeskTicket(_issued);
            _queued.Add((ticket, work));
            shown = _running ?? _queued[0].Work;
        }
        State = State with { Notice = null, Work = shown };
        return ticket;
    }

    public void Start(DeskTicket ticket)
    {
        DeskWork shown;
        lock (_workLock)
        {
            int idx = _queued.FindIndex(item => item.Ticket == ticket);
            if (idx < 0) return;
            _running = _queued[idx].Work;
            _queued.RemoveAt(idx);
            shown = _running;
        }
        State = State with { Work = shown };
    }

    public void Start(DeskWork work)
    {
        lock (_workLock)
        {
            _running = work;
        }
        State = State with { Notice = null, Work = work };
    }

    public void Advance(DeskWork work)
    {
        DeskWork? shown;
        lock (_workLock)
        {
            if (_running is null && _queued.Count == 0) return;
            _running = work;
            shown = _running;
        }
        State = State with { Work = shown };
    }

    public void End()
    {
        DeskWork? shown;
        lock (_workLock)
        {
            _running = null;
            shown = _queued.Count > 0 ? _queued[0].Work : null;
        }
        State = State with { Work = shown };
    }

    public void Cancel(DeskTicket ticket)
    {
        DeskWork? shown;
        lock (_workLock)
        {
            if (_queued.RemoveAll(item => item.Ticket == ticket) == 0) return;
            shown = _running ?? (_queued.Count > 0 ? _queued[0].Work : null);
        }
        State = State with { Work = shown };
    }

    public void ClearQueuedTickets()
    {
        lock (_workLock)
        {
            if (_queued.Count == 0 && _running is null) return;
            _queued.Clear();
            _running = null;
        }
        State = State with { Work = null };
    }

    public uint? ReadyDisplay(string forWhat, bool withHomeBar)
    {
        if (DisplayId is not { } id)
        {
            Log.Warn($"{forWhat}：没有虚拟屏「{ScreenName}」（{State.ScreenPhase}）");
            return null;
        }
        if (Displays.WindowAreaOf(id, withHomeBar) is null)
        {
            Log.Warn($"{forWhat}：读不到虚拟屏「{ScreenName}」#{id} 的可放区域");
            return null;
        }
        return id;
    }

    public async Task<bool> SwitchWidthAsync(uint id, int width)
    {
        if (Displays.WidthOf(id) == width) return true;
        try
        {
            await Displays.SetWidthAsync(id, width);
            return true;
        }
        catch (PhoneScreenException ex)
        {
            Log.Warn($"虚拟屏 #{id} 切换 {width} 宽失败：{ex.Message}");
            return false;
        }
    }

    public async Task<WindowLook?> ReachAsync(WindowInfo window)
    {
        if (await Windows.LookAsync(window.Key) is { } look) return look;
        var notice = await Env.UnreachableAsync(window);
        string reason = notice is DeskNotice.WindowGone ? "窗口已关闭" : "窗口无响应";
        Log.Warn($"读不到 {window.Label}（{reason}）");
        SetNotice(notice);
        return null;
    }

    public async Task<RectD?> RelayMoveAsync(WindowKey key, RectD targetRect, RectD bounds)
    {
        var got = await Windows.MoveAsync(key, targetRect);
        if (got is not null && !bounds.Contains(got.Value.Center) && Displays.MainArea() is { } mainArea)
        {
            var relay = new RectD(
                mainArea.X + Math.Max(0, (mainArea.Width - Math.Min(mainArea.Width, targetRect.Width)) / 2),
                mainArea.Y + Math.Max(0, (mainArea.Height - Math.Min(mainArea.Height, targetRect.Height)) / 2),
                Math.Min(mainArea.Width, Math.Max(320, targetRect.Width)),
                Math.Min(mainArea.Height, Math.Max(240, targetRect.Height)));
            _ = await Windows.MoveAsync(key, relay);
            got = await Windows.MoveAsync(key, targetRect);
        }
        return got;
    }

    public async Task EvacuateStrayWindowsAsync(IReadOnlySet<WindowKey>? skipKeys = null)
    {
        if (DisplayId is not { } id) return;
        if (Displays.BoundsOf(id) is not { } bounds || Displays.MainArea() is not { } main) return;
        if (Intersects(bounds, main))
        {
            Log.Warn($"清场时主屏区域与虚拟屏「{ScreenName}」#{id} 重叠，跳过挪回");
            return;
        }

        var snapshot = await Windows.SnapshotAsync();
        foreach (var (key, frame) in snapshot.OrderBy(kv => kv.Key.Pid).ThenBy(kv => kv.Key.Handle))
        {
            if (skipKeys is not null && skipKeys.Contains(key)) continue;
            if (!bounds.Contains(frame.Center)) continue;
            double w = Math.Min(frame.Width, main.Width);
            double h = Math.Min(frame.Height, main.Height);
            double x = main.X + Math.Max(0, (main.Width - w) / 2.0);
            double y = main.Y + Math.Max(0, (main.Height - h) / 2.0);
            _ = await Windows.MoveAsync(key, new RectD(x, y, w, h));
        }
    }

    public async Task<PhoneRecord?> PutBackAsync(
        PhoneRecord record,
        RestoreRecordStore<PhoneRecord>? ledger = null,
        bool restoringState = true,
        bool settleLedger = true)
    {
        return await PutBackAsync(Env, record, ledger, State.Notice, n => SetNotice(n), restoringState, settleLedger);
    }

    public static async Task<PhoneRecord?> PutBackAsync(
        DeskEnvironment env,
        PhoneRecord record,
        RestoreRecordStore<PhoneRecord>? ledger,
        DeskNotice? currentNotice,
        Action<DeskNotice?> setNotice,
        bool restoringState = true,
        bool settleLedger = true)
    {
        int zoom = record.Zoom;
        if (zoom != 0)
        {
            if (!await env.Windows.ZoomAsync(record.Window, -zoom))
                return await StuckOrGoneAsync(env, record, "缩不回字号", ledger, setNotice, settleLedger);
            record.Zoom = 0;
            if (ledger is not null) WriteRecord(record, ledger);
        }

        var look = await env.Windows.LookAsync(record.Window);
        if (look is null)
            return await StuckOrGoneAsync(env, record, "读不到", ledger, setNotice, settleLedger);
        if (look.FullScreen)
            await env.Windows.SetFullScreenAsync(record.Window, false);

        var got = await env.Windows.MoveAsync(record.Window, record.Original);
        if (got is null)
            return await StuckOrGoneAsync(env, record, "挪不动", ledger, setNotice, settleLedger);

        if (restoringState && record.WasFullScreen)
        {
            await env.Timeline.SleepAsync(SettleDelay);
            await env.Windows.SetFullScreenAsync(record.Window, true);
        }
        else if (restoringState && record.WasMinimized)
        {
            await env.Windows.SetMinimizedAsync(record.Window, true);
        }

        if (settleLedger && ledger is not null)
            SettleLedger(ledger);
        Log.Info($"{record.Label} 已放回原位");
        return null;
    }

    public static async Task<PhoneRecord?> PutBackLeftoverFromLedgerAsync(
        DeskEnvironment env,
        RestoreRecordStore<PhoneRecord> ledger,
        Action<DeskNotice?>? setNotice = null,
        IReadOnlySet<WindowKey>? skip = null)
    {
        if (ledger.Pending() is not { } record) return null;
        if (skip is not null && skip.Contains(record.Window)) return null;
        if (!await env.Windows.ExistsAsync(record.Window))
        {
            Log.Info($"还原记录里的 {record.Label} 已经不在了，等它回来再还");
            await LeaveBehindAsync(env, record, ledger, setNotice);
            return null;
        }
        Log.Info($"按还原记录把 {record.Label} 放回 {record.Original.Short}");
        return await PutBackAsync(env, record, ledger, null, n => setNotice?.Invoke(n));
    }

    public static async Task<PhoneRecord?> StuckOrGoneAsync(
        DeskEnvironment env,
        PhoneRecord record,
        string what,
        RestoreRecordStore<PhoneRecord>? ledger,
        Action<DeskNotice?>? setNotice,
        bool settleLedger = true)
    {
        if (!await env.Windows.ExistsAsync(record.Window))
        {
            Log.Info($"{record.Label}（窗口 {record.Window.Handle}）已经关了，等它回来再还");
        }
        else if (await env.Windows.WithdrawnAsync(record.Window))
        {
            Log.Info($"{record.Label}（窗口 {record.Window.Handle}）被 App 收起来了（{what}），等它再拿出来时还");
        }
        else
        {
            Log.Warn($"{record.Label} 还在，但{what}，还原记录留着，稍后再放回");
            return record;
        }

        await LeaveBehindAsync(env, record, ledger, setNotice, settleLedger);
        return null;
    }

    public static async Task LeaveBehindAsync(
        DeskEnvironment env,
        PhoneRecord record,
        RestoreRecordStore<PhoneRecord>? ledger,
        Action<DeskNotice?>? setNotice,
        bool settleLedger = true)
    {
        if (record.Filled is not null || record.Zoom != 0)
        {
            if (record.Zoom != 0)
            {
                switch (ZoomBook.ScopeOf(record.AppId))
                {
                    case ZoomScope.App:
                        if (!await env.Apps.IsRunningAsync(record.Window.Pid) || await RepayAppZoomAsync(env, record))
                            record.Zoom = 0;
                        break;
                    case ZoomScope.Workspace:
                        setNotice?.Invoke(new DeskNotice.ZoomLeftBehind(record.App, record.Zoom));
                        break;
                }
            }
            env.LeftBehind.Add(new LeftBehindEntry { Record = record, Since = DateTimeOffset.Now });
            env.LeftBehind.Prune(DateTimeOffset.Now);
            env.SaveLeftBehind();
        }

        if (settleLedger && ledger is not null)
            SettleLedger(ledger);
    }

    public static async Task<bool> RepayAppZoomAsync(DeskEnvironment env, PhoneRecord record)
    {
        var other = (await env.Windows.ShownWindowsAsync(record.Window.Pid))
            .FirstOrDefault(w => w.Key != record.Window);
        if (other is null) return false;
        return await env.Windows.ZoomAsync(other.Key, -record.Zoom);
    }

    public static bool WriteRecord(PhoneRecord record, RestoreRecordStore<PhoneRecord> ledger)
    {
        try
        {
            ledger.Record(record);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"还原记录写不进去：{ex.Message}");
            return false;
        }
    }

    public static void SettleLedger(RestoreRecordStore<PhoneRecord> ledger)
    {
        try
        {
            ledger.Settle();
        }
        catch (Exception ex)
        {
            Log.Error($"还原记录删不掉：{ex.Message}");
        }
    }

    internal static bool OriginOnScreen(RectD frame, RectD screenBounds) =>
        frame.X >= screenBounds.MinX - 2.0
        && frame.X < screenBounds.MaxX + 2.0
        && frame.Y >= screenBounds.MinY - 2.0
        && frame.Y < screenBounds.MaxY + 2.0;

    internal static bool Intersects(RectD a, RectD b) =>
        a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
        && a.MinX < b.MaxX && a.MaxX > b.MinX
        && a.MinY < b.MaxY && a.MaxY > b.MinY;
}
