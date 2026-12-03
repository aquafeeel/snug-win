using System;
using System.Collections.Generic;
using SnugWin.Core.Touch;

namespace SnugWin.Core.PhoneScreen;

public enum PhoneScreenPhase
{
    Off,
    Preparing,
    Ready,
    Suspended,
    Failed
}

public enum DeskWorkKind
{
    Opening,
    Placing,
    PuttingBack,
    Zooming,
    Reshaping,
    Switching,
    Dismissing
}

public sealed record DeskWork(
    DeskWorkKind Kind,
    string? Label = null,
    ScreenBehavior? SwitchingTo = null);

public abstract record DeskNotice
{
    public sealed record WindowGone(string App) : DeskNotice;
    public sealed record WindowUnresponsive(string App) : DeskNotice;
    public sealed record RecordUnwritable : DeskNotice;
    public sealed record ScreenNotReady : DeskNotice;
    public sealed record OpenFailed(string App) : DeskNotice;
    public sealed record NoNewWindow(string App) : DeskNotice;
    public sealed record NoWindow(string App) : DeskNotice;
    public sealed record QuitStalled(string App, int Pid) : DeskNotice;
    public sealed record Reshaped : DeskNotice;
    public sealed record ReshapeFailed : DeskNotice;
    public sealed record ZoomLeftBehind(string App, int Steps) : DeskNotice;
    public sealed record CircuitBreakerTripped : DeskNotice;
    public sealed record KeptOnDismiss : DeskNotice;
}

public abstract record DeskGone
{
    public sealed record App(int Pid) : DeskGone;
    public sealed record Window(WindowKey Key) : DeskGone;
}

public sealed record PlacedWindow(WindowInfo Window, int Zoom)
{
    public bool Zoomable => ZoomBook.IsZoomable(Window.AppId);
}

/// <summary>
/// Mode-specific subset of <see cref="PhoneDeskState"/>. Only one branch is active at any time.
/// </summary>
public abstract record DeskModeState
{
    public sealed record Touch(
        PlacedWindow? Placed = null,
        bool ListVisible = true,
        CloseButton? CloseButton = null) : DeskModeState;

    public sealed record Desktop(
        IReadOnlySet<WindowKey> Brought) : DeskModeState
    {
        public Desktop() : this(new HashSet<WindowKey>()) { }
    }

    public ScreenBehavior Behavior =>
        this is Touch ? ScreenBehavior.Touch : ScreenBehavior.Desktop;
}

public sealed record PhoneDeskState
{
    private static readonly IReadOnlySet<WindowKey> EmptyKeys = new HashSet<WindowKey>();

    public PhoneScreenPhase ScreenPhase { get; init; } = PhoneScreenPhase.Off;
    public uint? DisplayId { get; init; }
    public DeskWork? Work { get; init; }
    public DeskNotice? Notice { get; init; }
    public IReadOnlySet<int> Quitting { get; init; } = new HashSet<int>();
    public IReadOnlySet<WindowKey> Closing { get; init; } = new HashSet<WindowKey>();
    public bool Dismissed { get; init; }
    public bool StaysOnDismiss { get; init; }
    public DeskModeState Mode { get; init; } = new DeskModeState.Touch();

    public ScreenBehavior Behavior => Mode.Behavior;
    public DeskModeState.Touch? Touch => Mode as DeskModeState.Touch;
    public DeskModeState.Desktop? Desktop => Mode as DeskModeState.Desktop;

    public PlacedWindow? Placed => Touch?.Placed;
    public bool ListVisible => Touch?.ListVisible ?? false;
    public CloseButton? CloseButton => Touch?.CloseButton;
    public IReadOnlySet<WindowKey> Brought => Desktop?.Brought ?? EmptyKeys;
}
