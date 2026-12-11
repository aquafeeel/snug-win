using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Session;
using SnugWin.Windows.Display;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class DisplayDpiScaleTests
{
    private static readonly ScreenFit Fit = ScreenFit.FromDevice(new PhoneScreenSpecData(1440, 3200), DeviceKind.Phone, ScreenOrientation.Portrait, UURemote.Viewport);

    [Theory]
    [InlineData(3, 100, 175)]
    [InlineData(3, 175, 175)]
    [InlineData(3, 200, 175)]
    [InlineData(3, null, 175)]
    [InlineData(4, 100, 200)]
    public async Task Create_UsesClosestSupportedDpiForTheAppliedResolution(int maxRelative, int? initial, int expected)
    {
        var rig = WithDpi(maxRelative, initial);
        var svc = rig.Service();
        uint id = await svc.CreateAsync(Fit);
        var screen = Assert.Single(rig.Desktop, m => m.Cherry is not null);
        Assert.Equal(200, Fit.TargetDpiPercent(Fit.BaseWidth));
        Assert.Equal(Fit.PixelSize(Fit.BaseWidth), (screen.Mode.Width, screen.Mode.Height));
        Assert.Equal(expected, screen.ResolveDpiScalePercent(200));
        Assert.Equal(expected, screen.Mode.DpiScalePercent);
        Assert.Equal(initial == expected ? [] : new[] { expected }, rig.ScaleRequests);
        Assert.Equal(Fit, svc.FitOf(id));
        Assert.Empty(rig.Removes);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task UnsupportedRequestedDpi_DoesNotHideSetterFailureOrIncorrectReadback(bool accept, bool apply)
    {
        var rig = WithDpi(3, 100);
        rig.AcceptScale = accept;
        rig.ApplyScale = apply;
        var svc = rig.Service();
        var error = await Assert.ThrowsAsync<PhoneScreenException>(() => svc.CreateAsync(Fit));
        Assert.Equal(PhoneScreenErrorKind.CreateFailed, error.Kind);
        Assert.Equal([175], rig.ScaleRequests);
        Assert.Equal([0u], rig.Removes);
        Assert.Null(svc.FitOf(0));
    }

    [Fact]
    public void RelativeRange_ReportsOnlyKnownStepsAndRejectsInvalidCapabilities()
    {
        var range = DpiScaleRange.FromRelative(-6, 2)!;
        Assert.Equal(200, range.PercentAt(-2));
        Assert.Equal(-2, range.RelativeFor(200));
        Assert.Equal(225, range.NearestPercent(215));
        Assert.Null(range.PercentAt(3));
        Assert.Equal(400, range.CurrentPercentAt(3));
        Assert.Equal(500, range.CurrentPercentAt(5));
        Assert.Null(range.CurrentPercentAt(-7));
        Assert.Null(range.CurrentPercentAt(6));
        Assert.Null(range.CurrentPercentAt(int.MinValue));
        Assert.Null(range.CurrentPercentAt(int.MaxValue));
        Assert.Equal(200, DpiScaleRange.FromRelative(-1, 2)!.CurrentPercentAt(3));
        Assert.Null(range.RelativeFor(400));
        Assert.Null(DpiScaleRange.FromRelative(0, -1));
        Assert.Null(DpiScaleRange.FromRelative(int.MinValue, int.MaxValue));
    }

    [Fact]
    public void DisplayModeInfo_UnknownDpiDoesNotTriggerFalseScaleDrift()
    {
        var unknown = new DisplayModeInfo(3840, 2160, 60, null);
        var actual150 = new DisplayModeInfo(3840, 2160, 60, 150);
        Assert.True(unknown.IsSameAs(actual150));
        Assert.True(actual150.IsSameAs(unknown));
        Assert.False(new DisplayModeInfo(3840, 2160, 60, 100).IsSameAs(actual150));
    }

    [Fact]
    public void ParseDpiScale_PreservesValidRangeWhenCurrentScaleIsOutsideTable()
    {
        var belowMin = DisplayConfigService.ParseDpiScale(-6, -7, 2);
        Assert.NotNull(belowMin);
        Assert.Null(belowMin.Value.Current);
        Assert.Equal(200, belowMin.Value.Range.NearestPercent(200));
        Assert.Equal(-2, belowMin.Value.Range.RelativeFor(200));

        var aboveLevels = DisplayConfigService.ParseDpiScale(-6, 6, 2);
        Assert.NotNull(aboveLevels);
        Assert.Null(aboveLevels.Value.Current);
        Assert.Equal(225, aboveLevels.Value.Range.NearestPercent(215));

        var aboveMaxWithinTable = DisplayConfigService.ParseDpiScale(-6, 3, 2);
        Assert.NotNull(aboveMaxWithinTable);
        Assert.Equal(400, aboveMaxWithinTable.Value.Current);

        Assert.Null(DisplayConfigService.ParseDpiScale(1, 1, 2));
    }

    [Fact]
    public async Task Create_PollsTransientNullDpiRangeUntilReady()
    {
        var rig = new DisplayOwnershipFixture { Timeout = TimeSpan.FromMilliseconds(1500) };
        rig.Desktop.Add(DisplayOwnershipFixture.Monitor("physical-primary", primary: true));
        var (pw, ph) = Fit.PixelSize(Fit.BaseWidth);
        int nullDpiReads = 0;
        rig.ActiveSnapshot = () =>
        {
            int idx = rig.Desktop.FindIndex(m => m.Cherry is not null);
            if (idx >= 0 && rig.Desktop[idx].DpiRange is null && ++nullDpiReads >= 5)
            {
                var m = rig.Desktop[idx];
                rig.Desktop[idx] = m with
                {
                    DpiRange = DpiScaleRange.FromRelative(0, 3),
                    Mode = m.Mode with { DpiScalePercent = 200 }
                };
            }
            return rig.Desktop.ToArray();
        };
        rig.AttachAs = target =>
        {
            var monitor = DisplayOwnershipFixture.Monitor("phone", target);
            rig.Desktop.Add(monitor with
            {
                DpiRange = null,
                Mode = new DisplayModeInfo(pw, ph, 60, null)
            });
            return monitor.DeviceName;
        };

        var svc = rig.Service();
        uint id = await svc.CreateAsync(Fit);
        var screen = Assert.Single(rig.Desktop, m => m.Cherry is not null);
        Assert.True(nullDpiReads >= 5);
        Assert.Equal([175], rig.ScaleRequests);
        Assert.Equal(175, screen.Mode.DpiScalePercent);
        Assert.Equal(Fit, svc.FitOf(id));
        Assert.Empty(rig.Removes);
    }

    [Fact]
    public async Task Create_FailsAndRollsBackWhenDpiRangeNeverBecomesReady()
    {
        var rig = new DisplayOwnershipFixture();
        rig.Desktop.Add(DisplayOwnershipFixture.Monitor("physical-primary", primary: true));
        var (pw, ph) = Fit.PixelSize(Fit.BaseWidth);
        rig.AttachAs = target =>
        {
            var monitor = DisplayOwnershipFixture.Monitor("phone", target);
            rig.Desktop.Add(monitor with
            {
                DpiRange = null,
                Mode = new DisplayModeInfo(pw, ph, 60, null)
            });
            return monitor.DeviceName;
        };

        var svc = rig.Service();
        var error = await Assert.ThrowsAsync<PhoneScreenException>(() => svc.CreateAsync(Fit));
        Assert.Equal(PhoneScreenErrorKind.CreateFailed, error.Kind);
        Assert.Empty(rig.ScaleRequests);
        Assert.Equal([0u], rig.Removes);
        Assert.Null(svc.FitOf(0));
    }

    private static DisplayOwnershipFixture WithDpi(int maxRelative, int? current)
    {
        var rig = new DisplayOwnershipFixture();
        rig.Desktop.Add(DisplayOwnershipFixture.Monitor("physical-primary", primary: true));
        rig.AttachAs = target =>
        {
            var monitor = DisplayOwnershipFixture.Monitor("phone", target);
            rig.Desktop.Add(monitor with { DpiRange = DpiScaleRange.FromRelative(0, maxRelative),
                Mode = monitor.Mode with { DpiScalePercent = current } });
            return monitor.DeviceName;
        };
        return rig;
    }
}
