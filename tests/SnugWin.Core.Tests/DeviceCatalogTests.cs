using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using SnugWin.Core.Config;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.AskLink;
using SnugWin.Core.Remotes.CrossDesk;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Session;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class DeviceCatalogTests
{
    private static readonly FitRemotes AllFitRemotes = new(
        [UURemote.Identity, CrossDeskRemote.Identity, AskLinkRemote.Identity, RustDeskRemote.Identity],
        UURemote.Identity);
    private static PhoneCatalog LoadBundledCatalog()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "device-models.json");
        Assert.True(File.Exists(path), $"Expected device-models.json at {path}");
        return PhoneCatalog.LoadFromFile(path);
    }

    [Fact]
    public void IPhoneDuoScreens()
    {
        // Given a saved legacy inner-screen config, the bundled outer screen, and the verified computer-mode resolution.
        var catalog = LoadBundledCatalog();
        const string saved = """
        {
          "screens": [
            {
              "id": "inner",
              "name": "Duo 内屏",
              "enabled": true,
              "orientation": "landscape",
              "device": {
                "model": "Apple iPhone Duo 内屏",
                "kind": "phone",
                "screen": { "width": 1878, "height": 2670, "points": 669 }
              }
            }
          ]
        }
        """;

        var config = AppConfig.FromJsonOrDefault(saved);
        var inner = Assert.Single(config.EffectiveScreens());
        Assert.Null(inner.Device.Screen.UsesNativeAspectRatio);

        var catalogResolvedConfig = config.ResolveCatalog(catalog);
        var catalogResolvedInner = Assert.Single(catalogResolvedConfig.EffectiveScreens());
        Assert.True(catalogResolvedInner.Device.Screen.UsesNativeAspectRatio);

        var outerModel = catalog.FindModel("Apple iPhone Duo 外屏");
        Assert.NotNull(outerModel);
        var outerChoice = PhoneChoice.FromModel(outerModel!);

        var computer = new PhoneChoice(null, new PhoneScreenSpecData(1878, 2670), DeviceKind.Computer);
        var computerFit = ScreenPlan.Fit(computer, ScreenOrientation.Landscape, UURemote.Viewport);

        // When resolving saved model specs on startup, adding the outer screen, and entering remote mode.
        var resolvedInner = inner with
        {
            Device = catalog.Resolve(inner.Device),
            BaseWidth = 1335
        };
        var updated = config with
        {
            Screens =
            [
                resolvedInner,
                new ScreenConfig
                {
                    Id = "outer",
                    Orientation = ScreenOrientation.Portrait,
                    Device = outerChoice,
                    Name = "Duo 外屏"
                }
            ]
        };

        var wishes = ScreenPlan.Wishes(updated, AllFitRemotes, remote: true);
        Assert.Equal(2, wishes.Count);
        var innerFit = wishes[0].Fit;
        var outerFit = wishes[1].Fit;

        // Then both screens keep touch behavior, landscape inner outputs 2670 x 1878, and outer avoids toolbars.
        Assert.Equal(["inner", "outer"], wishes.Select(w => w.Id).ToArray());
        Assert.Equal([true, true], wishes.Select(w => w.IsTouch).ToArray());
        Assert.Equal(1335, innerFit.BaseWidth);

        var innerSize = innerFit.Size(innerFit.BaseWidth);
        var computerSize = computerFit.Size(computerFit.BaseWidth);
        Assert.Equal(new SizeD(1335, 939), innerSize);
        Assert.Equal(new SizeD(2670, 1878), computerSize);
        Assert.Equal(computerSize, new SizeD(2 * innerSize.Width, 2 * innerSize.Height));
        Assert.Equal((2670, 1878), innerFit.PixelSize(innerFit.BaseWidth));
        Assert.Equal(new SizeD(760, 809), outerFit.Size(outerFit.BaseWidth));
        Assert.Equal(1335, ScreenResolution.Create(resolvedInner.Device, ScreenOrientation.Landscape, UURemote.Viewport)?.Sharpest);

        // Then portrait inner screen also uses its native aspect ratio.
        var portrait = ScreenPlan.Fit(resolvedInner.Device, ScreenOrientation.Portrait, UURemote.Viewport, width: 939);
        Assert.Equal(new SizeD(939, 1335), portrait.Size(portrait.BaseWidth));
        Assert.Equal((1878, 2670), portrait.PixelSize(portrait.BaseWidth));
    }

    [Fact]
    public void BundledComputerFits()
    {
        var catalog = LoadBundledCatalog();
        foreach (var model in catalog.Models.Where(m => m.Kind == DeviceKind.Computer))
        {
            var fit = ScreenFit.FromDevice(model.Screen, DeviceKind.Computer, ScreenOrientation.Landscape, RemoteViewport.FullScreen);
            var cap = ScreenFit.LandscapeMaxPixels;
            Assert.NotEmpty(fit.Widths);
            foreach (int w in fit.Widths)
            {
                var size = fit.Size(w);
                Assert.True(Math.Max(size.Width, size.Height) >= 800 && Math.Min(size.Width, size.Height) >= 525, $"{model.Id} {w}");
                Assert.True(size.Width * 2 <= cap.Width && size.Height * 2 <= cap.Height, $"{model.Id} {w}");
            }
            Assert.Empty(ScreenFitTests.DoubledLessOne(fit.Widths));
            int first = fit.RegistrationOrder[0];
            Assert.True(fit.Size(first).Height * 2 >= cap.Height / 3.0, model.Id);
        }
    }

    [Fact]
    public void PhoneScreenSpecData_UsesNativeAspectRatio_JsonAndEquality()
    {
        var omitted = new PhoneScreenSpecData(1878, 2670, 669);
        string omittedJson = JsonSerializer.Serialize(omitted);
        Assert.DoesNotContain("usesNativeAspectRatio", omittedJson);
        Assert.DoesNotContain("notch", omittedJson);

        var native = new PhoneScreenSpecData(1878, 2670, 669, UsesNativeAspectRatio: true);
        string nativeJson = JsonSerializer.Serialize(native);
        Assert.Contains("\"usesNativeAspectRatio\":true", nativeJson);

        var roundTrip = JsonSerializer.Deserialize<PhoneScreenSpecData>(nativeJson);
        Assert.Equal(native, roundTrip);
        Assert.True(roundTrip?.UsesNativeAspectRatio);

        var explicitFalse = new PhoneScreenSpecData(1878, 2670, 669, UsesNativeAspectRatio: false);
        Assert.NotEqual(omitted, native);
        Assert.NotEqual(omitted, explicitFalse);
        Assert.NotEqual(native, explicitFalse);

        Assert.Equal(
            ScreenFit.FromDevice(omitted, DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport),
            ScreenFit.FromDevice(explicitFalse, DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport));
        Assert.Equal(
            ScreenFit.FromDevice(omitted, DeviceKind.Phone, ScreenOrientation.Landscape, UURemote.Viewport),
            ScreenFit.FromDevice(explicitFalse, DeviceKind.Phone, ScreenOrientation.Landscape, UURemote.Viewport));
    }
}
