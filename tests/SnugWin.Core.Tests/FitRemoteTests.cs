using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using SnugWin.Core.Config;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.AskLink;
using SnugWin.Core.Remotes.CrossDesk;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Remotes.ToDesk;
using SnugWin.Core.Session;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class FitRemoteTests
{
    private static readonly RemoteIdentity ToolbarRemote = new(
        LogName: "ToolbarRemote",
        DisplayName: "工具栏远控",
        ProcessNames: ["toolbar.exe"],
        Viewport: UURemote.Viewport);

    private static readonly RemoteIdentity FullScreenRemote = new(
        LogName: "FullScreenRemote",
        DisplayName: "铺满远控",
        ProcessNames: ["full.exe"],
        Viewport: RemoteViewport.FullScreen);

    [Fact]
    public void FitRemote_JsonRoundTripAndMalformedTypeFallback()
    {
        var cfg = new AppConfig().Sanitize();
        Assert.Null(cfg.EffectiveScreens()[0].FitRemote);

        var added = cfg.WithScreenAdded(ScreenOrientation.Landscape, PhoneChoice.Standard, fitRemote: "CrossDesk");
        var addedScreens = added.EffectiveScreens();
        Assert.Equal(2, addedScreens.Count);
        Assert.Equal("CrossDesk", addedScreens[1].FitRemote);

        string json = JsonSerializer.Serialize(added);
        var decoded = AppConfig.FromJsonOrDefault(json);
        Assert.Equal(addedScreens, decoded.EffectiveScreens());

        var root = JsonNode.Parse(json)!.AsObject();
        var screens = root["Screens"]!.AsArray();
        Assert.False(screens[0]!.AsObject().ContainsKey("fitRemote"));

        foreach (string badJsonValue in new[] { "3", "true", "{}", "[]" })
        {
            screens[1]!.AsObject()["fitRemote"] = JsonNode.Parse(badJsonValue);
            var fallback = AppConfig.FromJsonOrDefault(root.ToJsonString());
            var fallbackScreens = fallback.EffectiveScreens();
            Assert.Equal(2, fallbackScreens.Count);
            Assert.Null(fallbackScreens[1].FitRemote);
        }
    }

    [Fact]
    public void FitRemotes_RemoteFor_UsesExplicitFallbackIndependentOfOrder()
    {
        var screen = new AppConfig().Sanitize().EffectiveScreens()[0];
        var reversed = new FitRemotes([FullScreenRemote, ToolbarRemote], ToolbarRemote);

        Assert.Equal(ToolbarRemote, reversed.RemoteFor(screen));

        screen = screen with { FitRemote = FullScreenRemote.LogName };
        Assert.Equal(FullScreenRemote, reversed.RemoteFor(screen));

        screen = screen with { FitRemote = "UnknownRemote" };
        Assert.Equal(ToolbarRemote, reversed.RemoteFor(screen));
    }

    [Fact]
    public void ScreenPlan_Wishes_FollowPerScreenFitRemote()
    {
        var cfg = new AppConfig()
            .Sanitize()
            .WithScreenAdded(ScreenOrientation.Portrait, PhoneChoice.Standard, fitRemote: FullScreenRemote.LogName);
        var fullScreenId = cfg.EffectiveScreens()[1].Id;
        var remotes = new FitRemotes([ToolbarRemote, FullScreenRemote], ToolbarRemote);

        var wishes = ScreenPlan.Wishes(cfg, remotes, remote: true);
        Assert.Equal([ScreenConfig.LegacyPhoneId, fullScreenId], wishes.Select(w => w.Id).ToArray());
        Assert.True(wishes[0].Fit.Ratio < wishes[1].Fit.Ratio);
        Assert.Equal(
            ScreenFit.FromDevice(PhoneChoice.Standard.Screen, DeviceKind.Phone, ScreenOrientation.Portrait, RemoteViewport.FullScreen),
            wishes[1].Fit);
    }

    [Fact]
    public void ScreenPlan_AdaptsToRemote_MatchesDeviceCategoryNativeAndFixedPixels()
    {
        var cfg = new AppConfig()
            .Sanitize()
            .WithScreenAdded(ScreenOrientation.Landscape, new PhoneChoice("iPad", new PhoneScreenSpecData(1640, 2360, 820), DeviceKind.Tablet))
            .WithScreenAdded(ScreenOrientation.Landscape, new PhoneChoice("PC", new PhoneScreenSpecData(1920, 1080), DeviceKind.Computer));

        var screens = cfg.EffectiveScreens();
        var phone = screens[0];
        var tablet = screens[1];
        var computer = screens[2];

        Assert.True(ScreenPlan.AdaptsToRemote(phone));
        Assert.True(ScreenPlan.AdaptsToRemote(tablet));
        Assert.False(ScreenPlan.AdaptsToRemote(computer));

        var duo = phone with
        {
            Device = new PhoneChoice(
                "Apple iPhone Duo 内屏",
                new PhoneScreenSpecData(1878, 2670, 669, UsesNativeAspectRatio: true))
        };
        Assert.False(ScreenPlan.AdaptsToRemote(duo));

        var fixedPortrait = phone with { FixedNativePixels = true };
        Assert.False(ScreenPlan.AdaptsToRemote(fixedPortrait));

        var fixedLandscape = phone with { Orientation = ScreenOrientation.Landscape, FixedNativePixels = true };
        Assert.True(ScreenPlan.AdaptsToRemote(fixedLandscape));

        // Verify all registered runtime remotes produce valid FitRemotes resolution
        var runtimeRemotes = new FitRemotes(
            [UURemote.Identity, CrossDeskRemote.Identity, AskLinkRemote.Identity, RustDeskRemote.Identity, ToDeskRemote.Identity],
            UURemote.Identity);
        Assert.Equal(UURemote.Identity, runtimeRemotes.RemoteFor(phone));
        Assert.Equal(CrossDeskRemote.Identity, runtimeRemotes.RemoteFor(phone with { FitRemote = "crossdesk" }));
        Assert.Equal(ToDeskRemote.Identity, runtimeRemotes.RemoteFor(phone with { FitRemote = "todesk" }));
    }
}
