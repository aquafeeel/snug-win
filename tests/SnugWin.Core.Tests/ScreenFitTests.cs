using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Session;
using SnugWin.Core.Touch;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class ScreenFitTests
{
    private static readonly SizeD BaseArea = new(540, 897);
    private readonly ScreenFit _fit = ScreenFit.Standard;

    [Fact]
    public void Standard_iPhone17ProMax_Produces540x950AndAllSteps()
    {
        Assert.Equal(new SizeD(540, 950), _fit.Size(540));
        Assert.Equal(new SizeD(1080, 1900), _fit.Size(1080));
        Assert.Equal((1080, 1900), _fit.PixelSize(540));
        Assert.Equal(540, _fit.Widths[0]);
        Assert.Equal(1080, _fit.Widths[^1]);
        for (int i = 1; i < _fit.Widths.Count; i++)
            Assert.Equal(10, _fit.Widths[i] - _fit.Widths[i - 1]);
    }

    [Fact]
    public void ShortScreen_WidensBaseWidthToMeet800Height()
    {
        var iphone8 = ScreenFit.FromDevice(new PhoneScreenSpecData(750, 1334, 375), DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);
        Assert.Equal(620, iphone8.BaseWidth);
        Assert.True(iphone8.Size(620).Height >= 800);
        Assert.True(iphone8.Size(610).Height < 800);
    }

    [Fact]
    public void Ratio_IsClampedBetweenOneAndTwo()
    {
        var fold = ScreenFit.FromDevice(new PhoneScreenSpecData(1856, 2160), DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);
        Assert.Equal(1.0, fold.Ratio);
        Assert.Equal(new SizeD(800, 800), fold.Size(fold.BaseWidth));

        var tall = ScreenFit.FromDevice(new PhoneScreenSpecData(9, 30), DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);
        Assert.Equal(2.0, tall.Ratio);
        Assert.Equal(new SizeD(540, 1080), tall.Size(540));
    }

    [Fact]
    public void WidthToFit_SelectsNarrowestStepThatFits()
    {
        Assert.Equal(540, _fit.WidthToFit(BaseArea, BaseArea, 540));
        Assert.Equal(540, _fit.WidthToFit(new SizeD(542, 898), BaseArea, 540));
        Assert.Equal(740, _fit.WidthToFit(new SizeD(740, 897), BaseArea, 540));
        Assert.Equal(580, _fit.WidthToFit(new SizeD(574, 897), BaseArea, 540));
        Assert.Equal(580, _fit.WidthToFit(new SizeD(580, 897), BaseArea, 540));
        Assert.Equal(610, _fit.WidthToFit(new SizeD(540, 1000), BaseArea, 540));
        Assert.Equal(1080, _fit.WidthToFit(new SizeD(1200, 897), BaseArea, 540));
    }

    [Fact]
    public void WidthHolding_SelectsNarrowestStepAccountingForFixedMargins()
    {
        var panel = new SizeD(882, 448);
        Assert.Equal(890, _fit.WidthHolding(panel, BaseArea, 540));
        // Smaller attached modal: narrowest step
        Assert.Equal(540, _fit.WidthHolding(new SizeD(420, 160), BaseArea, 540));
        // Height overflows base area: at width 600, usable height is 1056 - 25 - 31 = 1000 (proportional WidthToFit would pick 610)
        Assert.Equal(600, _fit.WidthHolding(new SizeD(540, 1000), BaseArea, 540));
        // Wider than widest step: clamps to widest step
        Assert.Equal(1080, _fit.WidthHolding(new SizeD(1300, 600), BaseArea, 540));
    }

    [Fact]
    public void WidthHolding_IsIndependentOfCurrentStep()
    {
        SizeD AreaAt(int width)
        {
            var screen = _fit.Size(width);
            return new SizeD(screen.Width, screen.Height - 25 - ScreenFit.HomeBarHeight(screen));
        }

        foreach (int current in new[] { 540, 700, 890, 1080 })
        {
            Assert.Equal(890, _fit.WidthHolding(new SizeD(882, 448), AreaAt(current), current));
            Assert.Equal(540, _fit.WidthHolding(new SizeD(420, 160), AreaAt(current), current));
            Assert.Equal(600, _fit.WidthHolding(new SizeD(540, 1000), AreaAt(current), current));
        }
    }

    [Fact]
    public void WidthHolding_WithWindowsPixelScale_IsIndependentOfCurrentStep()
    {
        const double scale = 2.0;
        const double taskbarMarginPx = 80.0;

        SizeD PixelAreaAt(int width)
        {
            var screen = _fit.Size(width);
            double barPx = Math.Round(ScreenFit.HomeBarHeight(screen) * scale);
            return new SizeD(screen.Width * scale, screen.Height * scale - taskbarMarginPx - barPx);
        }

        foreach (int current in new[] { 540, 700, 890, 1080 })
        {
            Assert.Equal(890, _fit.WidthHolding(new SizeD(1764, 896), PixelAreaAt(current), current, scale));
            Assert.Equal(540, _fit.WidthHolding(new SizeD(840, 320), PixelAreaAt(current), current, scale));
            Assert.Equal(590, _fit.WidthHolding(new SizeD(1080, 1920), PixelAreaAt(current), current, scale));
        }
    }

    [Fact]
    public void Scale_And_HomeBarHeight_MatchSpec()
    {
        Assert.Equal(1.0, ScreenFit.Scale(540));
        Assert.Equal(2.0, ScreenFit.Scale(1080));
        Assert.Equal(28.0, ScreenFit.HomeBarHeight(540));
        Assert.Equal(56.0, ScreenFit.HomeBarHeight(1080));
    }

    [Fact]
    public void EveryStepIsHiDPI_PhonePortrait()
    {
        for (int i = 80; i <= 240; i++)
        {
            double r = i / 100.0;
            var f = new ScreenFit(r);
            Assert.NotEmpty(f.Widths);
            Assert.Empty(DoubledLessOne(f.Widths));
            foreach (int w in f.Widths)
            {
                var size = f.Size(w);
                Assert.True(size.Width >= ScreenFit.MinWidth && size.Height >= ScreenFit.MinLongSide, $"{r} {w}");
                Assert.True(size.Width * 2 <= ScreenFit.MaxPixels.Width && size.Height * 2 <= ScreenFit.MaxPixels.Height, $"{r} {w}");
            }
        }
    }

    [Theory]
    [InlineData(ScreenOrientation.Portrait)]
    [InlineData(ScreenOrientation.Landscape)]
    public void EveryStepIsHiDPI_Elsewhere(ScreenOrientation orientation)
    {
        int start = orientation == ScreenOrientation.Portrait ? 90 : 25;
        int end = orientation == ScreenOrientation.Portrait ? 210 : 105;
        var cap = orientation == ScreenOrientation.Portrait ? ScreenFit.MaxPixels : ScreenFit.LandscapeMaxPixels;
        int?[] wanteds = [null, 300, 661, 952, 1470, 2560, 5000];

        for (int i = start; i <= end; i++)
        {
            double r = i / 100.0;
            foreach (int? wanted in wanteds)
            {
                var f = new ScreenFit(r, orientation, DeviceKind.Tablet, wanted);
                Assert.NotEmpty(f.Widths);
                Assert.True(f.Widths[^1] <= f.BaseWidth * 2, $"{r} {wanted}");
                Assert.Empty(DoubledLessOne(f.Widths));
                foreach (int w in f.Widths)
                {
                    var size = f.Size(w);
                    Assert.True(Math.Max(size.Width, size.Height) >= 800 && Math.Min(size.Width, size.Height) >= 525, $"{r} {w}");
                    Assert.True(size.Width * 2 <= cap.Width && size.Height * 2 <= cap.Height, $"{r} {w}");
                }
            }
        }
    }

    [Fact]
    public void SkipsDoubledLessOne()
    {
        var ipad9 = new PhoneScreenSpecData(1620, 2160, 810);
        var fit = ScreenFit.FromDevice(ipad9, DeviceKind.Tablet, ScreenOrientation.Landscape, UURemote.Viewport);
        Assert.Equal(871, fit.BaseWidth);
        Assert.Equal(new SizeD(871, 653), fit.Size(fit.BaseWidth));
        Assert.Equal(1731, fit.Widths[^1]);
        Assert.DoesNotContain(1741, fit.Widths);
        Assert.Empty(DoubledLessOne(fit.Widths));

        var choice = new PhoneChoice(null, ipad9, DeviceKind.Tablet);
        var res = ScreenResolution.Create(choice, ScreenOrientation.Landscape, UURemote.Viewport);
        Assert.NotNull(res);
        Assert.Equal(871, res!.MinWidth);
        Assert.Equal(1731, res.MaxWidth);
        Assert.Equal(1731, res.WidthFromStored(1741));
        Assert.Equal(1731, ScreenFit.FromDevice(ipad9, DeviceKind.Tablet, ScreenOrientation.Landscape, UURemote.Viewport, width: 1741).BaseWidth);
    }

    [Fact]
    public void Viewport_UsesRemoteViewportOrFullScreen()
    {
        var iPhoneAir = new PhoneScreenSpecData(1260, 2736, 420);
        var toolbar = ScreenFit.FromDevice(iPhoneAir, DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);
        var fullScreen = ScreenFit.FromDevice(iPhoneAir, DeviceKind.Phone, ScreenOrientation.Portrait, RemoteViewport.FullScreen);
        Assert.True(Math.Abs(toolbar.Ratio - 730.0 / 420.0) < 1e-9);
        Assert.Equal(2.0, fullScreen.Ratio);
        Assert.Equal(toolbar.BaseWidth, fullScreen.BaseWidth);
    }

    [Fact]
    public void ViewportExceptions_TabletDeductionAndComputerNativeUnchanged()
    {
        var ipad = new PhoneScreenSpecData(1640, 2360, 820);
        var insetTop = new RemoteViewport(TabletPortrait: new ViewportInsets(Vertical: 44));
        var tablet = ScreenFit.FromDevice(ipad, DeviceKind.Tablet, ScreenOrientation.Portrait, insetTop);
        Assert.True(Math.Abs(tablet.Ratio - 1136.0 / 820.0) < 1e-9);
        Assert.Equal(
            ScreenFit.FromDevice(ipad, DeviceKind.Tablet, ScreenOrientation.Portrait, RemoteViewport.FullScreen).BaseWidth,
            tablet.BaseWidth);

        var air = new PhoneScreenSpecData(956, 1470, Notch: 33);
        Assert.Equal(
            ScreenFit.FromDevice(air, DeviceKind.Computer, ScreenOrientation.Landscape, RemoteViewport.FullScreen),
            ScreenFit.FromDevice(air, DeviceKind.Computer, ScreenOrientation.Landscape, UURemote.Viewport));

        var duo = new PhoneScreenSpecData(1878, 2670, 669, UsesNativeAspectRatio: true);
        foreach (var orientation in Enum.GetValues<ScreenOrientation>())
        {
            Assert.Equal(
                ScreenFit.FromDevice(duo, DeviceKind.Phone, orientation, RemoteViewport.FullScreen),
                ScreenFit.FromDevice(duo, DeviceKind.Phone, orientation, UURemote.Viewport));
        }
    }

    internal static IReadOnlyList<int> DoubledLessOne(IReadOnlyList<int> widths) =>
        widths.Where(width => widths.Any(w => 2 * w - 1 == width)).ToList();
}
