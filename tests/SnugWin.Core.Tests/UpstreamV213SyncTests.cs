using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SnugWin.Core.Config;
using SnugWin.Core.Persistence;
using SnugWin.Core.PhoneScreen;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class UpstreamV213SyncTests : IDisposable
{
    private readonly string _tempDir;

    public UpstreamV213SyncTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snugwin-v213-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static readonly JsonSerializerOptions CamelCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static AppInfo App(string id, string? name = null) =>
        new(id, name ?? id, null);

    private static WindowInfo Win(int pid, ulong handle, string appId = "app.exe", string title = "Title", bool minimized = false) =>
        new(new WindowKey(pid, handle), appId, appId, title, minimized);

    private static RunningApp Run(int pid, string appId, params WindowInfo[] windows) =>
        new(App(appId), pid, windows);

    [Fact]
    public void AppConfig_PinnedApps_DefaultsOmissionDedupAndLenientFallback()
    {
        var missing = AppConfig.FromJsonOrDefault("""{"gestures":false}""");
        Assert.Empty(missing.PinnedApps);
        Assert.False(missing.Gestures);

        // Empty pinnedApps is omitted when serialized (default options, camelCase, and JsonFileStore)
        var emptyCfg = new AppConfig().Sanitize();
        string jsonDefault = JsonSerializer.Serialize(emptyCfg);
        string jsonCamel = JsonSerializer.Serialize(emptyCfg, CamelCaseJson);
        Assert.DoesNotContain("pinnedApps", jsonDefault, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pinnedApps", jsonCamel, StringComparison.OrdinalIgnoreCase);

        string storePath = Path.Combine(_tempDir, "config.json");
        var store = new JsonFileStore<AppConfig>(storePath);
        store.Save(emptyCfg);
        string savedEmpty = File.ReadAllText(storePath);
        Assert.DoesNotContain("pinnedApps", savedEmpty, StringComparison.OrdinalIgnoreCase);

        // Dedup preserves first-occurrence order (case-insensitive) and round-trips non-empty
        var deduped = AppConfig.FromJsonOrDefault("""{"pinnedApps":["Code.exe","Notes.exe","code.exe"," "]}""");
        Assert.Equal(["Code.exe", "Notes.exe"], deduped.PinnedApps);
        string serializedPins = JsonSerializer.Serialize(deduped);
        Assert.Contains("\"pinnedApps\":[\"Code.exe\",\"Notes.exe\"]", serializedPins, StringComparison.Ordinal);

        store.Save(deduped);
        var loadedPins = store.LoadOrQuarantine();
        Assert.NotNull(loadedPins);
        Assert.Equal(["Code.exe", "Notes.exe"], loadedPins!.PinnedApps);

        // Lenient fallback for wrong JSON types without quarantining or losing other settings
        string[] malformedPayloads =
        [
            """{"gestures":false,"pinnedApps":"Code.exe"}""",
            """{"gestures":false,"pinnedApps":123}""",
            """{"gestures":false,"pinnedApps":true}""",
            """{"gestures":false,"pinnedApps":{"a":1}}""",
            """{"gestures":false,"pinnedApps":null}"""
        ];

        foreach (string json in malformedPayloads)
        {
            var cfg = AppConfig.FromJsonOrDefault(json);
            Assert.Empty(cfg.PinnedApps);
            Assert.False(cfg.Gestures);

            File.WriteAllText(storePath, json);
            var loaded = store.LoadOrQuarantine();
            Assert.NotNull(loaded);
            Assert.Empty(loaded!.PinnedApps);
            Assert.False(loaded.Gestures);
            Assert.True(File.Exists(storePath));
        }

        // Mixed array skips non-string elements and preserves valid string pins
        var mixed = AppConfig.FromJsonOrDefault("""{"gestures":false,"pinnedApps":["a.exe",42,{"k":"v"},null,"A.EXE","b.exe"]}""");
        Assert.False(mixed.Gestures);
        Assert.Equal(["a.exe", "b.exe"], mixed.PinnedApps);
    }

    [Fact]
    public void AppConfig_SetPinned_AppendsIdempotentlyAndRemoves()
    {
        var c = new AppConfig();
        c = c.SetPinned("a.exe", true);
        c = c.SetPinned("b.exe", true);
        // Re-pinning an existing app (even with different casing) does not move its position
        var same = c.SetPinned("A.EXE", true);
        Assert.Same(c, same);
        Assert.Equal(["a.exe", "b.exe"], c.PinnedApps);
        Assert.True(c.IsPinned("a.exe"));
        Assert.True(c.IsPinned("A.EXE"));

        // Removing missing or whitespace is a no-op
        Assert.Same(c, c.SetPinned("missing.exe", false));
        Assert.Same(c, c.SetPinned("   ", true));

        c = c.SetPinned("A.EXE", false);
        Assert.Equal(["b.exe"], c.PinnedApps);
        Assert.False(c.IsPinned("a.exe"));
    }

    [Fact]
    public void AppList_Ordered_PrioritizesActivationAndFallsBackToFrontToBack()
    {
        var apps = new[]
        {
            Run(1, "a.exe", Win(1, 11, "a.exe"), Win(1, 12, "a.exe")),
            Run(2, "b.exe"),
            Run(3, "c.exe", Win(3, 31, "c.exe")),
            Run(4, "d.exe", Win(4, 41, "d.exe"))
        };

        // 2 and 4 were activated (2 most recent); 1 and 3 were not activated yet, so 3 leads 1 via Z-order [31, 12, 11]
        var list = AppList.Ordered(apps, pins: [], recent: [2, 4], frontToBack: [31, 12, 11], excluding: []);
        Assert.Equal([2, 4, 3, 1], list.Select(x => x.Pid));
        Assert.Equal([12UL, 11UL], list[3].Windows.Select(w => w.Key.Handle));
    }

    [Fact]
    public void AppList_Ordered_SwitchingAToBAndBackToAKeepsAFirstRegardlessOfZOrder()
    {
        var apps = new[]
        {
            Run(1, "a.exe", Win(1, 11, "a.exe", minimized: true)),
            Run(2, "b.exe", Win(2, 21, "b.exe")),
            Run(3, "c.exe", Win(3, 31, "c.exe"))
        };

        // A(1)'s window is off-screen / minimized (absent from frontToBack), yet switching B -> A puts A first
        Assert.Equal([2, 1, 3], AppList.Ordered(apps, pins: [], recent: [2, 1], frontToBack: [21, 31]).Select(x => x.Pid));
        Assert.Equal([1, 2, 3], AppList.Ordered(apps, pins: [], recent: [1, 2], frontToBack: [21, 31]).Select(x => x.Pid));
    }

    [Fact]
    public void AppList_Ordered_WindowlessAndOffscreenUnactivatedAppsTrailInInputOrder()
    {
        var apps = new[]
        {
            Run(1, "a.exe"),
            Run(2, "b.exe", Win(2, 21, "b.exe")),
            Run(3, "c.exe"),
            Run(4, "d.exe", Win(4, 41, "d.exe"))
        };

        var ordered = AppList.Ordered(apps, pins: [], recent: [], frontToBack: [41]);
        Assert.Equal([4, 1, 2, 3], ordered.Select(x => x.Pid));
    }

    [Fact]
    public void AppList_Ordered_PinsLeadInPinOrderAndMultiInstanceSortsByActivationAndZOrder()
    {
        var apps = new[]
        {
            Run(1, "other1.exe"),
            Run(2, "pinB.exe", Win(2, 21, "pinB.exe")),
            Run(3, "pinA.exe"),
            Run(4, "other2.exe"),
            Run(5, "pinB.exe", Win(5, 51, "pinB.exe")),
            Run(6, "pinC.exe", Win(6, 61, "pinC.exe")),
            Run(7, "pinC.exe", Win(7, 71, "pinC.exe"))
        };

        // pinA has no recent entry; pinB has 5 activated more recently than 2; pinC unactivated sorts by Z-order 71 < 61
        var ordered = AppList.Ordered(
            apps,
            pins: ["pinA.exe", "PINB.EXE", "pin.gone", "pinC.exe"],
            recent: [4, 5, 1, 2],
            frontToBack: [71, 61]);

        Assert.Equal([3, 5, 2, 7, 6, 4, 1], ordered.Select(x => x.Pid));
    }

    [Fact]
    public void AppList_ExcludesRemoteAppsInOrderedAndSorted()
    {
        string[] hidden = ["GameViewer*", "crossdesk_service.exe"];
        var installed = new[]
        {
            App("GameViewer.exe", "UU远程"),
            App("crossdesk_service.exe", "CrossDesk"),
            App("notepad.exe", "记事本")
        };
        Assert.Equal(["notepad.exe"], AppList.Sorted(installed, hidden).Select(a => a.AppId));

        var fresh = new[]
        {
            Run(1, "GameViewerServer.exe"),
            Run(2, "CROSSDESK_SERVICE.EXE"),
            Run(3, "notepad.exe")
        };
        Assert.Equal([3], AppList.Ordered(fresh, [], [], [], hidden).Select(x => x.Pid));
        Assert.Equal([1, 2, 3], AppList.Ordered(fresh, [], [], []).Select(x => x.Pid));
    }

    [Fact]
    public void AppList_SplitPinned_PreservesPinOrderSkipsUninstalledAndKeepsOtherOrder()
    {
        var a = App("ghostty.exe", "Ghostty");
        var b = App("notes.exe", "备忘录");
        var c = App("bionic.exe", "Bionic");
        var d = App("Code.exe", "Visual Studio Code");
        var all = AppList.Sorted([a, b, c, d]);

        var (pinned, others) = AppList.SplitPinned(all, ["code.exe", "gone.exe", "notes.exe", "CODE.EXE"]);
        Assert.Equal(["Visual Studio Code", "备忘录"], pinned.Select(x => x.Name));
        Assert.Equal(["Bionic", "Ghostty"], others.Select(x => x.Name));

        var empty = AppList.SplitPinned(all, []);
        Assert.Empty(empty.Pinned);
        Assert.Equal(all.Select(x => x.AppId), empty.Others.Select(x => x.AppId));
    }

    [Fact]
    public void AppList_KeepingOrder_KeysByPidPreservingMultiInstanceOrder()
    {
        var shown = new[]
        {
            Run(20, "code.exe", Win(20, 202, "code.exe", "Two"), Win(20, 201, "code.exe", "One")),
            Run(10, "code.exe", Win(10, 101, "code.exe", "Main"))
        };
        var fresh = new[]
        {
            Run(10, "code.exe", Win(10, 102, "code.exe", "NewWin"), Win(10, 101, "code.exe", "MainRenamed")),
            Run(30, "notepad.exe", Win(30, 301, "notepad.exe", "Draft")),
            Run(20, "code.exe", Win(20, 201, "code.exe", "One"), Win(20, 202, "code.exe", "Two"))
        };

        var kept = AppList.KeepingOrder(shown, fresh);
        Assert.Equal([20, 10, 30], kept.Select(x => x.Pid));
        Assert.Equal([202UL, 201UL], kept[0].Windows.Select(w => w.Key.Handle));
        Assert.Equal([101UL, 102UL], kept[1].Windows.Select(w => w.Key.Handle));
        Assert.Equal("MainRenamed", kept[1].Windows[0].Title);
    }

    [Fact]
    public void AppCatalogState_FreezesPerViewResortsOnPinAndRejectsStaleRefresh()
    {
        var catalog = new AppCatalogState(pins: ["pin.exe"], excluded: ["GameViewer*"]);
        var touch1 = LibraryOwner.Touch("screen-1");
        var touch2 = LibraryOwner.Touch("screen-2");
        var desktop1 = LibraryOwner.Desktop("desk-1");

        var app1 = Run(1, "a.exe", Win(1, 11, "a.exe"));
        var app2 = Run(2, "b.exe", Win(2, 21, "b.exe"));
        var app3 = Run(3, "pin.exe", Win(3, 31, "pin.exe"));
        var excluded = Run(4, "GameViewer.exe", Win(4, 41, "GameViewer.exe"));

        // Touch1 opens first: initial refresh freezes [3 (pin), 2, 1] via frontToBack [21, 11, 31]
        Assert.True(catalog.Want(touch1));
        int gen1 = catalog.Generation;
        var (applied1, _) = catalog.ApplyRefresh([app1, app2, app3, excluded], [21, 11, 31], gen1);
        Assert.True(applied1);
        Assert.Equal([3, 2, 1], catalog.RunningFor(touch1).Select(x => x.Pid));

        // User activates app1 while touch1 is open -> desktop1 opens and sees [3, 1, 2], while touch1 stays frozen [3, 2, 1]
        catalog.RecordActivated(1);
        Assert.True(catalog.Want(desktop1));
        Assert.Equal([3, 2, 1], catalog.RunningFor(touch1).Select(x => x.Pid));
        Assert.Equal([3, 1, 2], catalog.RunningFor(desktop1).Select(x => x.Pid));

        var (applied2, _) = catalog.ApplyRefresh([app1, app2, app3], [21, 11, 31], catalog.Generation);
        Assert.True(applied2);
        Assert.Equal([3, 2, 1], catalog.RunningFor(touch1).Select(x => x.Pid));
        Assert.Equal([3, 1, 2], catalog.RunningFor(desktop1).Select(x => x.Pid));

        // Pinning b.exe immediately resorts BOTH open views
        Assert.True(catalog.SetPins(["pin.exe", "b.exe"]));
        Assert.Equal([3, 2, 1], catalog.RunningFor(desktop1).Select(x => x.Pid));
        Assert.Equal([3, 2, 1], catalog.RunningFor(touch1).Select(x => x.Pid));

        // Releasing touch1 lets it pick up new order on reopen without disturbing desktop1
        Assert.True(catalog.Release(touch1));
        Assert.True(catalog.SetPins(["b.exe"]));
        catalog.RecordActivated(1);
        Assert.True(catalog.Want(touch2));
        Assert.Equal([2, 1, 3], catalog.RunningFor(touch2).Select(x => x.Pid));

        // Forget increments generation so stale refresh is rejected, and terminates PID from recent
        int staleGen = catalog.Generation;
        Assert.True(catalog.Forget(new DeskGone.App(1)));
        Assert.DoesNotContain(1, catalog.Recent);
        var (staleApplied, _) = catalog.ApplyRefresh([app1, app2, app3], [11, 21, 31], staleGen);
        Assert.False(staleApplied);
        Assert.Equal([2, 3], catalog.Running.Select(x => x.Pid));

        // Process exit notification prunes recent history
        catalog.RecordActivated(3);
        catalog.RecordTerminated(3);
        Assert.DoesNotContain(3, catalog.Recent);

        // Reset clears lists but keeps pins
        catalog.Reset();
        Assert.Empty(catalog.Running);
        Assert.Equal(["b.exe"], catalog.Pins);
    }

    [Fact]
    public void ComputerList_SubtitlesAndMultiInstanceActionFor_FormatPinnedStateCorrectly()
    {
        Assert.Equal("Code", ComputerList.WindowSubtitle("Code", pinned: false));
        Assert.Equal("Code · 全屏", ComputerList.WindowSubtitle("Code", pinned: false, detail: "全屏"));
        Assert.Equal("Code · 已置顶", ComputerList.WindowSubtitle("Code", pinned: true));
        Assert.Equal("Code · 已置顶 · 全屏", ComputerList.WindowSubtitle("Code", pinned: true, detail: "全屏"));
        Assert.Equal("Code · 已置顶 · 位于内建屏幕", ComputerList.WindowSubtitle("Code", pinned: true, detail: "位于内建屏幕"));
        Assert.Equal("正在退出", ComputerList.WindowSubtitle("Code", pinned: true, detail: "全屏", status: "正在退出"));
        Assert.Equal("正在关闭", ComputerList.WindowSubtitle("Code", pinned: true, detail: "位于内建屏幕", status: "正在关闭"));

        Assert.Equal(string.Empty, ComputerList.AppSubtitle(pinned: false, quitting: false));
        Assert.Equal("已置顶", ComputerList.AppSubtitle(pinned: true, quitting: false));
        Assert.Equal("正在退出", ComputerList.AppSubtitle(pinned: true, quitting: true));

        // Multi-instance ActionFor skips windowless PID and pulls window from second PID
        var w = Win(2, 200, "code.exe", "Workspace");
        var running = new[] { Run(1, "code.exe"), Run(2, "code.exe", w) };
        var spots = new Dictionary<WindowKey, WindowSpot> { [w.Key] = new WindowSpot.Shown(10) };
        var action = ComputerList.ActionFor(App("code.exe", "VS Code"), 200, running, spots);
        var pull = Assert.IsType<ComputerAppAction.Pull>(action);
        Assert.Equal(w.Key, pull.Window.Key);
    }
}
