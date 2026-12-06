using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SnugWin.Core.Config;
using SnugWin.Core.Persistence;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Session;
using SnugWin.Core.Support;
using SnugWin.Core.Touch;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class UpstreamV210SyncTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SnugPaths _paths;

    public UpstreamV210SyncTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "snugwin-v210-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _paths = new SnugPaths(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ScreenResolution_ComputerReturnsNull()
    {
        var mac = new PhoneChoice("1080P", new PhoneScreenSpecData(1080, 1920), DeviceKind.Computer);
        Assert.Null(ScreenResolution.Create(mac, ScreenOrientation.Landscape, UURemote.Viewport));
    }

    [Fact]
    public void ScreenResolution_IPhone17ProMaxPortrait_ComputesRangeSharpestAndClarity()
    {
        var iphone = new PhoneChoice("iPhone 17 Pro Max", new PhoneScreenSpecData(1320, 2868, 440), DeviceKind.Phone);
        var res = ScreenResolution.Create(iphone, ScreenOrientation.Portrait, UURemote.Viewport);
        Assert.NotNull(res);
        Assert.Equal(540, res!.MinWidth);
        Assert.Equal(1080, res.MaxWidth);
        Assert.Equal(1320, res.Pixels);
        Assert.Equal(660, res.Sharpest);

        var soft = res.ClarityAt(540);
        Assert.NotNull(soft);
        Assert.Equal(ResolutionClarityKind.Soft, soft!.Value.Kind);
        Assert.Equal(81, soft.Value.Percent);
        Assert.False(soft.Value.IsSharp);

        var sharpest = res.ClarityAt(660);
        Assert.NotNull(sharpest);
        Assert.Equal(ResolutionClarityKind.Sharpest, sharpest!.Value.Kind);
        Assert.True(sharpest.Value.IsSharp);

        var beyond = res.ClarityAt(720);
        Assert.NotNull(beyond);
        Assert.Equal(ResolutionClarityKind.Beyond, beyond!.Value.Kind);
        Assert.True(beyond.Value.IsSharp);
    }

    [Fact]
    public void ScreenResolution_AspectRatioOnly_HasNullPixelsAndClarity()
    {
        var customRatio = new PhoneChoice(null, PhoneScreenSpecData.Custom(9, 20)!, DeviceKind.Phone);
        var res = ScreenResolution.Create(customRatio, ScreenOrientation.Portrait, UURemote.Viewport);
        Assert.NotNull(res);
        Assert.Null(res!.Pixels);
        Assert.Null(res.Sharpest);
        Assert.Null(res.ClarityAt(res.MinWidth));
    }

    [Fact]
    public void ScreenResolution_MagneticSnapEndpointsAndStepping_AreConsistent()
    {
        // Sharpest at 545 (adjacent to lower bound 540) to test both magnetic snap and endpoint reachability
        var tight = new PhoneChoice("Tight", new PhoneScreenSpecData(1090, 2400, 400), DeviceKind.Phone);
        var res = ScreenResolution.Create(tight, ScreenOrientation.Portrait, UURemote.Viewport);
        Assert.NotNull(res);
        Assert.Equal(540, res!.MinWidth);
        Assert.Equal(545, res.Sharpest);

        // Lower and upper endpoints stay reachable even when sharpest is adjacent
        Assert.Equal(res.MinWidth, res.Snapped(res.MinWidth));
        Assert.Equal(res.MaxWidth, res.Snapped(res.MaxWidth));
        // Values near sharpest snap magnetically to sharpest
        Assert.Equal(545, res.Snapped(547));
        Assert.Equal(545, res.Snapped(550));
        // Snapping is idempotent
        for (int v = res.MinWidth; v <= res.MaxWidth; v++)
        {
            int once = res.Snapped(v);
            Assert.Equal(once, res.Snapped(once));
        }

        // Stepping up from 545 never gets stuck in magnetic zone
        int steppedUp = res.Stepped(545, up: true);
        Assert.True(steppedUp > 545);
        int steppedDown = res.Stepped(steppedUp, up: false);
        Assert.True(steppedDown < steppedUp);
    }

    [Fact]
    public void ScreenResolution_StoredAndWidthFromStored_RoundTripsAndClamps()
    {
        var iphone = PhoneChoice.Standard;
        var res = ScreenResolution.Create(iphone, ScreenOrientation.Portrait, UURemote.Viewport)!;

        Assert.Null(res.Stored(res.MinWidth));
        Assert.Equal(660, res.Stored(660));
        Assert.Equal(res.MinWidth, res.WidthFromStored(null));
        Assert.Equal(res.MinWidth, res.WidthFromStored(100));
        Assert.Equal(res.MaxWidth, res.WidthFromStored(9999));
        Assert.Equal(660, res.WidthFromStored(660));
    }

    [Fact]
    public void ScreenResolution_FoldableLandscape_FullScreenVsToolbarViewport()
    {
        var findN5 = new PhoneChoice("OPPO Find N5 内屏", new PhoneScreenSpecData(2248, 2480), DeviceKind.Phone);

        var full = ScreenResolution.Create(findN5, ScreenOrientation.Landscape, RemoteViewport.FullScreen);
        Assert.NotNull(full);
        Assert.Equal(800, full!.MinWidth);
        Assert.Equal(1600, full.MaxWidth);
        Assert.Equal(1240, full.Sharpest);
        Assert.Equal(new ResolutionClarity(ResolutionClarityKind.Soft, 64), full.ClarityAt(800));

        var toolbar = ScreenResolution.Create(findN5, ScreenOrientation.Landscape, UURemote.Viewport);
        Assert.NotNull(toolbar);
        Assert.Equal(800, toolbar!.MinWidth);
        Assert.Equal(1600, toolbar.MaxWidth);
        Assert.Equal(807, toolbar.Sharpest);
        Assert.Equal(new ResolutionClarity(ResolutionClarityKind.Soft, 99), toolbar.ClarityAt(800));
    }

    [Fact]
    public void ScreenConfig_WithDevice_ResetsBaseWidthOnlyOnDeviceChange_AndOmitsNullInJson()
    {
        var devA = new PhoneChoice("iPhone 17 Pro Max", new PhoneScreenSpecData(1320, 2868, 440), DeviceKind.Phone);
        var devB = new PhoneChoice("iPhone 16 Pro", new PhoneScreenSpecData(1206, 2622, 402), DeviceKind.Phone);

        var cfg = new ScreenConfig { Device = devA, BaseWidth = 660 };
        Assert.Equal(660, cfg.WithDevice(devA).BaseWidth);
        Assert.Null(cfg.WithDevice(devB).BaseWidth);

        string jsonWithWidth = JsonSerializer.Serialize(cfg);
        Assert.Contains("\"baseWidth\":660", jsonWithWidth);

        string jsonDefault = JsonSerializer.Serialize(cfg with { BaseWidth = null });
        Assert.DoesNotContain("baseWidth", jsonDefault);
    }

    [Fact]
    public void ScreenFit_ChosenWidth_ClampsToValidRangeAndKeepsRatio()
    {
        var ipad = new PhoneChoice("iPad Pro 11", new PhoneScreenSpecData(1668, 2420, 834), DeviceKind.Tablet);
        var defFit = ScreenFit.FromDevice(ipad.Screen, DeviceKind.Tablet, ScreenOrientation.Landscape, UURemote.Viewport);
        var customFit = ScreenFit.FromDevice(ipad.Screen, DeviceKind.Tablet, ScreenOrientation.Landscape, UURemote.Viewport, width: defFit.BaseWidth + 120);
        var tooLowFit = ScreenFit.FromDevice(ipad.Screen, DeviceKind.Tablet, ScreenOrientation.Landscape, UURemote.Viewport, width: 100);
        var tooHighFit = ScreenFit.FromDevice(ipad.Screen, DeviceKind.Tablet, ScreenOrientation.Landscape, UURemote.Viewport, width: 9999);

        Assert.Equal(defFit.Ratio, customFit.Ratio, precision: 6);
        Assert.Equal(defFit.BaseWidth + 120, customFit.BaseWidth);
        Assert.Equal(defFit.BaseWidth, tooLowFit.BaseWidth);
        Assert.Equal(defFit.Widths[^1], tooHighFit.BaseWidth);
    }

    [Fact]
    public void LeftBehindBook_V291_DeduplicatesAndMatchesSameWindowKeyEvenIfSizeChanged()
    {
        var book = new LeftBehindBook();
        var key = new WindowKey(42, 0xABCD);
        var rec = new PhoneRecord
        {
            Window = key,
            App = "WeChat",
            Label = "WeChat",
            AppId = "WeChat.exe",
            Title = "微信",
            Original = new RectD(100, 100, 900, 700),
            Filled = new RectD(2000, 0, 1080, 1900)
        };

        book.Add(new LeftBehindEntry { Record = rec, Since = DateTimeOffset.UtcNow });
        book.Add(new LeftBehindEntry { Record = rec, Since = DateTimeOffset.UtcNow.AddSeconds(5) });
        Assert.Single(book.Entries);

        // Same WindowKey matches even if OS/app resized the window while hidden
        var resizedSize = new SizeD(600, 500);
        Assert.True(book.Awaits("WeChat.exe", key, resizedSize));
        var winInfo = new WindowInfo(key, "WeChat", "WeChat.exe", "微信");
        Assert.Equal(0, book.Match(winInfo, new RectD(100, 100, 600, 500)));

        // Different WindowKey still requires filled size match
        var otherKey = new WindowKey(42, 0x9999);
        Assert.False(book.Awaits("WeChat.exe", otherKey, resizedSize));
        Assert.Null(book.Match(new WindowInfo(otherKey, "WeChat", "WeChat.exe", "微信"), new RectD(100, 100, 600, 500)));
        Assert.Equal(0, book.Match(new WindowInfo(otherKey, "WeChat", "WeChat.exe", "微信"), new RectD(100, 100, 1080, 1900)));
    }

    [Fact]
    public async Task PhoneDesk_V291_TransientUnshownDuringFullscreenAnimation_StaysPlaced()
    {
        var displays = new FakeDisplays();
        var windows = new FakeWindows();
        var apps = new FakeApps();
        var timeline = new InstantTimeline();
        var desk = new PhoneDesk(displays, windows, apps, _paths, timeline);

        desk.SetWanted(true);
        await desk.IdleAsync();

        var win = new WindowInfo(new WindowKey(10, 100), "Code", "Code.exe", "Workspace");
        windows.Add(win, new RectD(100, 100, 800, 600));

        desk.Pull(win);
        await desk.IdleAsync();
        Assert.False(desk.State.ListVisible);

        // Simulate transient unshown on first IsShownAsync check, then shown again on confirm check
        windows.ShownSequence[win.Key] = new Queue<bool>([false, true]);
        desk.VerifyPlacement();
        await desk.IdleAsync();

        Assert.False(desk.State.ListVisible);
        Assert.Equal(win.Key, desk.State.Placed?.Window.Key);
    }

    [Fact]
    public async Task PhoneDesk_V291_WithdrawnWindow_MovesToLeftBehindAndAllowsNextPull()
    {
        var displays = new FakeDisplays();
        var windows = new FakeWindows();
        var apps = new FakeApps();
        var timeline = new InstantTimeline();
        var leftBehind = new LeftBehindBook();
        var desk = new PhoneDesk(displays, windows, apps, _paths, timeline, sharedLeftBehind: leftBehind);

        desk.SetWanted(true);
        await desk.IdleAsync();

        var wechat = new WindowInfo(new WindowKey(20, 200), "WeChat", "WeChat.exe", "微信");
        var term = new WindowInfo(new WindowKey(21, 201), "PowerShell", "pwsh.exe", "PS");
        windows.Add(wechat, new RectD(50, 50, 900, 650));
        windows.Add(term, new RectD(120, 120, 800, 600));

        desk.Pull(wechat);
        await desk.IdleAsync();
        Assert.False(desk.State.ListVisible);

        // User clicks X on WeChat -> app hides window (Exists=true, IsShown=false, Withdrawn=true, Look=null)
        windows.Withdraw(wechat.Key);
        desk.VerifyPlacement();
        await desk.IdleAsync();

        Assert.Null(desk.State.Placed);
        Assert.True(desk.State.ListVisible);
        Assert.Single(leftBehind.Entries);
        Assert.Equal(wechat.Key, leftBehind.Entries[0].Record.Window);

        // Pulling another window afterwards works with zero WindowUnresponsive notice
        desk.Pull(term);
        await desk.IdleAsync();
        Assert.Null(desk.State.Notice);
        Assert.Equal(term.Key, desk.State.Placed?.Window.Key);
    }

    [Fact]
    public async Task PhoneDesk_V291_FullscreenOnVirtualScreen_ExitsFullscreenBeforePutBack()
    {
        var displays = new FakeDisplays();
        var windows = new FakeWindows();
        var apps = new FakeApps();
        var timeline = new InstantTimeline();
        var desk = new PhoneDesk(displays, windows, apps, _paths, timeline);

        desk.SetWanted(true);
        await desk.IdleAsync();

        var win = new WindowInfo(new WindowKey(30, 300), "Browser", "msedge.exe", "Docs");
        windows.Add(win, new RectD(80, 80, 1000, 700));

        desk.Pull(win);
        await desk.IdleAsync();

        // User enters fullscreen while window is on the virtual display
        windows.SetStateFullScreen(win.Key, true);
        windows.Actions.Clear();

        desk.PutBack();
        await desk.IdleAsync();

        int exitFsIdx = windows.Actions.IndexOf($"fs:{win.Key.Handle}:False");
        int moveIdx = windows.Actions.IndexOf($"move:{win.Key.Handle}");
        Assert.True(exitFsIdx >= 0, "Expected SetFullScreenAsync(false) before moving window back");
        Assert.True(moveIdx > exitFsIdx, "Expected SetFullScreenAsync(false) to happen before MoveAsync");
    }

    [Fact]
    public async Task PhoneDesk_V210_ReshapeOnlyResolution_DoesNotEmitReshapedNotice()
    {
        var displays = new FakeDisplays();
        var windows = new FakeWindows();
        var apps = new FakeApps();
        var timeline = new InstantTimeline();
        var iphone = new PhoneChoice("iPhone 17 Pro Max", new PhoneScreenSpecData(1320, 2868, 440), DeviceKind.Phone);
        var defaultFit = ScreenFit.FromDevice(iphone.Screen, DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);
        var desk = new PhoneDesk(displays, windows, apps, _paths, timeline, fit: defaultFit);

        desk.SetWanted(true);
        await desk.IdleAsync();

        // Change resolution (same aspect ratio, wider BaseWidth) -> NO Reshaped notice
        var sharperFit = ScreenFit.FromDevice(iphone.Screen, DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport, width: 660);
        desk.SetFit(sharperFit);
        await desk.IdleAsync();
        Assert.Null(desk.State.Notice);
        Assert.Equal(660, displays.FitOf(desk.State.DisplayId!.Value)!.BaseWidth);

        // Change aspect ratio (different model/ratio) -> DOES emit Reshaped notice
        var differentRatio = ScreenFit.FromDevice(new PhoneScreenSpecData(1080, 1920, 360), DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);
        desk.SetFit(differentRatio);
        await desk.IdleAsync();
        Assert.IsType<DeskNotice.Reshaped>(desk.State.Notice);
    }

    private sealed class InstantTimeline : ITimeline
    {
        public double Now { get; private set; }
        public Task SleepAsync(double seconds, CancellationToken ct = default)
        {
            Now += Math.Max(0, seconds);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDisplays : IPhoneDisplays
    {
        private readonly Dictionary<uint, ScreenFit> _fits = new();
        private readonly Dictionary<uint, int> _widths = new();
        private uint _nextId = 100;

        public Task<uint> CreateAsync(ScreenFit fit, CancellationToken ct = default)
        {
            uint id = ++_nextId;
            _fits[id] = fit;
            _widths[id] = fit.BaseWidth;
            return Task.FromResult(id);
        }

        public Task<bool> ReshapeAsync(uint displayId, ScreenFit fit, CancellationToken ct = default)
        {
            if (!_fits.ContainsKey(displayId)) return Task.FromResult(false);
            _fits[displayId] = fit;
            _widths[displayId] = fit.BaseWidth;
            return Task.FromResult(true);
        }

        public ScreenFit? FitOf(uint displayId) => _fits.TryGetValue(displayId, out var f) ? f : null;
        public Task<bool> RetireAsync(uint displayId, CancellationToken ct = default) => Task.FromResult(_fits.Remove(displayId));
        public bool IsOnline(uint displayId) => _fits.ContainsKey(displayId);
        public int? WidthOf(uint displayId) => _widths.TryGetValue(displayId, out var w) ? w : null;
        public Task SetWidthAsync(uint displayId, int width, CancellationToken ct = default)
        {
            _widths[displayId] = width;
            return Task.CompletedTask;
        }
        public RectD? BoundsOf(uint displayId)
        {
            if (!_fits.TryGetValue(displayId, out var fit)) return null;
            var (pw, ph) = fit.PixelSize(_widths[displayId]);
            return new RectD(2000, 0, pw, ph);
        }
        public RectD? WindowAreaOf(uint displayId) => BoundsOf(displayId);
        public RectD? MainArea() => new RectD(0, 0, 1920, 1080);
        public IReadOnlyList<OtherDisplay> OtherDisplays() => [];
        public Task SetModeAsync(uint displayId, DisplayModeInfo mode, bool permanently, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeWindows : IWindowControl
    {
        private sealed class Entry
        {
            public required WindowInfo Info;
            public RectD Frame;
            public bool FullScreen;
            public bool Minimized;
            public bool Withdrawn;
        }

        private readonly Dictionary<WindowKey, Entry> _entries = new();
        public Dictionary<WindowKey, Queue<bool>> ShownSequence { get; } = new();
        public List<string> Actions { get; } = new();

        public void Add(WindowInfo info, RectD frame) =>
            _entries[info.Key] = new Entry { Info = info, Frame = frame };

        public void Withdraw(WindowKey key)
        {
            if (_entries.TryGetValue(key, out var e)) e.Withdrawn = true;
        }

        public void SetStateFullScreen(WindowKey key, bool on)
        {
            if (_entries.TryGetValue(key, out var e)) e.FullScreen = on;
        }

        public Task<bool> ExistsAsync(WindowKey window) => Task.FromResult(_entries.ContainsKey(window));

        public Task<bool> IsShownAsync(WindowKey window)
        {
            if (ShownSequence.TryGetValue(window, out var q) && q.Count > 0)
                return Task.FromResult(q.Dequeue());
            return Task.FromResult(_entries.TryGetValue(window, out var e) && !e.Withdrawn && !e.Minimized);
        }

        public Task<bool> WithdrawnAsync(WindowKey window) =>
            Task.FromResult(_entries.TryGetValue(window, out var e) && e.Withdrawn);

        public Task<WindowLook?> LookAsync(WindowKey window)
        {
            if (!_entries.TryGetValue(window, out var e) || e.Withdrawn)
                return Task.FromResult<WindowLook?>(null);
            return Task.FromResult<WindowLook?>(new WindowLook(e.Frame, e.FullScreen, e.Minimized));
        }

        public Task<RectD?> MoveAsync(WindowKey window, RectD frame)
        {
            Actions.Add($"move:{window.Handle}");
            if (!_entries.TryGetValue(window, out var e) || e.Withdrawn)
                return Task.FromResult<RectD?>(null);
            e.Frame = frame;
            return Task.FromResult<RectD?>(frame);
        }

        public Task SetFullScreenAsync(WindowKey window, bool on)
        {
            Actions.Add($"fs:{window.Handle}:{on}");
            if (_entries.TryGetValue(window, out var e)) e.FullScreen = on;
            return Task.CompletedTask;
        }

        public Task SetMinimizedAsync(WindowKey window, bool on)
        {
            if (_entries.TryGetValue(window, out var e)) e.Minimized = on;
            return Task.CompletedTask;
        }

        public Task FocusAsync(WindowKey window) => Task.CompletedTask;
        public Task<bool> ZoomAsync(WindowKey window, int steps) => Task.FromResult(true);
        public Task<IReadOnlyList<WindowInfo>> ShownWindowsAsync(int pid) =>
            Task.FromResult<IReadOnlyList<WindowInfo>>(_entries.Values.Where(e => e.Info.Key.Pid == pid && !e.Withdrawn).Select(e => e.Info).ToList());
        public Task<WindowInfo?> AskingWindowAsync(int pid) => Task.FromResult<WindowInfo?>(null);
        public Task<bool> CloseAsync(WindowKey window) => Task.FromResult(_entries.Remove(window));
        public Task<RectD?> CloseButtonAsync(WindowKey window) => Task.FromResult<RectD?>(null);
        public Task<Dictionary<WindowKey, RectD>> FramesAsync(int pid) =>
            Task.FromResult(_entries.Values.Where(e => e.Info.Key.Pid == pid && !e.Withdrawn).ToDictionary(e => e.Info.Key, e => e.Frame));
        public Task<Dictionary<WindowKey, RectD>> SnapshotAsync() =>
            Task.FromResult(_entries.Values.Where(e => !e.Withdrawn).ToDictionary(e => e.Info.Key, e => e.Frame));
        public Task RestoreAsync(IReadOnlyDictionary<WindowKey, RectD> snapshot, WindowKey? except) => Task.CompletedTask;
    }

    private sealed class FakeApps : IAppControl
    {
        public Task<int?> PidOfAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<IReadOnlyList<int>> PidsAsync(string appId) => Task.FromResult<IReadOnlyList<int>>([]);
        public Task<int?> OpenAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<bool> NewWindowAsync(int pid) => Task.FromResult(false);
        public Task<bool> QuitAsync(int pid) => Task.FromResult(true);
        public Task<bool> ForceQuitAsync(int pid) => Task.FromResult(true);
        public Task<bool> IsRunningAsync(int pid) => Task.FromResult(true);
    }
}
