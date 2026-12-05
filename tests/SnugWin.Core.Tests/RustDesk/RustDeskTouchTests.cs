using System;
using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Core.Touch;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskTouchTests
{
    private static readonly PointD Finger = new(200, 400);
    private static readonly PointD Stale = new(480, 120);

    private static PointerEvent Ev(PointerEventKind kind, PointD at, double time) =>
        new(kind, at, time);

    private static IReadOnlyList<PointD> CursorAtPresses(IReadOnlyList<PointerEvent> events)
    {
        PointD? cursor = null;
        var points = new List<PointD>();
        foreach (var ev in events)
        {
            switch (ev.Kind)
            {
                case PointerEventKind.Move:
                case PointerEventKind.LeftDrag:
                    cursor = ev.Location;
                    break;
                case PointerEventKind.LeftDown:
                case PointerEventKind.RightDown:
                    if (cursor is { } c)
                        points.Add(c);
                    break;
            }
        }
        return points;
    }

    [Fact]
    public void Consumes_IncludesMoveLeftEventsAndRightButtons()
    {
        var expected = new HashSet<PointerEventKind>
        {
            PointerEventKind.Move,
            PointerEventKind.LeftDown,
            PointerEventKind.LeftDrag,
            PointerEventKind.LeftUp,
            PointerEventKind.RightDown,
            PointerEventKind.RightUp
        };
        Assert.True(expected.SetEquals(new RustDeskTouch().Consumes));
    }

    [Fact]
    public void TapAtCursor_UsesLastMovedCursorInsteadOfStaleButtonPoint()
    {
        var run = new RustDeskRun();
        run.Feed([Ev(PointerEventKind.Move, Finger, 0), Ev(PointerEventKind.LeftDown, Stale, 0.001), Ev(PointerEventKind.LeftUp, Stale, 0.002)]);
        Assert.Equal([TouchInputKind.Press, TouchInputKind.Release], run.Kinds);
        Assert.Equal([Finger, Finger], run.Inputs.Select(i => i.Location).ToArray());
        Assert.Empty(run.Problems);
    }

    [Fact]
    public void PressWithoutMove_FallsBackToEventLocation()
    {
        var run = new RustDeskRun();
        run.Feed([Ev(PointerEventKind.LeftDown, Stale, 0), Ev(PointerEventKind.LeftUp, Stale, 0.1)]);
        Assert.Equal([Stale, Stale], run.Inputs.Select(i => i.Location).ToArray());
    }

    [Fact]
    public void Slide_EmitsRecognizedSlideOnFirstMovementAfterPress()
    {
        var run = new RustDeskRun();
        var a = new PointD(200, 430);
        var b = new PointD(200, 490);
        run.Feed(
        [
            Ev(PointerEventKind.Move, Finger, 0),
            Ev(PointerEventKind.LeftDown, Stale, 0.001),
            Ev(PointerEventKind.Move, a, 0.05),
            Ev(PointerEventKind.LeftDrag, b, 0.1),
            Ev(PointerEventKind.LeftUp, b, 0.2)
        ]);
        Assert.Equal(
            [TouchInputKind.Press, TouchInputKind.Recognized, TouchInputKind.Drag, TouchInputKind.Drag, TouchInputKind.Release],
            run.Kinds);
        Assert.Equal(TouchGesture.Slide, run.Inputs[1].Gesture);
        Assert.Equal([Finger, a, a, b, b], run.Inputs.Select(i => i.Location).ToArray());
        Assert.Empty(run.Problems);
    }

    [Fact]
    public void LongPress_NormalizesRightClickAndIgnoresTrailingLeftUp()
    {
        var run = new RustDeskRun();
        run.Feed(
        [
            Ev(PointerEventKind.Move, Finger, 0),
            Ev(PointerEventKind.RightDown, Stale, 0.6),
            Ev(PointerEventKind.RightUp, Stale, 0.601),
            Ev(PointerEventKind.LeftUp, Finger, 1.0)
        ]);
        Assert.Equal([TouchInputKind.Press, TouchInputKind.Recognized, TouchInputKind.Release], run.Kinds);
        Assert.Equal(TouchGesture.Hold, run.Inputs[1].Gesture);
        Assert.Equal([Finger, Finger, Finger], run.Inputs.Select(i => i.Location).ToArray());
        Assert.Equal([PointerEventKind.Move, PointerEventKind.LeftUp], run.Ignored.Select(i => i.Kind).ToArray());
        Assert.Empty(run.Problems);
    }

    [Fact]
    public void Strays_WhenNotPressedAreIgnored()
    {
        var run = new RustDeskRun();
        run.Feed(
        [
            Ev(PointerEventKind.Move, Finger, 0),
            Ev(PointerEventKind.LeftDrag, Stale, 0.1),
            Ev(PointerEventKind.LeftUp, Stale, 0.2),
            Ev(PointerEventKind.RightUp, Stale, 0.3)
        ]);
        Assert.Empty(run.Inputs);
        Assert.Equal(
            [PointerEventKind.Move, PointerEventKind.LeftDrag, PointerEventKind.LeftUp, PointerEventKind.RightUp],
            run.Ignored.Select(i => i.Kind).ToArray());
    }

    [Fact]
    public void LostRelease_ClosesPriorPressAsSlideBeforeStartingNextPress()
    {
        var next = new PointD(300, 600);
        (PointerEvent[] First, (TouchInputKind Kind, TouchGesture Gesture)[] Closing)[] cases =
        [
            ([Ev(PointerEventKind.LeftDown, Finger, 0.001)], [(TouchInputKind.Recognized, TouchGesture.Slide), (TouchInputKind.Release, TouchGesture.None)]),
            ([Ev(PointerEventKind.LeftDown, Finger, 0.001), Ev(PointerEventKind.Move, Stale, 0.05)], [(TouchInputKind.Release, TouchGesture.None)]),
            ([Ev(PointerEventKind.RightDown, Finger, 0.6)], [(TouchInputKind.Recognized, TouchGesture.Slide), (TouchInputKind.Release, TouchGesture.None)])
        ];

        foreach (var (first, closing) in cases)
        {
            var run = new RustDeskRun();
            run.Feed([Ev(PointerEventKind.Move, Finger, 0), .. first]);
            int before = run.Inputs.Count;
            run.Feed([Ev(PointerEventKind.LeftDown, next, 1.0), Ev(PointerEventKind.LeftUp, next, 1.001)]);
            var tail = run.Inputs.Skip(before).Select(i => (i.Kind, i.Gesture)).ToArray();
            var expectedTail = closing.Concat([(TouchInputKind.Press, TouchGesture.None), (TouchInputKind.Release, TouchGesture.None)]).ToArray();
            Assert.Equal(expectedTail, tail);
            Assert.Empty(run.Problems);
        }
    }

    [Fact]
    public void LateReleaseStaysTap_UsesPressTimeSoNetworkJitterDoesNotTriggerRightClick()
    {
        var phone = new TouchRegion(new RectD(0, 0, 540, 950), 1.0);
        var pipeline = new TouchPipeline([static () => new RustDeskTouch()]);
        _ = pipeline.Take(Ev(PointerEventKind.Move, Finger, 0), 0, [phone]);
        _ = pipeline.Take(Ev(PointerEventKind.LeftDown, Stale, 0.001), 0, [phone]);
        var up = pipeline.Take(Ev(PointerEventKind.LeftUp, Stale, 0.8), 0, [phone]);

        var cmds = up.Actions.OfType<TouchAction.Perform>().Select(a => a.Command).ToArray();
        Assert.Contains(cmds, c => c is TouchCommand.ReplayCurrent);
        Assert.DoesNotContain(cmds, c => c is TouchCommand.RightClick);
    }

    [Fact]
    public void PipelineCorrectsTap_SetsCorrectedLocationOnPressAndRelease()
    {
        var phone = new TouchRegion(new RectD(0, 0, 540, 950), 1.0);
        var pipeline = new TouchPipeline([static () => new RustDeskTouch()]);

        Assert.Equal(TouchStep.Pass, pipeline.Take(Ev(PointerEventKind.Move, Finger, 0), 0, [phone]));

        var down = pipeline.Take(Ev(PointerEventKind.LeftDown, Stale, 0.001), 0, [phone]);
        Assert.Equal(Finger, down.CorrectedLocation);
        Assert.Equal([new TouchAction.HoldOriginal()], down.Actions);

        var up = pipeline.Take(Ev(PointerEventKind.LeftUp, Stale, 0.002), 0, [phone]);
        Assert.Equal(Finger, up.CorrectedLocation);
        Assert.Contains(up.Actions, a => a is TouchAction.Perform { Command: TouchCommand.ReplayCurrent });
    }

    [Fact]
    public void IPhoneRecording_Corrects13Of18StalePressesAndProducesValidGrammar()
    {
        var events = RustDeskFixtures.LoadRecording("ios-touch-mode-20261201").SelectMany(s => s.Events).ToArray();
        var cursor = CursorAtPresses(events);
        var raw = events.Where(e => e.Kind == PointerEventKind.LeftDown).Select(e => e.Location).ToArray();

        Assert.Equal(18, cursor.Count);
        Assert.Equal(13, cursor.Zip(raw, (c, r) => c != r).Count(diff => diff));

        var run = new RustDeskRun();
        run.Feed(events);
        Assert.Empty(run.Problems);
        Assert.Equal(cursor, run.Inputs.Where(i => i.Kind == TouchInputKind.Press).Select(i => i.Location).ToArray());
        Assert.Equal(10, run.Inputs.Count(i => i.Kind == TouchInputKind.Recognized && i.Gesture == TouchGesture.Slide));
    }

    [Fact]
    public void EmulatorRecording_ValidatesEachGestureSegmentAgainstExpectedGrammar()
    {
        var segments = RustDeskFixtures.LoadRecording("android-emulator-touch-20261203");
        TouchInputKind[] tap = [TouchInputKind.Press, TouchInputKind.Release];
        TouchInputKind[] hold = [TouchInputKind.Press, TouchInputKind.Recognized, TouchInputKind.Release];

        var exact = new Dictionary<string, TouchInputKind[]>(StringComparer.Ordinal)
        {
            ["点按A"] = tap,
            ["点按B"] = tap,
            ["点按C"] = tap,
            ["双击"] = [.. tap, .. tap],
            ["长按1秒"] = hold,
            ["按0.6后拖"] = hold,
            ["三指上"] = [],
            ["双指上"] = []
        };
        var slides = new HashSet<string>(StringComparer.Ordinal) { "单指慢上", "单指快上", "按0.3后拖" };

        Assert.Equal(exact.Keys.Concat(slides).ToHashSet(), segments.Select(s => s.Name).ToHashSet());

        foreach (var segment in segments)
        {
            var run = new RustDeskRun();
            run.Feed(segment.Events);
            Assert.Empty(run.Problems);

            if (slides.Contains(segment.Name))
            {
                Assert.True(run.Kinds.Count >= 3);
                Assert.Equal(TouchInputKind.Press, run.Kinds[0]);
                Assert.Equal(TouchInputKind.Recognized, run.Kinds[1]);
                Assert.Equal(TouchGesture.Slide, run.Inputs[1].Gesture);
                Assert.Equal(TouchInputKind.Release, run.Kinds[^1]);
            }
            else
            {
                Assert.Equal(exact[segment.Name], run.Kinds);
            }

            Assert.Equal(
                CursorAtPresses(segment.Events),
                run.Inputs.Where(i => i.Kind == TouchInputKind.Press).Select(i => i.Location).ToArray());
        }
    }
}
