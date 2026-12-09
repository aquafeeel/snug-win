using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Windows.Native;

namespace SnugWin.Windows.Windows;

internal sealed record HostWindowSnapshot(
    ulong Handle,
    int Pid,
    bool IsEnabled,
    bool IsResponsive,
    ulong LastActivePopupHandle);

internal sealed record OwnedWindowSnapshot(
    ulong Handle,
    int Pid,
    ulong OwnerHandle,
    string ClassName,
    bool IsVisible,
    bool IsIconic,
    bool IsCloaked,
    bool IsEnabled,
    bool ImmediateOwnerDisabled,
    long Style,
    long ExStyle,
    bool IsResponsive,
    RectD? Bounds,
    bool BoundsReadFailed = false);

internal sealed record AttachedDialogInfo(ulong Handle, RectD Bounds);

internal sealed record AttachedDialogResult(
    bool IsUnreadable,
    IReadOnlyList<AttachedDialogInfo> Dialogs)
{
    public static readonly AttachedDialogResult None = new(false, Array.Empty<AttachedDialogInfo>());
    public static readonly AttachedDialogResult Unreadable = new(true, Array.Empty<AttachedDialogInfo>());

    public SizeD? SheetSize => Dialogs.Count == 0
        ? null
        : new SizeD(Dialogs.Max(d => d.Bounds.Width), Dialogs.Max(d => d.Bounds.Height));
}

/// <summary>
/// Pure classification and safe repositioning logic for modal and file dialogs
/// owned by a tracked Windows application window.
/// </summary>
internal static class AttachedDialogDetector
{
    private const int MaxOwnerHops = 8;
    private const double PositionTolerance = 2.0;

    private static readonly HashSet<string> ExcludedPopupClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "tooltips_class32",
        "SysShadow",
        "IME",
        "MSCTFIME UI",
        "#32768",
        "ComboLBox",
        "DropDown",
        "Auto-Suggest Dropdown",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW"
    };

    public static bool IsDialogCandidate(
        int pid,
        int selfPid,
        string? className,
        bool isVisible,
        bool isIconic,
        bool isCloaked,
        long style,
        long exStyle,
        bool ownerDisabled,
        bool isLastActivePopup)
    {
        if (pid == selfPid) return false;
        if (!isVisible || isIconic || isCloaked) return false;
        if (WindowService.IsExcludedOverlayClass(className)) return false;
        if (!string.IsNullOrEmpty(className) && ExcludedPopupClasses.Contains(className)) return false;
        if ((exStyle & (Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE)) != 0) return false;
        if (!ownerDisabled) return false;

        bool isStandardDialog = string.Equals(className, "#32770", StringComparison.Ordinal);
        bool hasDialogChrome = (style & (Win32.WS_CAPTION | Win32.WS_DLGFRAME | Win32.WS_THICKFRAME)) != 0
            || (exStyle & Win32.WS_EX_DLGMODALFRAME) != 0;
        return isStandardDialog || isLastActivePopup || hasDialogChrome;
    }

    public static AttachedDialogResult Detect(
        HostWindowSnapshot host,
        IReadOnlyList<OwnedWindowSnapshot> candidates,
        int selfPid)
    {
        if (!host.IsResponsive)
            return AttachedDialogResult.Unreadable;

        var ownerByHandle = new Dictionary<ulong, ulong>(candidates.Count);
        foreach (var candidate in candidates)
            ownerByHandle.TryAdd(candidate.Handle, candidate.OwnerHandle);

        var matched = new List<AttachedDialogInfo>();
        foreach (var candidate in candidates)
        {
            if (candidate.Handle == 0 || candidate.Handle == host.Handle) continue;
            if (!IsOwnedByHost(candidate, host.Handle, ownerByHandle)) continue;

            bool ownerDisabled = !host.IsEnabled || candidate.ImmediateOwnerDisabled;
            bool isLastActivePopup = host.LastActivePopupHandle != 0 && candidate.Handle == host.LastActivePopupHandle;
            if (!IsDialogCandidate(
                candidate.Pid,
                selfPid,
                candidate.ClassName,
                candidate.IsVisible,
                candidate.IsIconic,
                candidate.IsCloaked,
                candidate.Style,
                candidate.ExStyle,
                ownerDisabled,
                isLastActivePopup))
            {
                continue;
            }

            if (!candidate.IsResponsive || candidate.BoundsReadFailed)
                return AttachedDialogResult.Unreadable;

            if (candidate.Bounds is not { Width: > 0, Height: > 0 } bounds)
                continue;

            matched.Add(new AttachedDialogInfo(candidate.Handle, bounds));
        }

        return matched.Count == 0
            ? AttachedDialogResult.None
            : new AttachedDialogResult(false, matched);
    }

    /// <summary>
    /// Computes a safe top-left origin for an attached modal dialog after the host window
    /// moves, preserving the dialog's original width and height without shrinking it.
    /// Returns <c>null</c> when the dialog is already safely positioned.
    /// </summary>
    public static PointD? ComputeSafePosition(
        RectD dialogBounds,
        RectD hostBounds,
        RectD targetFrame,
        RectD? monitorWorkArea)
    {
        var container = targetFrame;
        if (monitorWorkArea is { } work
            && !(Math.Abs(targetFrame.MinX - work.MinX) <= 4.0 && Math.Abs(targetFrame.MaxX - work.MaxX) <= 4.0))
        {
            container = work;
        }

        bool offContainer = dialogBounds.MaxX <= container.MinX
            || dialogBounds.MinX >= container.MaxX
            || dialogBounds.MaxY <= container.MinY
            || dialogBounds.MinY >= container.MaxY;

        double desiredX = ComputeAxisPosition(
            dialogBounds.MinX,
            dialogBounds.Width,
            hostBounds.MidX,
            container.MinX,
            container.Width,
            offContainer);

        double desiredY = ComputeAxisPosition(
            dialogBounds.MinY,
            dialogBounds.Height,
            hostBounds.MidY,
            container.MinY,
            container.Height,
            offContainer);

        if (Math.Abs(desiredX - dialogBounds.MinX) <= PositionTolerance
            && Math.Abs(desiredY - dialogBounds.MinY) <= PositionTolerance)
        {
            return null;
        }

        return new PointD(Math.Round(desiredX), Math.Round(desiredY));
    }

    private static double ComputeAxisPosition(
        double dialogMin,
        double dialogSize,
        double hostMid,
        double containerMin,
        double containerSize,
        bool offContainer)
    {
        double containerMax = containerMin + containerSize;
        if (dialogSize > containerSize + PositionTolerance)
            return containerMin;

        double maxAllowed = Math.Max(containerMin, containerMax - dialogSize);
        double candidate = offContainer ? hostMid - dialogSize / 2.0 : dialogMin;
        return Math.Clamp(candidate, containerMin, maxAllowed);
    }

    private static bool IsOwnedByHost(
        OwnedWindowSnapshot candidate,
        ulong hostHandle,
        IReadOnlyDictionary<ulong, ulong> ownerByHandle)
    {
        ulong currentOwner = candidate.OwnerHandle;
        var visited = new HashSet<ulong> { candidate.Handle };
        for (int depth = 0; depth < MaxOwnerHops && currentOwner != 0; depth++)
        {
            if (currentOwner == hostHandle)
                return true;
            if (!visited.Add(currentOwner))
                return false;
            if (!ownerByHandle.TryGetValue(currentOwner, out ulong nextOwner))
                return false;
            currentOwner = nextOwner;
        }
        return false;
    }
}
