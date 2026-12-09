using System;
using SnugWin.Core.PhoneScreen;
using SnugWin.Windows.Native;
using SnugWin.Windows.Windows;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class AttachedDialogDetectorTests
{
    private const int HostPid = 4242;
    private const int SelfPid = 9999;
    private const ulong HostHandle = 0x1000;

    private static HostWindowSnapshot Host(bool enabled = false, bool responsive = true, ulong lastActivePopup = 0) =>
        new(HostHandle, HostPid, enabled, responsive, lastActivePopup);

    private static OwnedWindowSnapshot Candidate(
        ulong handle = 0x2000,
        int pid = HostPid,
        ulong owner = HostHandle,
        string className = "#32770",
        bool visible = true,
        bool iconic = false,
        bool cloaked = false,
        bool enabled = true,
        bool immediateOwnerDisabled = true,
        long style = Win32.WS_CAPTION | Win32.WS_DLGFRAME,
        long exStyle = 0,
        bool responsive = true,
        RectD? bounds = null,
        bool boundsReadFailed = false) =>
        new(
            handle,
            pid,
            owner,
            className,
            visible,
            iconic,
            cloaked,
            enabled,
            immediateOwnerDisabled,
            style,
            exStyle,
            responsive,
            bounds ?? new RectD(2500, 100, 882, 448),
            boundsReadFailed);

    [Fact]
    public void Detect_StandardFileDialogOwnedByDisabledHost_ReturnsSheetSize()
    {
        var result = AttachedDialogDetector.Detect(
            Host(enabled: false, lastActivePopup: 0x2000),
            [Candidate(bounds: new RectD(2560, 120, 882, 448))],
            SelfPid);

        Assert.False(result.IsUnreadable);
        var dialog = Assert.Single(result.Dialogs);
        Assert.Equal(0x2000UL, dialog.Handle);
        Assert.Equal(new SizeD(882, 448), result.SheetSize);
    }

    [Fact]
    public void Detect_TransitiveOwnedModalDialog_WalksOwnerChainAndTakesMaxBounds()
    {
        var savePanel = Candidate(
            handle: 0x2000,
            owner: HostHandle,
            enabled: false,
            bounds: new RectD(2560, 100, 882, 448));
        var confirmOverwrite = Candidate(
            handle: 0x3000,
            owner: 0x2000,
            immediateOwnerDisabled: true,
            bounds: new RectD(2680, 200, 920, 220));

        var result = AttachedDialogDetector.Detect(
            Host(enabled: false, lastActivePopup: 0x3000),
            [savePanel, confirmOverwrite],
            SelfPid);

        Assert.False(result.IsUnreadable);
        Assert.Equal(2, result.Dialogs.Count);
        Assert.Equal(new SizeD(920, 448), result.SheetSize);
    }

    [Fact]
    public void Detect_NonWin32ModalDialogWithCaptionOrLastActivePopup_IsDetected()
    {
        var wpfModal = Candidate(
            handle: 0x2100,
            className: "HwndWrapper[App;;1234]",
            style: Win32.WS_CAPTION,
            bounds: new RectD(2560, 80, 900, 520));

        var result = AttachedDialogDetector.Detect(
            Host(enabled: false, lastActivePopup: 0x2100),
            [wpfModal],
            SelfPid);

        Assert.False(result.IsUnreadable);
        Assert.Equal(new SizeD(900, 520), result.SheetSize);
    }

    [Theory]
    [InlineData(false, false, false, 0L, "#32770", true, HostPid)]        // hidden
    [InlineData(true, true, false, 0L, "#32770", true, HostPid)]          // iconic
    [InlineData(true, false, true, 0L, "#32770", true, HostPid)]          // cloaked
    [InlineData(true, false, false, Win32.WS_EX_TOOLWINDOW, "#32770", true, HostPid)] // floating tool window
    [InlineData(true, false, false, Win32.WS_EX_NOACTIVATE, "#32770", true, HostPid)] // non-activating popup
    [InlineData(true, false, false, 0L, "tooltips_class32", true, HostPid)]           // tooltip
    [InlineData(true, false, false, 0L, "SysShadow", true, HostPid)]                  // DWM shadow
    [InlineData(true, false, false, 0L, "IME", true, HostPid)]                        // IME
    [InlineData(true, false, false, 0L, "MSCTFIME UI", true, HostPid)]                // CTF IME
    [InlineData(true, false, false, 0L, "#32768", true, HostPid)]                     // popup menu
    [InlineData(true, false, false, 0L, "CrossDesk.PrivacyWindow", true, HostPid)]    // privacy overlay
    [InlineData(true, false, false, 0L, "#32770", true, SelfPid)]                     // SnugWin overlay
    [InlineData(true, false, false, 0L, "#32770", false, HostPid)]                    // modeless window (owner enabled)
    public void Detect_FiltersNoiseNonModalAndOverlays(
        bool visible,
        bool iconic,
        bool cloaked,
        long exStyle,
        string className,
        bool ownerDisabled,
        int pid)
    {
        var result = AttachedDialogDetector.Detect(
            Host(enabled: !ownerDisabled),
            [Candidate(
                pid: pid,
                className: className,
                visible: visible,
                iconic: iconic,
                cloaked: cloaked,
                immediateOwnerDisabled: ownerDisabled,
                exStyle: exStyle)],
            SelfPid);

        Assert.False(result.IsUnreadable);
        Assert.Empty(result.Dialogs);
        Assert.Null(result.SheetSize);
    }

    [Fact]
    public void Detect_ZeroSizedDummyAndUnownedWindows_AreIgnored()
    {
        var zeroSized = Candidate(handle: 0x2000, owner: HostHandle, bounds: new RectD(0, 0, 0, 0));
        var unowned = Candidate(handle: 0x2001, owner: 0x9999, bounds: new RectD(100, 100, 882, 448));

        var result = AttachedDialogDetector.Detect(Host(enabled: false), [zeroSized, unowned], SelfPid);

        Assert.False(result.IsUnreadable);
        Assert.Empty(result.Dialogs);
    }

    [Fact]
    public void Detect_OwnerCycle_TerminatesSafely()
    {
        var a = Candidate(handle: 0x2001, owner: 0x2002);
        var b = Candidate(handle: 0x2002, owner: 0x2001);

        var result = AttachedDialogDetector.Detect(Host(enabled: false), [a, b], SelfPid);

        Assert.False(result.IsUnreadable);
        Assert.Empty(result.Dialogs);
    }

    [Fact]
    public void Detect_HostOrDialogUnresponsiveOrUnreadableBounds_ReturnsUnreadable()
    {
        var hungHost = AttachedDialogDetector.Detect(Host(responsive: false), [], SelfPid);
        Assert.True(hungHost.IsUnreadable);

        var hungDialog = AttachedDialogDetector.Detect(
            Host(enabled: false),
            [Candidate(responsive: false)],
            SelfPid);
        Assert.True(hungDialog.IsUnreadable);

        var failedBounds = AttachedDialogDetector.Detect(
            Host(enabled: false),
            [Candidate(boundsReadFailed: true)],
            SelfPid);
        Assert.True(failedBounds.IsUnreadable);
    }

    [Fact]
    public void ComputeSafePosition_KeepsInsideDialogUntouchedAndClampsOverflowWithoutShrinking()
    {
        var targetArea = new RectD(2560, 0, 1780, 3040);
        var hostBounds = targetArea;

        // Already completely inside -> null (2568 + 1764 = 4332 <= 4340)
        Assert.Null(AttachedDialogDetector.ComputeSafePosition(
            new RectD(2568, 200, 1764, 896),
            hostBounds,
            targetArea,
            targetArea));

        // Spills off right edge -> clamped inside right edge preserving width
        var rightOverflow = AttachedDialogDetector.ComputeSafePosition(
            new RectD(3100, 200, 1764, 896),
            hostBounds,
            targetArea,
            targetArea);
        Assert.Equal(new PointD(2576, 200), rightOverflow);

        // Overlaps home bar at bottom -> lifted above bottom of targetArea
        var bottomOverflow = AttachedDialogDetector.ComputeSafePosition(
            new RectD(2570, 2400, 1764, 896),
            hostBounds,
            targetArea,
            targetArea);
        Assert.Equal(new PointD(2570, 2144), bottomOverflow);

        // Stranded on another monitor -> centered on host inside screen
        var stranded = AttachedDialogDetector.ComputeSafePosition(
            new RectD(100, 100, 1764, 896),
            hostBounds,
            targetArea,
            targetArea);
        Assert.Equal(new PointD(2568, 1072), stranded);
    }

    [Fact]
    public void ComputeSafePosition_WiderThanLadderLeftAlignsAndDesktopRestoreUsesWorkArea()
    {
        var maxVirtualArea = new RectD(2560, 0, 2160, 3688);
        // Wider than max virtual screen width (2600 > 2160): left-align to screen origin
        var tooWide = AttachedDialogDetector.ComputeSafePosition(
            new RectD(2340, 200, 2600, 1200),
            maxVirtualArea,
            maxVirtualArea,
            maxVirtualArea);
        Assert.Equal(new PointD(2560, 200), tooWide);
        // Once aligned to MinX, no second move
        Assert.Null(AttachedDialogDetector.ComputeSafePosition(
            new RectD(2560, 200, 2600, 1200),
            maxVirtualArea,
            maxVirtualArea,
            maxVirtualArea));

        // Restoring a smaller host window onto physical desktop work area must not clamp dialog to host size
        var restoredHost = new RectD(120, 140, 600, 420);
        var physicalWork = new RectD(0, 0, 1920, 1040);
        Assert.Null(AttachedDialogDetector.ComputeSafePosition(
            new RectD(100, 120, 882, 448),
            restoredHost,
            restoredHost,
            physicalWork));
    }
}
