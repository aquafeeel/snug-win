using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SnugWin.Core.Persistence;
using SnugWin.Core.Support;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Desktop-mode screen controller: behaves like a regular external monitor where multiple
/// windows can be moved and centered without fullscreen stretching, zooming, or resolution switching.
/// </summary>
internal sealed class DesktopDesk : IDeskMode
{
    private readonly DeskCore _core;
    private readonly DeskEnvironment _env;
    private readonly JsonFileStore<List<PhoneRecord>> _broughtFile;
    private readonly Dictionary<WindowKey, PhoneRecord> _brought = new();

    public ScreenBehavior Behavior => ScreenBehavior.Desktop;
    public IReadOnlySet<WindowKey> Held => new HashSet<WindowKey>(_brought.Keys);
    public bool HasBrought(WindowKey key) => _brought.ContainsKey(key);
    public IReadOnlyList<WindowKey> BroughtKeysForPid(int pid) =>
        _brought.Keys.Where(k => k.Pid == pid).OrderBy(k => k.Handle).ToList();

    public DesktopDesk(DeskCore core)
    {
        _core = core;
        _env = core.Env;
        _broughtFile = new JsonFileStore<List<PhoneRecord>>(core.Paths.BroughtFileForScreen(core.ScreenId));
    }

    public void InitializeState() => SyncMode();

    private void SyncMode() =>
        _core.UpdateMode(new DeskModeState.Desktop(new HashSet<WindowKey>(_brought.Keys)));

    public async Task<bool> FocusAsync(WindowInfo window)
    {
        if (_core.ReadyDisplay($"切换到 {window.Label}", withHomeBar: false) is not { } id
            || _env.Displays.BoundsOf(id) is not { } bounds)
        {
            _core.SetNotice(new DeskNotice.ScreenNotReady());
            return true;
        }
        if (await _core.ReachAsync(window) is not { } look) return true;
        if (look.Minimized || !bounds.Contains(look.Frame.Center))
            return false;
        await _env.Windows.FocusAsync(window.Key);
        Log.Info($"切换到 {window.Label}{(look.FullScreen ? "（全屏）" : "")}");
        return true;
    }

    public async Task PlaceAsync(WindowInfo window, bool zoom = true, DeskHandover? handover = null)
    {
        double started = _env.Timeline.Now;
        if (_core.ReadyDisplay($"将 {window.Label} 移至此屏幕", withHomeBar: false) is not { } id
            || _env.Displays.WindowAreaOf(id, withHomeBar: false) is not { } area)
        {
            _core.SetNotice(new DeskNotice.ScreenNotReady());
            return;
        }
        if (await _core.ReachAsync(window) is not { } look) return;

        PhoneRecord? existingRecord = _brought.TryGetValue(window.Key, out var prev) ? prev : null;
        PhoneRecord? transferred = existingRecord is null ? handover?.Record : null;
        PhoneRecord record = existingRecord
            ?? (transferred is not null
                ? transferred with { Window = window.Key }
                : new PhoneRecord
                {
                    Window = window.Key,
                    App = window.AppName,
                    Label = window.Label,
                    Original = _env.OriginalFrame(look.Frame, id),
                    WasFullScreen = look.FullScreen,
                    WasMinimized = look.Minimized,
                    Zoom = 0,
                    AppId = window.AppId,
                    Title = window.Title
                });

        _brought[window.Key] = record;
        if (!SaveBrought())
        {
            if (existingRecord is null) _brought.Remove(window.Key);
            _core.SetNotice(new DeskNotice.RecordUnwritable());
            return;
        }
        handover?.Release();
        SyncMode();

        if (look.Minimized) await _env.Windows.SetMinimizedAsync(window.Key, false);
        if (look.FullScreen)
        {
            await _env.Windows.SetFullScreenAsync(window.Key, false);
            if (existingRecord is null && transferred is null && (await _env.Windows.LookAsync(window.Key))?.Frame is { } windowed)
            {
                record.Original = _env.OriginalFrame(windowed, id);
                SaveBrought();
            }
        }

        var currentFrame = (await _env.Windows.LookAsync(window.Key))?.Frame ?? look.Frame;
        double targetW = Math.Clamp(currentFrame.Width > 10 ? currentFrame.Width : area.Width * 0.8, 320, area.Width);
        double targetH = Math.Clamp(currentFrame.Height > 10 ? currentFrame.Height : area.Height * 0.8, 240, area.Height);
        var targetRect = new RectD(
            Math.Round(area.X + Math.Max(0, (area.Width - targetW) / 2.0)),
            Math.Round(area.Y + Math.Max(0, (area.Height - targetH) / 2.0)),
            Math.Round(targetW),
            Math.Round(targetH));

        var bounds = _env.Displays.BoundsOf(id) ?? area;
        var got = await _core.RelayMoveAsync(window.Key, targetRect, bounds);
        if (got is null || !bounds.Contains(got.Value.Center))
        {
            var notice = await _env.UnreachableAsync(window);
            Log.Warn($"{window.Label} 无法移至桌面模式屏幕「{_core.ScreenName}」，放回原位");
            await PutBackBroughtAsync(window.Key);
            _core.SetNotice(notice);
            return;
        }

        await _env.Windows.FocusAsync(window.Key);
        Log.Info($"{window.Label} 已移至「{_core.ScreenName}」（{_env.Timeline.Now - started:0.0}s）：原位 {record.Original.Short}，当前 {got.Value.Short}");
    }

