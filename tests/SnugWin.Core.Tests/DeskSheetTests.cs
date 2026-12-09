using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SnugWin.Core.Persistence;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Session;
using Xunit;

namespace SnugWin.Core.Tests;

/// <summary>
/// Port of upstream <c>DeskSheetTests.swift</c> (#89) verifying automatic touch-mode width stepping
/// for attached modal/file dialogs (Open/Save panels) across placement, verify, reveal, refit, and HiDPI.
/// </summary>
public sealed class DeskSheetTests
{
    private static readonly SizeD OpenPanel = new(882, 448);
    private static readonly WindowInfo Explorer = new(new WindowKey(100, 8), "Explorer", "explorer.exe", "Documents");

    private sealed class FakeTimeline : ITimeline
    {
        public double Now { get; set; }
        public Task SleepAsync(double seconds, CancellationToken ct = default)
        {
            Now += Math.Max(0, seconds);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDisplays : IPhoneDisplays
    {
        private readonly List<string> _journal;
        private readonly double _scale;
        public Dictionary<uint, ScreenFit> Fits { get; } = new();
        public Dictionary<uint, int> Widths { get; } = new();
        private uint _nextId = 100;

        public FakeDisplays(List<string> journal, double scale = 1.0)
        {
            _journal = journal;
            _scale = scale;
        }

        public static RectD Area(int width, ScreenFit? fit = null, double scale = 1.0)
        {
            var effectiveFit = fit ?? ScreenFit.Standard;
            var screen = effectiveFit.Size(width);
            double topMargin = 25.0 * scale;
            double bar = Math.Round(ScreenFit.HomeBarHeight(screen) * scale);
            return new RectD(2560, topMargin, screen.Width * scale, screen.Height * scale - topMargin - bar);
        }

        public Task<uint> CreateAsync(ScreenFit fit, CancellationToken ct = default)
        {
            uint id = ++_nextId;
            Fits[id] = fit;
            Widths[id] = fit.BaseWidth;
            return Task.FromResult(id);
        }

        public Task<bool> ReshapeAsync(uint displayId, ScreenFit fit, CancellationToken ct = default)
        {
            if (!Fits.ContainsKey(displayId)) return Task.FromResult(false);
            Fits[displayId] = fit;
            Widths[displayId] = fit.BaseWidth;
            return Task.FromResult(true);
        }

        public ScreenFit? FitOf(uint displayId) => Fits.TryGetValue(displayId, out var f) ? f : null;

        public Task<bool> RetireAsync(uint displayId, CancellationToken ct = default)
        {
            Fits.Remove(displayId);
            Widths.Remove(displayId);
            return Task.FromResult(true);
        }

        public bool IsOnline(uint displayId) => Fits.ContainsKey(displayId);
        public int? WidthOf(uint displayId) => Widths.TryGetValue(displayId, out int w) ? w : null;

        public Task SetWidthAsync(uint displayId, int width, CancellationToken ct = default)
        {
            if (Fits.ContainsKey(displayId))
            {
                Widths[displayId] = width;
                _journal.Add($"width {displayId} {width}");
            }
            return Task.CompletedTask;
        }

        public RectD? BoundsOf(uint displayId)
        {
            if (!Fits.TryGetValue(displayId, out var fit) || !Widths.TryGetValue(displayId, out int w))
                return null;
            var s = fit.Size(w);
            return new RectD(2560, 0, s.Width * _scale, s.Height * _scale);
        }

        public RectD? WindowAreaOf(uint displayId) =>
            WindowAreaOf(displayId, withHomeBar: true);

        public RectD? WindowAreaOf(uint displayId, bool withHomeBar)
        {
            if (!Fits.TryGetValue(displayId, out var fit) || !Widths.TryGetValue(displayId, out int w))
                return null;
            if (!withHomeBar) return BoundsOf(displayId);
            return Area(w, fit, _scale);
        }

        public RectD? MainArea() => new(0, 0, 1920, 1080);
        public IReadOnlyList<OtherDisplay> OtherDisplays() => Array.Empty<OtherDisplay>();
        public Task SetModeAsync(uint displayId, DisplayModeInfo mode, bool permanently, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeWindows : IWindowControl
    {
        private readonly List<string> _journal;
        private readonly double _scale;
        public Dictionary<WindowKey, RectD> Frames { get; } = new();
        private readonly Dictionary<WindowKey, SizeD> _sheets = new();
        private readonly Dictionary<WindowKey, double> _minWidths = new();
        private bool _blocked;

        public FakeWindows(List<string> journal, double scale = 1.0)
        {
            _journal = journal;
            _scale = scale;
        }

        public void SetMinSize(WindowKey key, double width) => _minWidths[key] = width;
        public void AttachSheet(WindowKey key, SizeD size) => _sheets[key] = size;
        public void DetachSheet(WindowKey key) => _sheets.Remove(key);
        public void Block(bool blocked = true) => _blocked = blocked;

        public Task<bool> ExistsAsync(WindowKey window) => Task.FromResult(Frames.ContainsKey(window));
        public Task<bool> IsShownAsync(WindowKey window) => Task.FromResult(Frames.ContainsKey(window));

        public Task<WindowLook?> LookAsync(WindowKey window)
        {
            if (_blocked || !Frames.TryGetValue(window, out var r))
                return Task.FromResult<WindowLook?>(null);
            SizeD? sheet = _sheets.TryGetValue(window, out var s) ? s : null;
            return Task.FromResult<WindowLook?>(new WindowLook(r, Sheet: sheet));
        }

        public Task<RectD?> MoveAsync(WindowKey window, RectD frame)
        {
            if (_blocked || !Frames.ContainsKey(window))
                return Task.FromResult<RectD?>(null);
            double minW = _minWidths.TryGetValue(window, out double mw) ? mw * _scale : 0;
            var got = new RectD(frame.X, frame.Y, Math.Max(frame.Width, minW), frame.Height);
            Frames[window] = got;
            _journal.Add($"move {window.Handle} {got.Short}");
            return Task.FromResult<RectD?>(got);
        }

        public Task SetFullScreenAsync(WindowKey window, bool on) => Task.CompletedTask;
        public Task SetMinimizedAsync(WindowKey window, bool on) => Task.CompletedTask;

        public Task FocusAsync(WindowKey window)
        {
            _journal.Add($"focus {window.Handle}");
            return Task.CompletedTask;
        }

        public Task<bool> ZoomAsync(WindowKey window, int steps) => Task.FromResult(true);
        public Task<IReadOnlyList<WindowInfo>> ShownWindowsAsync(int pid) =>
            Task.FromResult<IReadOnlyList<WindowInfo>>(Array.Empty<WindowInfo>());
        public Task<WindowInfo?> AskingWindowAsync(int pid) => Task.FromResult<WindowInfo?>(null);
        public Task<bool> CloseAsync(WindowKey window) => Task.FromResult(Frames.Remove(window));
        public Task<RectD?> CloseButtonAsync(WindowKey window) => Task.FromResult<RectD?>(null);
        public Task<Dictionary<WindowKey, RectD>> FramesAsync(int pid) => Task.FromResult(new Dictionary<WindowKey, RectD>(Frames));
        public Task<Dictionary<WindowKey, RectD>> SnapshotAsync() => Task.FromResult(new Dictionary<WindowKey, RectD>(Frames));
        public Task RestoreAsync(IReadOnlyDictionary<WindowKey, RectD> snapshot, WindowKey? except) => Task.CompletedTask;
    }

    private sealed class FakeApps : IAppControl
    {
        public Task<int?> PidOfAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<IReadOnlyList<int>> PidsAsync(string appId) => Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());
        public Task<int?> OpenAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<bool> NewWindowAsync(int pid) => Task.FromResult(false);
        public Task<bool> QuitAsync(int pid) => Task.FromResult(true);
        public Task<bool> ForceQuitAsync(int pid) => Task.FromResult(true);
        public Task<bool> IsRunningAsync(int pid) => Task.FromResult(true);
    }

    private sealed class Rig : IDisposable
    {
        private readonly string _tempDir;
        public List<string> Journal { get; } = new();
        public FakeDisplays Displays { get; }
        public FakeWindows Windows { get; }
        public PhoneDesk Desk { get; }
        public RectD PhoneArea { get; }

        public Rig(double scale = 1.0)
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "snugwin-sheet-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            Displays = new FakeDisplays(Journal, scale);
            Windows = new FakeWindows(Journal, scale);
            Windows.Frames[Explorer.Key] = new RectD(40, 40, 700 * scale, 500 * scale);
            Desk = new PhoneDesk(Displays, Windows, new FakeApps(), new SnugPaths(_tempDir), new FakeTimeline(), defaultZoom: 0);
            PhoneArea = FakeDisplays.Area(540, scale: scale);
        }

        public async Task ReadyAsync()
        {
            Desk.SetWanted(true);
            await Desk.IdleAsync();
            Journal.Clear();
        }

        public async Task PullAsync(WindowInfo window)
        {
            Desk.Pull(window);
            await Desk.IdleAsync();
        }

        public async Task VerifyAsync()
        {
            Desk.VerifyPlacement();
            await Desk.IdleAsync();
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WidensForSheet()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        rig.Journal.Clear();
        await rig.VerifyAsync();

        var wide = FakeDisplays.Area(890);
        Assert.Equal(["width 101 890", $"move 8 {wide.Short}"], rig.Journal);
        Assert.Equal(wide, rig.Windows.Frames[Explorer.Key]);

        // While the dialog remains attached, subsequent verify and recheck calls are no-ops
        rig.Journal.Clear();
        await rig.VerifyAsync();
        rig.Desk.DisplaysChanged();
        await rig.Desk.IdleAsync();
        Assert.Empty(rig.Journal);

        rig.Windows.DetachSheet(Explorer.Key);
        await rig.VerifyAsync();
        Assert.Equal(["width 101 540", $"move 8 {rig.PhoneArea.Short}"], rig.Journal);
        Assert.Equal(rig.PhoneArea, rig.Windows.Frames[Explorer.Key]);
    }

    [Fact]
    public async Task PlaceWithSheet()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        await rig.PullAsync(Explorer);

        var wide = FakeDisplays.Area(890);
        Assert.Equal(890, rig.Displays.Widths[101]);
        Assert.Equal(wide, rig.Windows.Frames[Explorer.Key]);
        Assert.DoesNotContain($"move 8 {rig.PhoneArea.Short}", rig.Journal);

        rig.Journal.Clear();
        await rig.VerifyAsync();
        Assert.Empty(rig.Journal);
    }

    [Fact]
    public async Task ShrinkingSheet()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        await rig.VerifyAsync();
        rig.Windows.AttachSheet(Explorer.Key, new SizeD(420, 160));
        rig.Journal.Clear();
        await rig.VerifyAsync();

        Assert.Equal(["width 101 540", $"move 8 {rig.PhoneArea.Short}"], rig.Journal);
    }

