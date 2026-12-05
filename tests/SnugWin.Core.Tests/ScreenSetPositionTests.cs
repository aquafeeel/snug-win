using System.Diagnostics;
using SnugWin.Core.Persistence;
using SnugWin.Core.PhoneScreen;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class ScreenSetPositionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SnugPaths _paths;

    public ScreenSetPositionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snug-screenset-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new SnugPaths(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class FakeTimeline : ITimeline
    {
        public double Now { get; set; }
        public Task SleepAsync(double seconds, CancellationToken ct = default)
        {
            Now += seconds;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeApps : IAppControl
    {
        public Task<int?> PidOfAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<IReadOnlyList<int>> PidsAsync(string appId) => Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());
        public Task<int?> OpenAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<bool> NewWindowAsync(int pid) => Task.FromResult(false);
        public Task<bool> QuitAsync(int pid) => Task.FromResult(false);
        public Task<bool> ForceQuitAsync(int pid) => Task.FromResult(false);
        public Task<bool> IsRunningAsync(int pid) => Task.FromResult(false);
    }

    private sealed class FakeWindows : IWindowControl
    {
        private readonly List<string> _journal;

        public FakeWindows(List<string> journal) => _journal = journal;

        public Dictionary<WindowKey, RectD> Frames { get; } = new();

        public Task<bool> ExistsAsync(WindowKey window) => Task.FromResult(Frames.ContainsKey(window));
        public Task<bool> IsShownAsync(WindowKey window) => Task.FromResult(Frames.ContainsKey(window));
        public Task<WindowLook?> LookAsync(WindowKey window) =>
            Task.FromResult(Frames.TryGetValue(window, out var f) ? new WindowLook(f) : null);

        public Task<RectD?> MoveAsync(WindowKey window, RectD frame)
        {
            Frames[window] = frame;
            return Task.FromResult<RectD?>(frame);
        }

        public Task SetFullScreenAsync(WindowKey window, bool on) => Task.CompletedTask;
        public Task SetMinimizedAsync(WindowKey window, bool on) => Task.CompletedTask;
        public Task FocusAsync(WindowKey window) => Task.CompletedTask;
        public Task<bool> ZoomAsync(WindowKey window, int steps) => Task.FromResult(true);
        public Task<IReadOnlyList<WindowInfo>> ShownWindowsAsync(int pid) => Task.FromResult<IReadOnlyList<WindowInfo>>(Array.Empty<WindowInfo>());
        public Task<WindowInfo?> AskingWindowAsync(int pid) => Task.FromResult<WindowInfo?>(null);
        public Task<bool> CloseAsync(WindowKey window) => Task.FromResult(Frames.Remove(window));
        public Task<RectD?> CloseButtonAsync(WindowKey window) => Task.FromResult<RectD?>(null);
        public Task<Dictionary<WindowKey, RectD>> FramesAsync(int pid) => Task.FromResult(new Dictionary<WindowKey, RectD>(Frames));

        public Task<Dictionary<WindowKey, RectD>> SnapshotAsync()
        {
            _journal.Add("snapshot");
            return Task.FromResult(new Dictionary<WindowKey, RectD>(Frames));
        }

        public Task RestoreAsync(IReadOnlyDictionary<WindowKey, RectD> snapshot, WindowKey? except)
        {
            _journal.Add("restore");
            foreach (var (key, frame) in snapshot)
            {
                if (except == key) continue;
                if (Frames.ContainsKey(key))
                    Frames[key] = frame;
            }
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDisplays : IPhoneDisplays
    {
        private readonly List<string> _journal;

        public FakeDisplays(List<string> journal) => _journal = journal;

        public uint? ActiveId { get; private set; }
        public ScreenFit? CurrentFit { get; private set; }
        public int CurrentWidth { get; private set; } = 540;
        public RectD PhoneBounds { get; set; } = new(2560, 0, 1080, 1900);
        public Dictionary<uint, OtherDisplay> Others { get; } = new();
        public List<RectD> ExtraSnugBounds { get; } = new();
        public Action? OnRetire { get; set; }

        public Task<uint> CreateAsync(ScreenFit fit, CancellationToken ct = default)
        {
            ActiveId = 101;
            CurrentFit = fit;
            CurrentWidth = fit.BaseWidth;
            return Task.FromResult(101u);
        }

        public Task<bool> ReshapeAsync(uint displayId, ScreenFit fit, CancellationToken ct = default)
        {
            if (ActiveId != displayId) return Task.FromResult(false);
            CurrentFit = fit;
            CurrentWidth = fit.BaseWidth;
            return Task.FromResult(true);
        }

        public ScreenFit? FitOf(uint displayId) => ActiveId == displayId ? CurrentFit : null;

        public Task<bool> RetireAsync(uint displayId, CancellationToken ct = default)
        {
            if (ActiveId != displayId) return Task.FromResult(false);
            _journal.Add($"retire {displayId}");
            ActiveId = null;
            CurrentFit = null;
            OnRetire?.Invoke();
            return Task.FromResult(true);
        }

        public bool IsOnline(uint displayId) => ActiveId == displayId;
        public int? WidthOf(uint displayId) => ActiveId == displayId ? CurrentWidth : null;
        public Task SetWidthAsync(uint displayId, int width, CancellationToken ct = default)
        {
            if (ActiveId == displayId) CurrentWidth = width;
            return Task.CompletedTask;
        }

        public RectD? BoundsOf(uint displayId) => ActiveId == displayId ? PhoneBounds : null;
        public RectD? WindowAreaOf(uint displayId) => BoundsOf(displayId);

        public RectD? MainArea() =>
            Others.TryGetValue(1, out var main) ? main.Bounds : new RectD(0, 0, 1512, 982);

        public IReadOnlyList<OtherDisplay> OtherDisplays() =>
            Others.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();

        public Task SetModeAsync(uint displayId, DisplayModeInfo mode, bool permanently, CancellationToken ct = default)
        {
            if (Others.TryGetValue(displayId, out var d))
                Others[displayId] = d with { Mode = mode };
            return Task.CompletedTask;
        }

        public IReadOnlyList<RectD> ActiveSnugBounds()
        {
            var result = new List<RectD>(ExtraSnugBounds);
            if (ActiveId is not null)
                result.Add(PhoneBounds);
            return result;
        }

        public Task<bool> PlaceDisplaysAsync(IReadOnlyDictionary<uint, PointD> origins, CancellationToken ct = default)
        {
            _journal.Add($"place {string.Join(",", origins.Keys.OrderBy(k => k).Select(k => $"#{k}"))}");
            foreach (var (id, origin) in origins)
            {
                if (Others.TryGetValue(id, out var d))
                {
                    Others[id] = d with
                    {
                        Bounds = new RectD(origin.X, origin.Y, d.Bounds.Width, d.Bounds.Height)
                    };
                }
            }
            return Task.FromResult(true);
        }
    }

    private static readonly DisplayModeInfo MainMode = new(1512, 982, 60, 100);
    private static readonly DisplayModeInfo HpMode = new(1920, 1080, 60, 100);

    private static OtherDisplay MakeOther(uint id, RectD bounds, DisplayModeInfo? mode = null) =>
        new(id, $@"\\.\DISPLAY{id}", $"Display {id}", mode ?? HpMode, Bounds: bounds);

    [Fact]
    public void DriftKeepsRoomAndRelativeLayout()
    {
        var main = new RectD(0, 0, 1512, 982);
        var external = new RectD(1512, 0, 1920, 1080);
        OtherDisplay[] was = [MakeOther(1, main, MainMode), MakeOther(5, external)];

        // External display moved left because a Snug display occupies (1512, 0): must yield and not move back.
        OtherDisplay[] moved = [MakeOther(1, main, MainMode), MakeOther(5, external.OffsetBy(-3432, 0))];
        var room = ScreenSet.Drift(was, moved, [new RectD(1512, 0, 540, 950)]);
        Assert.Empty(room.Moves);
        Assert.Equal([5u], room.Yielded);

        // Same move, but no Snug display in the way: external display moves back to (1512, 0).
        var restore = ScreenSet.Drift(was, moved, Array.Empty<RectD>());
        Assert.Single(restore.Moves);
        Assert.Equal(external.Origin, restore.Moves[5u]);
        Assert.Empty(restore.Yielded);

        // Unmoved layout: no-op.
        var unmoved = ScreenSet.Drift(was, was, Array.Empty<RectD>());
        Assert.Empty(unmoved.Moves);
        Assert.Empty(unmoved.Yielded);

        // Whole layout translated uniformly (primary swapped): relative layout intact, no moves.
        OtherDisplay[] shifted =
        [
            MakeOther(1, main.OffsetBy(-1512, 0), MainMode),
            MakeOther(5, external.OffsetBy(-1512, 0))
        ];
        Assert.Empty(ScreenSet.Drift(was, shifted, Array.Empty<RectD>()).Moves);

        // Single non-Snug display: no relative layout to preserve.
        Assert.Empty(ScreenSet.Drift([MakeOther(5, external)], [MakeOther(5, main)], Array.Empty<RectD>()).Moves);
    }

    [Fact]
    public void Drift_EdgeTouchingDisplaysDoNotOverlap()
    {
        var main = new RectD(0, 0, 1512, 982);
        var ext = new RectD(1512, 0, 1920, 1080);
        OtherDisplay[] was = [MakeOther(1, main, MainMode), MakeOther(5, ext)];
        OtherDisplay[] moved = [MakeOther(1, main, MainMode), MakeOther(5, ext.OffsetBy(500, 200))];

        // Snug display sits strictly to the right of ext (touching at X=3432), zero intersection area.
        var drift = ScreenSet.Drift(was, moved, [new RectD(3432, 0, 540, 950)]);
        Assert.Equal(ext.Origin, drift.Moves[5u]);
        Assert.Empty(drift.Yielded);
    }

    [Fact]
    public void Drift_CascadingChainYield_StopsBlockedFollower()
    {
        var main = new RectD(0, 0, 1000, 800);
        var second = new RectD(1000, 0, 1000, 800);
        var third = new RectD(2000, 0, 1000, 800);

        OtherDisplay[] was = [MakeOther(1, main, MainMode), MakeOther(2, second), MakeOther(3, third)];
        // Snug sits at display 2's home slot; display 2 got shifted to third's home slot, and third shifted further right.
        OtherDisplay[] now =
        [
            MakeOther(1, main, MainMode),
            MakeOther(2, third),
            MakeOther(3, new RectD(3000, 0, 1000, 800))
        ];

        var drift = ScreenSet.Drift(was, now, [new RectD(1200, 100, 400, 600)]);
        Assert.Empty(drift.Moves);
        Assert.Equal([2u, 3u], drift.Yielded);
    }

    [Fact]
    public void Drift_WithoutZeroOriginAnchor_UsesSmallestDisplayId()
    {
        OtherDisplay[] was =
        [
            MakeOther(10, new RectD(500, 200, 1000, 800)),
            MakeOther(20, new RectD(1500, 200, 1000, 800))
        ];
        // Display 10 translated by (+100, -50); display 20 drifted elsewhere and must move to (1600, 150).
        OtherDisplay[] now =
        [
            MakeOther(10, new RectD(600, 150, 1000, 800)),
            MakeOther(20, new RectD(2000, 500, 1000, 800))
        ];

        var drift = ScreenSet.Drift(was, now, Array.Empty<RectD>());
        Assert.Equal(new PointD(1600, 150), drift.Moves[20u]);
        Assert.Empty(drift.Yielded);
    }

    [Fact]
    public void Drift_ZeroBoundsLegacyFakes_IgnoredSafely()
    {
        OtherDisplay[] was =
        [
            new(1, @"\\.\DISPLAY1", "Main", MainMode),
            new(5, @"\\.\DISPLAY5", "Ext", HpMode)
        ];
        var drift = ScreenSet.Drift(was, was, Array.Empty<RectD>());
        Assert.Empty(drift.Moves);
        Assert.Empty(drift.Yielded);
    }

    [Fact]
    public void FollowingShiftsWindowsOnMovedDisplay()
    {
        var extHome = new RectD(-217, -1080, 1920, 1080);
        var extNow = extHome.OffsetBy(1729, 0);
        var mainBounds = new RectD(0, 0, 1512, 982);

        var wOnExt = new WindowKey(10, 1);
        var wOnMain = new WindowKey(20, 2);

        var windows = new Dictionary<WindowKey, RectD>
        {
            [wOnExt] = new(100, -900, 800, 600),
            [wOnMain] = new(200, 100, 600, 400)
        };
        var from = new Dictionary<uint, RectD> { [1u] = mainBounds, [5u] = extHome };
        var to = new Dictionary<uint, RectD> { [1u] = mainBounds, [5u] = extNow };

        var shifted = ScreenSet.Following(windows, from, to);
        Assert.Equal(new RectD(1829, -900, 800, 600), shifted[wOnExt]);
        Assert.Equal(windows[wOnMain], shifted[wOnMain]);
    }

    [Fact]
    public async Task RetireRestoresPosition_MovesExternalDisplayBackAndRestoresWindows()
    {
        var journal = new List<string>();
        var displays = new FakeDisplays(journal);
        var windows = new FakeWindows(journal);
        var desk = new PhoneDesk(displays, windows, new FakeApps(), _paths, new FakeTimeline());

        var main = new RectD(0, 0, 1512, 982);
        var home = new RectD(-217, -1080, 1920, 1080);
        displays.Others[1] = MakeOther(1, main, MainMode);
        displays.Others[5] = MakeOther(5, home);

        desk.SetWanted(true);
        await desk.IdleAsync();
        journal.Clear();

        var editor = new WindowKey(42, 0x100);
        var editorHome = new RectD(100, -900, 800, 600);
        windows.Frames[editor] = editorHome;

        displays.OnRetire = () =>
        {
            // Simulate Windows moving the external display and its window together to a recalled slot.
            displays.Others[5] = MakeOther(5, home.OffsetBy(1729, 0));
            windows.Frames[editor] = new RectD(1829, -900, 800, 600);
        };

        desk.SetWanted(false);
        await desk.IdleAsync();

        Assert.Equal(home, displays.Others[5].Bounds);
        Assert.Equal(["snapshot", "retire 101", "place #5", "restore"], journal);
        Assert.Equal(editorHome, windows.Frames[editor]);
    }

    [Fact]
    public async Task Retire_WhenReturnOverlapsRemainingSnugDisplay_YieldsAndShiftsWindowInstead()
    {
        var journal = new List<string>();
        var displays = new FakeDisplays(journal);
        var windows = new FakeWindows(journal);
        var desk = new PhoneDesk(displays, windows, new FakeApps(), _paths, new FakeTimeline());

        var main = new RectD(0, 0, 1512, 982);
        var home = new RectD(1512, 0, 1920, 1080);
        displays.Others[1] = MakeOther(1, main, MainMode);
        displays.Others[5] = MakeOther(5, home);

        desk.SetWanted(true);
        await desk.IdleAsync();
        journal.Clear();

        var browser = new WindowKey(99, 0x200);
        var shiftedExt = home.OffsetBy(540, 0);
        windows.Frames[browser] = new RectD(1700, 100, 800, 600);

        displays.OnRetire = () =>
        {
            // Another Snug tablet display still occupies the old external slot (1512, 0).
            displays.ExtraSnugBounds.Add(new RectD(1512, 0, 540, 950));
            displays.Others[5] = MakeOther(5, shiftedExt);
            windows.Frames[browser] = new RectD(2240, 100, 800, 600);
        };

        desk.SetWanted(false);
        await desk.IdleAsync();

        // External display yields to the remaining Snug display, so its window follows it cleanly.
        Assert.Equal(shiftedExt, displays.Others[5].Bounds);
        Assert.Equal(["snapshot", "retire 101", "restore"], journal);
        Assert.Equal(new RectD(2240, 100, 800, 600), windows.Frames[browser]);
    }
}
