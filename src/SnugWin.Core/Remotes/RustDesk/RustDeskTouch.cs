using System.Collections.Generic;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Touch;

namespace SnugWin.Core.Remotes.RustDesk;

/// <summary>
/// RustDesk mouse-event normalizer for mobile Touch mode (verified against RustDesk 1.5.5):
/// - Places presses/releases at the last moved/dragged cursor position (enigo reads stale OS cursor when mouse_down follows move_mouse immediately).
/// - Treats left press + release without movement as an already-recognized mobile tap (preserving press time on late releases).
/// - Treats left press + movement as a slide.
/// - Converts mobile long-press right-button events into <see cref="TouchGesture.Hold"/> release and ignores trailing synthetic left-ups.
/// - Closes stuck presses as slides when a new press arrives after a missed release.
/// Ported from upstream <c>RustDeskTouch.swift</c>.
/// </summary>
public sealed class RustDeskTouch : ITouchNormalizer
{
    private enum PressKind
    {
        None,
        Tap,
        Slide,
        Right
    }

    private static readonly IReadOnlySet<PointerEventKind> ConsumedKinds = new HashSet<PointerEventKind>
    {
        PointerEventKind.Move,
        PointerEventKind.LeftDown,
        PointerEventKind.LeftDrag,
        PointerEventKind.LeftUp,
        PointerEventKind.RightDown,
        PointerEventKind.RightUp
    };

    private PointD? _cursor;
    private PressKind _press = PressKind.None;
    private double _tapSince;

    public IReadOnlySet<PointerEventKind> Consumes => ConsumedKinds;

    public Normalized Normalize(PointerEvent ev)
    {
        switch (ev.Kind)
        {
            case PointerEventKind.Move:
            case PointerEventKind.LeftDrag:
            {
                _cursor = ev.Location;
                var drag = new TouchInput(TouchInputKind.Drag, ev.Location, ev.Time);
                switch (_press)
                {
                    case PressKind.Tap:
                        _press = PressKind.Slide;
                        return new Normalized(
                            [TouchInput.Recognized(TouchGesture.Slide, ev.Location, ev.Time)],
                            drag);

                    case PressKind.Slide:
                        return new Normalized(drag);

                    case PressKind.Right:
                    case PressKind.None:
                    default:
                        return Normalized.Ignored;
                }
            }

            case PointerEventKind.LeftDown:
            case PointerEventKind.RightDown:
            {
                var before = LostRelease(ev);
                if (ev.Kind == PointerEventKind.LeftDown)
                {
                    _press = PressKind.Tap;
                    _tapSince = ev.Time;
                }
                else
                {
                    _press = PressKind.Right;
                }
                return new Normalized(
                    before,
                    new TouchInput(TouchInputKind.Press, _cursor ?? ev.Location, ev.Time));
            }

            case PointerEventKind.LeftUp:
            {
                var at = _cursor ?? ev.Location;
                switch (_press)
                {
                    case PressKind.Tap:
                        _press = PressKind.None;
                        return new Normalized(new TouchInput(TouchInputKind.Release, at, _tapSince));

                    case PressKind.Slide:
                        _press = PressKind.None;
                        return new Normalized(new TouchInput(TouchInputKind.Release, at, ev.Time));

                    case PressKind.Right:
                    case PressKind.None:
                    default:
                        return Normalized.Ignored;
                }
            }

            case PointerEventKind.RightUp:
            {
                if (_press != PressKind.Right)
                    return Normalized.Ignored;
                _press = PressKind.None;
                var at = _cursor ?? ev.Location;
                return new Normalized(
                    [TouchInput.Recognized(TouchGesture.Hold, at, ev.Time)],
                    new TouchInput(TouchInputKind.Release, at, ev.Time));
            }

            default:
                return Normalized.Ignored;
        }
    }

    private IReadOnlyList<TouchInput> LostRelease(PointerEvent ev)
    {
        var at = _cursor ?? ev.Location;
        double time = ev.Time;
        return _press switch
        {
            PressKind.None => System.Array.Empty<TouchInput>(),
            PressKind.Slide => [new TouchInput(TouchInputKind.Release, at, time)],
            PressKind.Tap or PressKind.Right =>
            [
                TouchInput.Recognized(TouchGesture.Slide, at, time),
                new TouchInput(TouchInputKind.Release, at, time)
            ],
            _ => System.Array.Empty<TouchInput>()
        };
    }
}