    [Fact]
    public async Task UnresponsiveApp()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        await rig.VerifyAsync();

        rig.Windows.Block(true);
        rig.Windows.DetachSheet(Explorer.Key);
        rig.Journal.Clear();
        await rig.VerifyAsync();
        Assert.Empty(rig.Journal);
        Assert.Equal(890, rig.Displays.Widths[101]);

        rig.Windows.Block(false);
        await rig.VerifyAsync();
        Assert.Equal(540, rig.Displays.Widths[101]);
    }

    [Fact]
    public async Task WindowWiderThanSheet()
    {
        using var rig = new Rig();
        rig.Windows.SetMinSize(Explorer.Key, width: 900);
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        Assert.Equal(900, rig.Displays.Widths[101]);

        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        rig.Journal.Clear();
        await rig.VerifyAsync();
        rig.Windows.DetachSheet(Explorer.Key);
        await rig.VerifyAsync();
        Assert.Empty(rig.Journal);
    }

    [Fact]
    public async Task FittingSheet()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, new SizeD(420, 160));
        rig.Journal.Clear();
        await rig.VerifyAsync();
        Assert.Empty(rig.Journal);
    }

    [Fact]
    public async Task SheetOverMinimumWidth()
    {
        using var rig = new Rig();
        rig.Windows.SetMinSize(Explorer.Key, width: 740);
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        await rig.VerifyAsync();
        Assert.Equal(890, rig.Displays.Widths[101]);

        rig.Windows.DetachSheet(Explorer.Key);
        await rig.VerifyAsync();
        Assert.Equal(740, rig.Displays.Widths[101]);
        Assert.Equal(FakeDisplays.Area(740), rig.Windows.Frames[Explorer.Key]);
    }

    [Fact]
    public async Task SheetWiderThanLadder()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, new SizeD(1300, 600));
        await rig.VerifyAsync();
        Assert.Equal(1080, rig.Displays.Widths[101]);
        Assert.Equal(FakeDisplays.Area(1080), rig.Windows.Frames[Explorer.Key]);

        rig.Journal.Clear();
        await rig.VerifyAsync();
        Assert.Empty(rig.Journal);
    }

    [Fact]
    public async Task RevealWithSheet()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Desk.ShowList();
        await rig.Desk.IdleAsync();
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        rig.Journal.Clear();
        await rig.VerifyAsync();
        Assert.Empty(rig.Journal);

        rig.Desk.ReturnToPlaced();
        await rig.Desk.IdleAsync();
        var wide = FakeDisplays.Area(890);
        Assert.Equal(["width 101 890", $"move 8 {wide.Short}", "focus 8"], rig.Journal);
    }

    [Fact]
    public async Task RevealAfterSheetClosed()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        await rig.VerifyAsync();
        rig.Desk.ShowList();
        await rig.Desk.IdleAsync();

        rig.Windows.DetachSheet(Explorer.Key);
        rig.Journal.Clear();
        rig.Desk.ReturnToPlaced();
        await rig.Desk.IdleAsync();
        Assert.DoesNotContain("width 101 890", rig.Journal);
        Assert.Equal(540, rig.Displays.Widths[101]);
        Assert.Equal(rig.PhoneArea, rig.Windows.Frames[Explorer.Key]);
    }

    [Fact]
    public async Task RefitWithSheet()
    {
        using var rig = new Rig();
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, OpenPanel);
        await rig.VerifyAsync();

        var iPhone8 = ScreenFit.FromDevice(
            new PhoneScreenSpecData(750, 1334, 375),
            DeviceKind.Phone,
            ScreenOrientation.Portrait,
            UURemote.Viewport);
        rig.Journal.Clear();
        rig.Desk.SetFit(iPhone8);
        await rig.Desk.IdleAsync();

        Assert.DoesNotContain($"move 8 {FakeDisplays.Area(iPhone8.BaseWidth, iPhone8).Short}", rig.Journal);
        int wanted = iPhone8.Widths.First(w => w >= 882);
        Assert.Equal(wanted, rig.Displays.Widths[101]);
        Assert.Equal(FakeDisplays.Area(wanted, iPhone8), rig.Windows.Frames[Explorer.Key]);
    }

    [Fact]
    public async Task WindowsHiDpiScale_WidensAndReturnsFromPhysicalPixels()
    {
        using var rig = new Rig(scale: 2.0);
        await rig.ReadyAsync();
        await rig.PullAsync(Explorer);
        rig.Windows.AttachSheet(Explorer.Key, new SizeD(OpenPanel.Width * 2, OpenPanel.Height * 2));
        rig.Journal.Clear();
        await rig.VerifyAsync();

        var widePx = FakeDisplays.Area(890, scale: 2.0);
        Assert.Equal(["width 101 890", $"move 8 {widePx.Short}"], rig.Journal);
        Assert.Equal(widePx, rig.Windows.Frames[Explorer.Key]);

        rig.Windows.DetachSheet(Explorer.Key);
        await rig.VerifyAsync();
        Assert.Equal(540, rig.Displays.Widths[101]);
        Assert.Equal(rig.PhoneArea, rig.Windows.Frames[Explorer.Key]);
    }
}
