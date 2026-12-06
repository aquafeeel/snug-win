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
using SnugWin.Core.Remotes.AskLink;
using SnugWin.Core.Remotes.CrossDesk;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Session;
using SnugWin.Core.Support;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class UpstreamV212SyncTests : IDisposable
{
    private static readonly FitRemotes AllFitRemotes = new(
        [UURemote.Identity, CrossDeskRemote.Identity, AskLinkRemote.Identity, RustDeskRemote.Identity],
        UURemote.Identity);
    private readonly string _tempDir;
    private readonly SnugPaths _paths;

    public UpstreamV212SyncTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snugwin-v212-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new SnugPaths(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static readonly JsonSerializerOptions CamelCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public void ScreenConfig_BehaviorSerialization_OmittedWhenNullAndLenientOnUnknown()
    {
        var cfg = new AppConfig().Sanitize();
        string jsonDefault = JsonSerializer.Serialize(cfg, CamelCaseJson);
        Assert.DoesNotContain("\"behavior\"", jsonDefault, StringComparison.OrdinalIgnoreCase);

        var desktopCfg = cfg.WithScreenUpdated(ScreenConfig.LegacyPhoneId, s => s.WithBehavior(ScreenBehavior.Desktop));
        string jsonDesktop = JsonSerializer.Serialize(desktopCfg, CamelCaseJson);
        Assert.Contains("\"behavior\":\"desktop\"", jsonDesktop, StringComparison.OrdinalIgnoreCase);

        var roundtrip = AppConfig.FromJsonOrDefault(jsonDesktop);
        Assert.Equal(ScreenBehavior.Desktop, roundtrip.EffectiveScreens()[0].Behavior);
        Assert.Equal(ScreenBehavior.Desktop, roundtrip.EffectiveScreens()[0].EffectiveBehavior);

        // Switching device preserves explicit per-screen behavior
        var modelUpdated = roundtrip.WithScreenUpdated(ScreenConfig.LegacyPhoneId, s => s.WithDevice(new PhoneChoice("Custom Tablet", new PhoneScreenSpecData(1668, 2388, 834), DeviceKind.Tablet)));
        Assert.Equal(ScreenBehavior.Desktop, modelUpdated.EffectiveScreens()[0].Behavior);

        // Lenient decoding: unknown future enum string falls back to null without dropping screen entry
        const string futureJson = """
            {
              "screens": [
                {
                  "id": "phone",
                  "orientation": "portrait",
                  "device": {
                    "model": "iPhone 17 Pro Max",
                    "screen": { "width": 1320, "height": 2868, "points": 440 },
                    "kind": "phone"
                  },
                  "enabled": true,
                  "name": "Snug 手机屏",
                  "baseWidth": 600,
                  "behavior": "pen"
                }
              ]
            }
            """;
        var parsedFuture = AppConfig.FromJsonOrDefault(futureJson);
        var kept = Assert.Single(parsedFuture.EffectiveScreens());
        Assert.Equal("Snug 手机屏", kept.Name);
        Assert.Null(kept.Behavior);
        Assert.Equal(ScreenBehavior.Touch, kept.EffectiveBehavior);
    }

    [Fact]
    public void ScreenPlan_DefaultBehaviorZoomGroupAndForController_RespectModeDecoupling()
    {
        Assert.Equal(ScreenBehavior.Touch, ScreenPlan.DefaultBehavior(DeviceKind.Phone));
        Assert.Equal(ScreenBehavior.Touch, ScreenPlan.DefaultBehavior(DeviceKind.Tablet));
        Assert.Equal(ScreenBehavior.Desktop, ScreenPlan.DefaultBehavior(DeviceKind.Computer));

        var compChoice = new PhoneChoice("FHD 1080p", new PhoneScreenSpecData(1920, 1080), DeviceKind.Computer);
        var cfg = new AppConfig()
            .WithScreenAdded(ScreenOrientation.Landscape, compChoice, "桌面屏")
            .WithScreenUpdated(ScreenConfig.LegacyPhoneId, s => s.WithBehavior(ScreenBehavior.Desktop));
        string compId = cfg.EffectiveScreens()[1].Id;
        cfg = cfg.WithScreenUpdated(compId, s => s.WithBehavior(ScreenBehavior.Touch));

        var wishes = ScreenPlan.Wishes(cfg, AllFitRemotes, remote: true);
        Assert.Equal(2, wishes.Count);
        Assert.Equal(ScreenBehavior.Desktop, wishes[0].Behavior);
        Assert.Equal(ZoomGroup.Phone, wishes[0].ZoomGroup);
        Assert.Equal(ScreenBehavior.Touch, wishes[1].Behavior);
        Assert.Equal(ZoomGroup.Tablet, wishes[1].ZoomGroup);

        // ForController filters by physical DeviceKind.IsTouch(), NOT current ScreenBehavior,
        // so toggling a phone to Desktop mode stays online for touch controllers.
        var forPhone = ScreenPlan.ForController(wishes, wantsTouch: true);
        Assert.Equal([ScreenConfig.LegacyPhoneId], forPhone.Select(w => w.Id));

        var forDesktop = ScreenPlan.ForController(wishes, wantsTouch: false);
        Assert.Equal([compId], forDesktop.Select(w => w.Id));
    }

    [Fact]
    public void ZoomSteps_AndAppConfig_SeparatePhoneAndTabletTiersWithLegacyCompat()
    {
        var defaults = ZoomSteps.Default;
        Assert.Equal(2, defaults.Phone);
        Assert.Equal(0, defaults.Tablet);
        Assert.Equal(2, defaults[ZoomGroup.Phone]);
        Assert.Equal(0, defaults[ZoomGroup.Tablet]);

        var updated = defaults.With(ZoomGroup.Phone, 99).With(ZoomGroup.Tablet, -5);
        Assert.Equal(ZoomSteps.Max, updated.Phone);
        Assert.Equal(ZoomSteps.Min, updated.Tablet);

        // Legacy JSON missing tabletZoomSteps loads Phone zoomSteps cleanly and defaults Tablet to 0
        var legacy = AppConfig.FromJsonOrDefault("""{"zoomSteps": 3}""");
        Assert.Equal(3, legacy.ZoomSteps);
        Assert.Equal(0, legacy.TabletZoomSteps);
        Assert.Equal(new ZoomSteps(3, 0), legacy.EffectiveZoomSteps);

        var tabletUpdated = legacy.WithZoomSteps(2, ZoomGroup.Tablet);
        Assert.Equal(3, tabletUpdated.ZoomSteps);
        Assert.Equal(2, tabletUpdated.TabletZoomSteps);
        Assert.Equal("终端与代码编辑器", ZoomBook.AppKinds);
    }

    [Fact]
    public void ZoomBook_SeparateBucketsAndSelectiveForget_PreserveBackwardCompatibility()
    {
        var book = new ZoomBook();
        var defaults = new ZoomSteps(Phone: 2, Tablet: 0);

        Assert.Equal(2, book.StepsFor("WindowsTerminal.exe", ZoomGroup.Phone, defaults));
        Assert.Equal(0, book.StepsFor("WindowsTerminal.exe", ZoomGroup.Tablet, defaults));

        book.Remember(4, "WindowsTerminal.exe", ZoomGroup.Phone);
        book.Remember(1, "Code.exe", ZoomGroup.Tablet);

        Assert.Equal(4, book.StepsFor("WindowsTerminal.exe", ZoomGroup.Phone, defaults));
        Assert.Equal(0, book.StepsFor("WindowsTerminal.exe", ZoomGroup.Tablet, defaults));
        Assert.Equal(1, book.StepsFor("Code.exe", ZoomGroup.Tablet, defaults));

        // Legacy deserialization keeps remembered bucket as Phone tier and leaves Tablet empty
        string legacyJson = """{"remembered":{"WindowsTerminal.exe":3}}""";
        var loaded = JsonSerializer.Deserialize<ZoomBook>(legacyJson)!;
        Assert.Equal(3, loaded.StepsFor("WindowsTerminal.exe", ZoomGroup.Phone, defaults));
        Assert.Equal(0, loaded.StepsFor("WindowsTerminal.exe", ZoomGroup.Tablet, defaults));

        // Forgetting Phone clears only Phone bucket
        Assert.True(book.Forget(ZoomGroup.Phone));
        Assert.False(book.Forget(ZoomGroup.Phone));
        Assert.Equal(2, book.StepsFor("WindowsTerminal.exe", ZoomGroup.Phone, defaults));
        Assert.Equal(1, book.StepsFor("Code.exe", ZoomGroup.Tablet, defaults));
    }

    [Fact]
    public void ZoomBook_ZoomableAppsPinned_MatchesAppKindsCopy()
    {
        // Pinned snapshot of supported Windows terminals and code editors.
        // If you add/remove an app category in ZoomableApps, update ZoomBook.AppKinds and UI copy too!
        string[] expectedApps =
        [
            "alacritty.exe",
            "Code - Insiders.exe",
            "Code.exe",
            "Cursor.exe",
            "mintty.exe",
            "wezterm-gui.exe",
            "WindowsTerminal.exe",
            "Windsurf.exe",
            "wt.exe",
            "Zed.exe"
        ];

        var actualApps = ZoomBook.ZoomableApps.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expectedApps, actualApps);
        Assert.Equal("终端与代码编辑器", ZoomBook.AppKinds);
        Assert.Contains(ZoomBook.AppKinds, ScreenBehavior.Touch.Brief());
        Assert.Contains(ZoomBook.AppKinds, ScreenBehaviorExtensions.Comparison[3].Touch);
        Assert.Equal("Ctrl + + / Ctrl + -", ScreenBehaviorExtensions.DesktopZoomShortcut);
        Assert.DoesNotContain("⌘", ScreenBehaviorExtensions.Comparison[3].Desktop);
    }

    [Fact]
    public void ReadyNoticeModes_ScreenResolutionClarity_AndPendingPaths_MatchUpstreamCopy()
    {
        Assert.Equal("两种模式", ReadyNotice.Modes.Title);
        Assert.Equal(2, ReadyNotice.Modes.Reasons.Count);
        Assert.Equal(HelpReasonIcon.Touch, ReadyNotice.Modes.Reasons[0].Icon);
        Assert.Equal(HelpReasonIcon.Desktop, ReadyNotice.Modes.Reasons[1].Icon);
        Assert.Equal("手机、平板默认触摸，电脑默认桌面。", ReadyNotice.Modes.Footnote);

        Assert.Equal("最清晰 · 继续右移仅增加显示空间", new ResolutionClarity(ResolutionClarityKind.Beyond).Text);

        File.WriteAllText(_paths.PhoneRecordFile, "{}");
        File.WriteAllText(_paths.RecordFileForScreen("screen-a"), "{}");
        File.WriteAllText(_paths.BroughtFileForScreen("screen-b"), "[]");
        var pending = _paths.EnumeratePendingScreenIds();
        Assert.Contains(ScreenConfig.LegacyPhoneId, pending);
        Assert.Contains("screen-a", pending);
        Assert.Contains("screen-b", pending);
    }

    [Fact]
    public async Task DeskSet_ModeSwitch_VacatesResetsWidthAndTransitionsStateCleanly()
    {
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var apps = new FakeModeApps();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, apps, _paths, new ZoomSteps(Phone: 2, Tablet: 1), timeline);

        var phoneWishTouch = TouchWish(ScreenConfig.LegacyPhoneId, "手机");
        var phoneWishDesktop = phoneWishTouch with { Behavior = ScreenBehavior.Desktop };

        desks.SetRemote(true);
        desks.SetWishes([phoneWishTouch]);
        await desks.IdleAsync();

        uint displayId = desks.StateOf(ScreenConfig.LegacyPhoneId)!.DisplayId!.Value;
        var winKey = new WindowKey(201, 1001);
        var original = new RectD(80, 90, 820, 640);
        windows.Frames[winKey] = original;
        var winInfo = new WindowInfo(winKey, "Windows Terminal", "WindowsTerminal.exe", "bash", false);

        desks.Pull(ScreenConfig.LegacyPhoneId, winInfo);
        await desks.IdleAsync();
        Assert.NotNull(desks.StateOf(ScreenConfig.LegacyPhoneId)?.Touch?.Placed);
        Assert.Equal(2, windows.ZoomTotal);

        // Switch Touch -> Desktop: returns window & zooms back, sets Desktop mode
        desks.SetWishes([phoneWishDesktop]);
        Assert.Equal(DeskWorkKind.Switching, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Work?.Kind);
        await desks.IdleAsync();

        var desktopState = desks.StateOf(ScreenConfig.LegacyPhoneId);
        Assert.NotNull(desktopState);
        Assert.Equal(ScreenBehavior.Desktop, desktopState!.Behavior);
        Assert.NotNull(desktopState.Desktop);
        Assert.Null(desktopState.Touch);
        Assert.Equal(original, windows.Frames[winKey]);
        Assert.Equal(0, windows.ZoomTotal);
        Assert.False(File.Exists(_paths.RecordFileForScreen(ScreenConfig.LegacyPhoneId)));

        // Simulate user widening resolution while in Desktop mode, then switch back to Touch:
        // must reset back to BaseWidth (3f84500)
        displays.Widths[displayId] = 740;
        desks.Pull(ScreenConfig.LegacyPhoneId, winInfo);
        await desks.IdleAsync();
        Assert.Contains(winKey, desks.StateOf(ScreenConfig.LegacyPhoneId)!.Brought);
        Assert.Equal(0, windows.ZoomTotal); // Desktop mode never zooms
        Assert.True(displays.BoundsOf(displayId)!.Value.X < windows.Frames[winKey].X); // centered, not full-screen stretch

        desks.SetWishes([phoneWishTouch]);
        await desks.IdleAsync();

        var backToTouch = desks.StateOf(ScreenConfig.LegacyPhoneId);
        Assert.Equal(ScreenBehavior.Touch, backToTouch?.Behavior);
        Assert.Equal(ScreenFit.Standard.BaseWidth, displays.Widths[displayId]);
        Assert.True(backToTouch?.ListVisible);
        Assert.Equal(original, windows.Frames[winKey]);
    }

    [Fact]
    public async Task DeskSet_ComputerInTouchMode_FillsHomeBarAreaAndUsesTabletZoomTier()
    {
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var apps = new FakeModeApps();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, apps, _paths, new ZoomSteps(Phone: 3, Tablet: 1), timeline);

        var compChoice = new PhoneChoice("FHD", new PhoneScreenSpecData(1920, 1080), DeviceKind.Computer);
        var compFit = ScreenFit.FromDevice(compChoice.Screen, DeviceKind.Computer, ScreenOrientation.Landscape, RemoteViewport.FullScreen);
        var compTouchWish = new ScreenWish("comp-1", "电脑触控", compChoice, ScreenOrientation.Landscape, compFit, ScreenBehavior.Touch);

        desks.SetRemote(true);
        desks.SetWishes([compTouchWish]);
        await desks.IdleAsync();

        uint id = desks.StateOf("comp-1")!.DisplayId!.Value;
        var winKey = new WindowKey(202, 2001);
        windows.Frames[winKey] = new RectD(40, 40, 800, 600);
        var winInfo = new WindowInfo(winKey, "VS Code", "Code.exe", "proj", false);

        desks.Pull("comp-1", winInfo);
        await desks.IdleAsync();

        var touchArea = displays.WindowAreaOf(id, withHomeBar: true)!.Value;
        Assert.True(touchArea.Width > touchArea.Height);
        Assert.Equal(touchArea, windows.Frames[winKey]);
        Assert.Equal(1, windows.ZoomTotal); // Uses Tablet tier (+1), not Phone tier (+3)
        Assert.False(desks.StateOf("comp-1")!.ListVisible);
    }

    [Fact]
    public async Task DeskSet_HandoverViaLend_TransfersAcrossModesAndResetsSourceTouchWidth()
    {
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, new FakeModeApps(), _paths, timeline);

        var wishTouch = TouchWish("touch-1", "触控屏");
        var wishDesktop = TouchWish("desk-1", "桌面屏") with { Behavior = ScreenBehavior.Desktop };

        desks.SetRemote(true);
        desks.SetWishes([wishTouch, wishDesktop]);
        await desks.IdleAsync();

        uint touchDisplay = desks.StateOf("touch-1")!.DisplayId!.Value;
        // Make placement bump touch-1 wider
        displays.Widths[touchDisplay] = 600;
        var winKey = new WindowKey(301, 3001);
        var original = new RectD(10, 20, 900, 600);
        windows.Frames[winKey] = original;
        var winInfo = new WindowInfo(winKey, "Notepad", "notepad.exe", "note.txt", false);

        desks.Pull("touch-1", winInfo);
        await desks.IdleAsync();
        Assert.Equal(winKey, desks.StateOf("touch-1")?.Placed?.Window.Key);

        // Widen touch-1 width so we can prove Lend resets source width back to BaseWidth
        displays.Widths[touchDisplay] = 660;

        // Transfer to desk-1 (Desktop mode): source settles and resets to BaseWidth, original frame preserved
        desks.Pull("desk-1", winInfo);
        await desks.IdleAsync();

        Assert.Null(desks.StateOf("touch-1")?.Placed);
        Assert.True(desks.StateOf("touch-1")?.ListVisible);
        Assert.Equal(ScreenFit.Standard.BaseWidth, displays.Widths[touchDisplay]);
        Assert.Contains(winKey, desks.StateOf("desk-1")!.Brought);
        Assert.False(File.Exists(_paths.RecordFileForScreen("touch-1")));

        // PutBack from desk-1 must restore original physical desktop frame from touch-1
        desks.PutBackBrought("desk-1", winKey);
        await desks.IdleAsync();
        Assert.Equal(original, windows.Frames[winKey]);
        Assert.Empty(desks.StateOf("desk-1")!.Brought);
    }

    [Fact]
    public async Task DeskSet_SwitchBackBeforeRun_AndDuringSwitch_AvoidsRedundantWorkAndNeverSticks()
    {
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, new FakeModeApps(), _paths, timeline);

        var wishTouch = TouchWish(ScreenConfig.LegacyPhoneId, "手机");
        var wishDesktop = wishTouch with { Behavior = ScreenBehavior.Desktop };

        desks.SetRemote(true);
        desks.SetWishes([wishTouch]);
        await desks.IdleAsync();

        var winKey = new WindowKey(401, 4001);
        var original = new RectD(50, 50, 700, 500);
        windows.Frames[winKey] = original;
        var winInfo = new WindowInfo(winKey, "Notes", "notes.exe", "memo", false);

        desks.Pull(ScreenConfig.LegacyPhoneId, winInfo);
        await desks.IdleAsync();

        // 1. Toggle back while lane is occupied before reconcile runs: Switching cleared immediately & window untouched
        var busyGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        windows.GateNextMove = busyGate.Task;
        var winOther = new WindowKey(402, 4002);
        windows.Frames[winOther] = new RectD(60, 60, 700, 500);
        desks.Pull(ScreenConfig.LegacyPhoneId, new WindowInfo(winOther, "Other", "other.exe", "o", false));
        await windows.WaitUntilMoveBlockedAsync();

        // While PutBack of winInfo is blocked on busyGate, queue switch -> Desktop and immediately back -> Touch
        bool sawSwitchingState = false;
        void WatchSwitch()
        {
            if (desks.StateOf(ScreenConfig.LegacyPhoneId)?.Work?.Kind == DeskWorkKind.Switching)
                sawSwitchingState = true;
        }
        desks.StateChanged += WatchSwitch;

        desks.SetWishes([wishDesktop]);
        desks.SetWishes([wishTouch]);
        Assert.NotEqual(DeskWorkKind.Switching, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Work?.Kind);

        busyGate.SetResult();
        await desks.IdleAsync();
        desks.StateChanged -= WatchSwitch;
        Assert.False(sawSwitchingState);
        Assert.Equal(winOther, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Placed?.Window.Key);
        Assert.Equal(ScreenBehavior.Touch, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Behavior);

        // 2. Toggle back DURING switch right after Vacate+ResetWidth ends (1e6a0ba):
        var origOther = new RectD(60, 60, 700, 500);
        bool armed = true;
        bool sawSwitchBack = false;
        desks.StateChanged += () =>
        {
            var st = desks.StateOf(ScreenConfig.LegacyPhoneId);
            if (st?.Work is { Kind: DeskWorkKind.Switching, SwitchingTo: ScreenBehavior.Touch })
                sawSwitchBack = true;
            if (armed && st?.Work is null && st?.Placed is null && st?.Behavior == ScreenBehavior.Touch)
            {
                armed = false;
                desks.SetWishes([wishTouch]);
            }
        };

        desks.SetWishes([wishDesktop]);
        await desks.IdleAsync();

        Assert.False(armed);
        Assert.False(sawSwitchBack);
        Assert.Equal(ScreenBehavior.Touch, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Behavior);
        Assert.Null(desks.StateOf(ScreenConfig.LegacyPhoneId)?.Work);
        Assert.Equal(origOther, windows.Frames[winOther]);
    }

    [Fact]
    public async Task DeskSet_MultiScreenMidSwitchToggleBack_DoesNotLeaveOtherScreenStuckInSwitching()
    {
        // Regression test for upstream commit 1e6a0ba: toggling screen B -> Desktop -> Touch
        // while screen A is asynchronously vacating during its own mode switch must cancel B's
        // queued switch ticket instead of dropping it from _switchTickets and leaving B stuck.
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, new FakeModeApps(), _paths, timeline);

        var wishA = TouchWish("screen-a", "屏 A");
        var wishB = TouchWish("screen-b", "屏 B");

        desks.SetRemote(true);
        desks.SetWishes([wishA, wishB]);
        await desks.IdleAsync();

        var keyA = new WindowKey(501, 5001);
        windows.Frames[keyA] = new RectD(20, 20, 700, 500);
        desks.Pull("screen-a", new WindowInfo(keyA, "Term", "WindowsTerminal.exe", "a", false));
        await desks.IdleAsync();

        var moveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        windows.GateNextMove = moveGate.Task;

        // Start switching A to Desktop (blocks inside Vacate's MoveAsync)
        var desktopA = wishA with { Behavior = ScreenBehavior.Desktop };
        var desktopB = wishB with { Behavior = ScreenBehavior.Desktop };
        desks.SetWishes([desktopA, wishB]);
        await windows.WaitUntilMoveBlockedAsync();

        // Now toggle B -> Desktop, then immediately back -> Touch while A is mid-switch
        desks.SetWishes([desktopA, desktopB]);
        Assert.Equal(DeskWorkKind.Switching, desks.StateOf("screen-b")?.Work?.Kind);

        desks.SetWishes([desktopA, wishB]);
        Assert.Null(desks.StateOf("screen-b")?.Work);

        moveGate.SetResult();
        await desks.IdleAsync();

        Assert.Equal(ScreenBehavior.Desktop, desks.StateOf("screen-a")?.Behavior);
        Assert.Null(desks.StateOf("screen-a")?.Work);
        Assert.Equal(ScreenBehavior.Touch, desks.StateOf("screen-b")?.Behavior);
        Assert.Null(desks.StateOf("screen-b")?.Work);
    }

    [Fact]
    public async Task DeskSet_ModeSwitch_AbandonsSlowOpening_AndPreservesStuckLedgerForRecover()
    {
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var apps = new FakeModeApps();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, apps, _paths, timeline);

        var wishTouch = TouchWish(ScreenConfig.LegacyPhoneId, "手机");
        var wishDesktop = wishTouch with { Behavior = ScreenBehavior.Desktop };

        desks.SetRemote(true);
        desks.SetWishes([wishTouch]);
        await desks.IdleAsync();

        // Launch an app whose window poll yields until we request Desktop mode switch
        var slowApp = new AppInfo("slow.exe", "SlowApp", "slow.exe");
        apps.OpenPids[slowApp.AppId] = 777;
        var pollGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        windows.GateShownPoll = pollGate.Task;
        double started = timeline.Now;
        desks.Open(ScreenConfig.LegacyPhoneId, slowApp);
        await windows.WaitUntilShownPollBlockedAsync();
        desks.SetWishes([wishDesktop]);
        pollGate.SetResult();
        await desks.IdleAsync();

        Assert.Equal(ScreenBehavior.Desktop, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Behavior);
        Assert.Null(desks.StateOf(ScreenConfig.LegacyPhoneId)?.Notice);
        Assert.True(timeline.Now - started < 10.0, $"Expected fast abort, elapsed {timeline.Now - started}");

        // Now verify stuck window keeps ledger across mode switch and recovers on next DeskSet
        desks.SetWishes([wishTouch]);
        await desks.IdleAsync();
        var winKey = new WindowKey(801, 8001);
        var orig = new RectD(40, 40, 800, 600);
        windows.Frames[winKey] = orig;
        desks.Pull(ScreenConfig.LegacyPhoneId, new WindowInfo(winKey, "Editor", "Code.exe", "main.cs", false));
        await desks.IdleAsync();

        windows.RefuseMoves = true;
        desks.SetWishes([wishDesktop]);
        await desks.IdleAsync();
        Assert.Equal(ScreenBehavior.Desktop, desks.StateOf(ScreenConfig.LegacyPhoneId)?.Behavior);
        Assert.True(File.Exists(_paths.PhoneRecordFile));

        // Next session recovery restores the orphaned placed record even before screens come online
        windows.RefuseMoves = false;
        var nextDesks = new DeskSet(displays, windows, apps, _paths, timeline);
        nextDesks.Recover();
        await nextDesks.IdleAsync();
        Assert.Equal(orig, windows.Frames[winKey]);
        Assert.False(File.Exists(_paths.PhoneRecordFile));
    }

    [Fact]
    public async Task DesktopDesk_UnreadableWindow_LogsWarningAndSetsNotice()
    {
        var displays = new FakeModeDisplays();
        var windows = new FakeModeWindows();
        var timeline = new FakeTimeline();
        var desks = new DeskSet(displays, windows, new FakeModeApps(), _paths, timeline);

        var desktopWish = TouchWish("desk-log", "桌面") with { Behavior = ScreenBehavior.Desktop };
        desks.SetRemote(true);
        desks.SetWishes([desktopWish]);
        await desks.IdleAsync();

        var goneKey = new WindowKey(901, 9001);
        // Key missing from windows.Frames -> ExistsAsync = false, LookAsync = null
        var info = new WindowInfo(goneKey, "Ghost", "ghost.exe", "missing", false);

        var logs = new List<string>();
        void OnLog(LogLevel _, string msg, DateTimeOffset __) => logs.Add(msg);
        Log.Logged += OnLog;
        try
        {
            desks.Pull("desk-log", info);
            await desks.IdleAsync();
        }
        finally
        {
            Log.Logged -= OnLog;
        }

        Assert.IsType<DeskNotice.WindowGone>(desks.StateOf("desk-log")?.Notice);
        Assert.Contains(logs, line => line.Contains("读不到", StringComparison.Ordinal));
    }

    private static ScreenWish TouchWish(string id, string name) => new(
        id,
        name,
        PhoneChoice.Standard,
        ScreenOrientation.Portrait,
        ScreenFit.Standard,
        ScreenBehavior.Touch);

    private sealed class FakeTimeline : ITimeline
    {
        public double Now { get; private set; }
        public Task SleepAsync(double seconds, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Now += Math.Max(0, seconds);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeModeDisplays : IPhoneDisplays
    {
        private uint _nextId = 100;
        public Dictionary<uint, ScreenFit> Fits { get; } = new();
        public Dictionary<uint, int> Widths { get; } = new();

        public IReadOnlyList<OtherDisplay> OtherDisplays() => [];
        public Task SetModeAsync(uint displayId, DisplayModeInfo mode, bool permanently, CancellationToken ct = default) => Task.CompletedTask;
        public Task<uint> CreateAsync(ScreenFit fit, CancellationToken ct = default) => CreateAsync(fit, null, ct);
        public Task<uint> CreateAsync(ScreenFit fit, string? displayName, CancellationToken ct = default)
        {
            uint id = ++_nextId;
            Fits[id] = fit;
            Widths[id] = fit.BaseWidth;
            return Task.FromResult(id);
        }
        public Task<bool> ReshapeAsync(uint displayId, ScreenFit fit, CancellationToken ct = default)
        {
            Fits[displayId] = fit;
            Widths[displayId] = fit.BaseWidth;
            return Task.FromResult(true);
        }
        public Task<bool> RetireAsync(uint displayId, CancellationToken ct = default)
        {
            Fits.Remove(displayId);
            Widths.Remove(displayId);
            return Task.FromResult(true);
        }
        public Task SetWidthAsync(uint displayId, int width, CancellationToken ct = default)
        {
            Widths[displayId] = width;
            return Task.CompletedTask;
        }
        public bool IsOnline(uint displayId) => Fits.ContainsKey(displayId);
        public ScreenFit? FitOf(uint displayId) => Fits.TryGetValue(displayId, out var f) ? f : null;
        public int? WidthOf(uint displayId) => Widths.TryGetValue(displayId, out int w) ? w : null;
        public RectD? BoundsOf(uint displayId)
        {
            if (!Fits.TryGetValue(displayId, out var fit)) return null;
            int w = Widths[displayId];
            var sz = fit.Size(w);
            return new RectD(2560, 0, sz.Width * 2, sz.Height * 2);
        }
        public RectD? WindowAreaOf(uint displayId) =>
            WindowAreaOf(displayId, Fits.TryGetValue(displayId, out var f) && f.Kind != DeviceKind.Computer);
        public RectD? WindowAreaOf(uint displayId, bool withHomeBar)
        {
            if (BoundsOf(displayId) is not { } b || !Fits.TryGetValue(displayId, out var fit))
                return null;
            if (!withHomeBar) return b;
            int w = Widths[displayId];
            double bar = ScreenFit.HomeBarHeight(fit.Size(w)) * 2;
            return new RectD(b.X, b.Y, b.Width, Math.Max(100, b.Height - bar));
        }
        public RectD? MainArea() => new RectD(0, 0, 1920, 1080);
    }

    private sealed class FakeModeWindows : IWindowControl
    {
        public Dictionary<WindowKey, RectD> Frames { get; } = new();
        public int ZoomTotal { get; private set; }
        public bool RefuseMoves { get; set; }
        public Task? GateNextMove { get; set; }
        public Task? GateShownPoll { get; set; }
        private readonly TaskCompletionSource _moveBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _shownBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitUntilMoveBlockedAsync() => _moveBlocked.Task;
        public Task WaitUntilShownPollBlockedAsync() => _shownBlocked.Task;

        public Task<WindowLook?> LookAsync(WindowKey window) =>
            Task.FromResult(Frames.TryGetValue(window, out var f) ? new WindowLook(f) : null);
        public Task<bool> ExistsAsync(WindowKey window) => Task.FromResult(Frames.ContainsKey(window));
        public Task<bool> IsShownAsync(WindowKey window) => Task.FromResult(Frames.ContainsKey(window));
        public Task<bool> WithdrawnAsync(WindowKey window) => Task.FromResult(false);
        public async Task<RectD?> MoveAsync(WindowKey window, RectD target)
        {
            if (GateNextMove is { } gate)
            {
                GateNextMove = null;
                _moveBlocked.TrySetResult();
                await gate.ConfigureAwait(false);
            }
            if (RefuseMoves || !Frames.ContainsKey(window)) return null;
            Frames[window] = target;
            return target;
        }
        public Task FocusAsync(WindowKey window) => Task.CompletedTask;
        public Task SetFullScreenAsync(WindowKey window, bool fullScreen) => Task.CompletedTask;
        public Task SetMinimizedAsync(WindowKey window, bool minimized) => Task.CompletedTask;
        public Task<bool> CloseAsync(WindowKey window) => Task.FromResult(true);
        public Task<bool> ZoomAsync(WindowKey window, int steps)
        {
            ZoomTotal += steps;
            return Task.FromResult(true);
        }
        public Task<WindowInfo?> AskingWindowAsync(int pid) => Task.FromResult<WindowInfo?>(null);
        public async Task<IReadOnlyList<WindowInfo>> ShownWindowsAsync(int pid)
        {
            if (GateShownPoll is { } gate)
            {
                GateShownPoll = null;
                _shownBlocked.TrySetResult();
                await gate.ConfigureAwait(false);
            }
            return [];
        }
        public Task<Dictionary<WindowKey, RectD>> FramesAsync(int pid) =>
            Task.FromResult(new Dictionary<WindowKey, RectD>());
        public Task<RectD?> CloseButtonAsync(WindowKey window) => Task.FromResult<RectD?>(null);
        public Task<Dictionary<WindowKey, RectD>> SnapshotAsync() =>
            Task.FromResult(new Dictionary<WindowKey, RectD>(Frames));
        public Task RestoreAsync(IReadOnlyDictionary<WindowKey, RectD> snapshot, WindowKey? excluding = null) => Task.CompletedTask;
    }

    private sealed class FakeModeApps : IAppControl
    {
        public Dictionary<string, int> OpenPids { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<int?> OpenAsync(AppInfo app) =>
            Task.FromResult(OpenPids.TryGetValue(app.AppId, out int pid) ? (int?)pid : null);
        public Task<bool> NewWindowAsync(int pid) => Task.FromResult(false);
        public Task<int?> PidOfAsync(AppInfo app) => Task.FromResult<int?>(null);
        public Task<IReadOnlyList<int>> PidsAsync(string appId) => Task.FromResult<IReadOnlyList<int>>([]);
        public Task<bool> QuitAsync(int pid) => Task.FromResult(true);
        public Task<bool> ForceQuitAsync(int pid) => Task.FromResult(true);
        public Task<bool> IsRunningAsync(int pid) => Task.FromResult(OpenPids.Values.Contains(pid));
        public Task<IReadOnlyList<WindowInfo>> AppWindowsAsync(AppInfo app, int? pid = null) =>
            Task.FromResult<IReadOnlyList<WindowInfo>>([]);
    }
}
