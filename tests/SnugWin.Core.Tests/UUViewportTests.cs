using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SnugWin.Core.Config;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Session;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class UUViewportTests
{
    private static PhoneCatalog LoadBundledCatalog() =>
        PhoneCatalog.LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Assets", "device-models.json"));

    private static ScreenFit Fit(PhoneScreenSpecData screen, DeviceKind kind, ScreenOrientation orientation) =>
        ScreenFit.FromDevice(screen, kind, orientation, UURemote.Viewport);

    /// <summary>
    /// Exact 2.14 ratio computation for UU toolbar verification:
    /// default-fitted UU screens must remain bit-for-bit identical across all bundled models.
    /// </summary>
    private static double LegacyRatio(PhoneScreenSpecData screen, DeviceKind kind, ScreenOrientation orientation)
    {
        double shortSide = screen.Width;
        double longSide = screen.Height;
        bool native = screen.UsesNativeAspectRatio == true;
        return (kind, orientation) switch
        {
            (DeviceKind.Phone, ScreenOrientation.Portrait) =>
                Math.Clamp(
                    longSide / shortSide - (native ? 0.0 : 2.0 * 91.0) / (screen.Points ?? 400.0),
                    ScreenFit.MinRatio,
                    ScreenFit.MaxRatio),
            (DeviceKind.Phone, ScreenOrientation.Landscape) =>
                Math.Clamp(
                    (screen.Points ?? 400.0) / (longSide * (screen.Points ?? 400.0) / shortSide - (native ? 0.0 : 82.0 + 72.0)),
                    ScreenFit.MinLandscapeRatio,
                    ScreenFit.MaxLandscapeRatio),
            (DeviceKind.Tablet, ScreenOrientation.Portrait) =>
                Math.Clamp(longSide / shortSide, ScreenFit.MinRatio, ScreenFit.MaxRatio),
            (DeviceKind.Tablet, ScreenOrientation.Landscape) =>
                Math.Clamp(shortSide / longSide, ScreenFit.MinLandscapeRatio, ScreenFit.MaxLandscapeRatio),
            _ => 0.0
        };
    }

    [Fact]
    public void DesignSize_MatchesStandard540x950()
    {
        var phone = Fit(PhoneChoice.Standard.Screen, DeviceKind.Phone, ScreenOrientation.Portrait);
        Assert.Equal(ScreenFit.Standard.Size(ScreenFit.DesignWidth), phone.Size(ScreenFit.DesignWidth));
    }

    [Fact]
    public void LegacySizes_Unchanged()
    {
        var landscape = Fit(PhoneChoice.Standard.Screen, DeviceKind.Phone, ScreenOrientation.Landscape);
        Assert.Equal(new SizeD(957, 525), landscape.Size(landscape.BaseWidth));

        var ipad = new PhoneScreenSpecData(1640, 2360, 820);
        var portrait = Fit(ipad, DeviceKind.Tablet, ScreenOrientation.Portrait);
        var wide = Fit(ipad, DeviceKind.Tablet, ScreenOrientation.Landscape);
        Assert.Equal(new SizeD(661, 951), portrait.Size(portrait.BaseWidth));
        Assert.Equal(new SizeD(952, 662), wide.Size(wide.BaseWidth));
    }

    [Fact]
    public void CatalogRatio_BitForBitUnchangedFromV214()
    {
        var catalog = LoadBundledCatalog();
        foreach (var model in catalog.Models.Where(m => m.Kind.IsTouch()))
        {
            foreach (var orientation in Enum.GetValues<ScreenOrientation>())
            {
                double expected = LegacyRatio(model.Screen, model.Kind, orientation);
                double actual = Fit(model.Screen, model.Kind, orientation).Ratio;
                Assert.True(
                    BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
                    $"{model.Id} {orientation}: expected {expected:R} != actual {actual:R}");
            }
        }
    }

    [Fact]
    public void Sharpest_UnchangedFromV214ExceptSquareFoldables()
    {
        var catalog = LoadBundledCatalog();
        foreach (var model in catalog.Models.Where(m => m.Kind.IsTouch()))
        {
            foreach (var orientation in Enum.GetValues<ScreenOrientation>())
            {
                double legacy = LegacyRatio(model.Screen, model.Kind, orientation);
                if (legacy == 1.0) continue;

                var res = ScreenResolution.Create(PhoneChoice.FromModel(model), orientation, UURemote.Viewport);
                Assert.NotNull(res);
                int across = orientation == ScreenOrientation.Portrait
                    ? model.Screen.Width
                    : (int)Math.Round(model.Screen.Width / legacy, MidpointRounding.AwayFromZero);
                int half = across / 2;
                int? expected = res!.MinWidth < half && half <= res.MaxWidth ? half : null;
                Assert.Equal(expected, res.Sharpest);
            }
        }
    }

    [Fact]
    public void CustomAspectRatios_BitForBitUnchangedFromV214()
    {
        var samples = new List<(int W, int H)> { (1200, 2336), (800, 1344), (1480, 1599) };
        for (int w = 700; w <= 1300; w += 37)
        {
            for (int h = 1300; h <= 2900; h += 53)
                samples.Add((w, h));
        }

        DeviceKind[] touchKinds = [DeviceKind.Phone, DeviceKind.Tablet];
        foreach (var (w, h) in samples)
        {
            var screen = new PhoneScreenSpecData(w, h);
            foreach (var kind in touchKinds)
            {
                foreach (var orientation in Enum.GetValues<ScreenOrientation>())
                {
                    double expected = LegacyRatio(screen, kind, orientation);
                    double actual = Fit(screen, kind, orientation).Ratio;
                    Assert.True(
                        BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual),
                        $"{kind} {w}x{h} {orientation}: expected {expected:R} != actual {actual:R}");
                }
            }
        }
    }
}
