using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SnugWin.Core.Persistence;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Handover token transferring an existing restoration record across screens without
/// an intermediate bounce back to the physical desktop. The source screen settles its
/// own tracking and resets display width only after the destination persists its ledger.
/// </summary>
public sealed record DeskHandover(PhoneRecord Record, Action Release);

public sealed class DeskPlacement
{
    public WindowInfo Window { get; }
    public PhoneRecord Record { get; set; }
    public int Width { get; set; }
    public RectD? Settled { get; set; }
    public HashSet<WindowKey> Known { get; }
    public bool Asking { get; }

    public DeskPlacement(WindowInfo window, PhoneRecord record, int width, HashSet<WindowKey> known, bool asking)
    {
        Window = window;
        Record = record;
        Width = width;
        Known = known;
        Asking = asking;
    }
}

/// <summary>
/// Mode-specific behavior contract implemented separately by <see cref="TouchDesk"/>
/// and <see cref="DesktopDesk"/>.
/// </summary>
internal interface IDeskMode
{
    ScreenBehavior Behavior { get; }
    IReadOnlySet<WindowKey> Held { get; }
    Task PlaceAsync(WindowInfo window, bool zoom = true, DeskHandover? handover = null);
    DeskHandover? Lend(WindowKey window);
    Task MatchWidthAsync();
    Task RecheckAsync();
    Task RefitAsync();
    Task VerifyAsync();
    Task ReturnAllAsync();
    Task VacateAsync();
}