    public DeskHandover? Lend(WindowKey window)
    {
        if (!_brought.TryGetValue(window, out var record)) return null;
        return new DeskHandover(record, () => Release(window));
    }

    private void Release(WindowKey window)
    {
        if (!_brought.Remove(window)) return;
        SaveBrought();
        SyncMode();
    }

    public async Task PutBackBroughtAsync(WindowKey key)
    {
        if (!_brought.TryGetValue(key, out var record)) return;

        if (await _core.PutBackAsync(record, ledger: null, restoringState: true, settleLedger: false) is { } left)
        {
            _brought[key] = left;
            _core.SetNotice(new DeskNotice.WindowUnresponsive(left.App));
        }
        else
        {
            _brought.Remove(key);
        }
        SaveBrought();
        SyncMode();
    }

    public async Task ReturnAllAsync()
    {
        if (_brought.Count == 0) return;
        foreach (var key in _brought.Keys.OrderBy(k => k.Pid).ThenBy(k => k.Handle).ToList())
            await PutBackBroughtAsync(key);
    }

    public async Task VacateAsync()
    {
        await ReturnAllAsync();
        // Keep unreturnable brought records persisted in _broughtFile so startup Recover() restores them,
        // while clearing live tracking for the desktop session being torn down or switched.
        _brought.Clear();
        SyncMode();
        _core.SetNotice(null);
    }

    public async Task VerifyAsync()
    {
        if (_brought.Count == 0 || _core.DisplayId is not { } id || _env.Displays.BoundsOf(id) is not { } bounds)
            return;

        bool changed = false;
        foreach (var key in _brought.Keys.OrderBy(k => k.Pid).ThenBy(k => k.Handle).ToList())
        {
            if (!_brought.TryGetValue(key, out var record)) continue;
            if (!await _env.Windows.ExistsAsync(key))
            {
                Log.Info($"桌面屏上的 {record.Label}（窗口 {key.Handle}）已在外部关闭，不再记录原处");
                _brought.Remove(key);
                changed = true;
                continue;
            }
            var look = await _env.Windows.LookAsync(key);
            if (look is null)
            {
                if (await _env.Windows.WithdrawnAsync(key))
                {
                    await _env.Timeline.SleepAsync(DeskCore.UnshownConfirm);
                    if (await _env.Windows.WithdrawnAsync(key))
                    {
                        Log.Info($"桌面屏上的 {record.Label}（窗口 {key.Handle}）被应用收起，视为外部关闭，不再记录原处");
                        _brought.Remove(key);
                        changed = true;
                    }
                }
                continue;
            }
            if (!look.Minimized && !bounds.Contains(look.Frame.Center))
            {
                Log.Info($"桌面屏上的 {record.Label} 已移往其他屏幕（{look.Frame.Short}），不再拽回");
                _brought.Remove(key);
                changed = true;
            }
        }
        if (changed)
        {
            SaveBrought();
            SyncMode();
        }
    }

    public Task MatchWidthAsync() => Task.CompletedTask;
    public Task RecheckAsync() => Task.CompletedTask;
    public Task RefitAsync() => Task.CompletedTask;

    public async Task RecoverLeftoverAsync()
    {
        if (_brought.Count == 0 && _broughtFile.LoadOrQuarantine() is { Count: > 0 } savedBrought)
        {
            foreach (var rec in savedBrought)
                _brought[rec.Window] = rec;
            await ReturnAllAsync();
        }
    }

    public static async Task RecoverFileAsync(DeskEnvironment env, string filePath, IReadOnlySet<WindowKey>? skip = null)
    {
        var store = new JsonFileStore<List<PhoneRecord>>(filePath);
        if (store.LoadOrQuarantine() is not { Count: > 0 } saved) return;

        var remaining = new List<PhoneRecord>();
        foreach (var rec in saved.OrderBy(r => r.Window.Pid).ThenBy(r => r.Window.Handle))
        {
            if (skip is not null && skip.Contains(rec.Window))
            {
                remaining.Add(rec);
                continue;
            }
            if (!await env.Windows.ExistsAsync(rec.Window))
            {
                await DeskCore.LeaveBehindAsync(env, rec, ledger: null, setNotice: null, settleLedger: false);
                continue;
            }
            if (await DeskCore.PutBackAsync(env, rec, ledger: null, null, _ => { }, restoringState: true, settleLedger: false) is { } stuck)
                remaining.Add(stuck);
        }

        try
        {
            if (remaining.Count == 0)
                store.Delete();
            else
                store.Save(remaining);
        }
        catch (Exception ex)
        {
            Log.Error($"桌面屏还原记录更新失败：{ex.Message}");
        }
    }

    private bool SaveBrought()
    {
        try
        {
            if (_brought.Count == 0)
                _broughtFile.Delete();
            else
                _broughtFile.Save(_brought.Values.ToList());
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"桌面屏还原记录保存失败：{ex.Message}");
            return false;
        }
    }
}
