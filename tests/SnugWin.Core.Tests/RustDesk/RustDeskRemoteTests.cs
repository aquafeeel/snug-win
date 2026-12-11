using System;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.RustDesk;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskRemoteTests
{
    [Fact]
    public void Identity_MatchesInjectorProcessAndProperties()
    {
        var identity = RustDeskRemote.Identity;
        Assert.Equal("1.5.5", RustDeskRemote.VerifiedVersion);
        Assert.Equal("RustDesk", identity.LogName);
        Assert.Equal("RustDesk", identity.DisplayName);
        Assert.Contains("rustdesk.exe", identity.ProcessNames, StringComparer.OrdinalIgnoreCase);

        Assert.True(RustDeskRemote.MatchesInjectorExecutable("/Applications/RustDesk.app/Contents/MacOS/RustDesk"));
        Assert.True(RustDeskRemote.MatchesInjectorExecutable(@"C:\Program Files\RustDesk\rustdesk.exe"));
        Assert.False(RustDeskRemote.MatchesInjectorExecutable("/Applications/RustDesk.app/Contents/MacOS/service"));
        Assert.False(RustDeskRemote.MatchesInjectorExecutable(@"C:\Program Files\RustDesk\RustDeskService.exe"));

        Assert.IsType<RustDeskTouch>(identity.CreateNormalizer());
        Assert.Equal(ScreenDiscovery.Anytime, identity.ScreenDiscovery);
        Assert.True(identity.OpensOnMainScreen);
    }

    [Fact]
    public void Presence_RequiresActiveVideoStream()
    {
        Assert.False(RustDeskRemote.Observation(new RustDeskStreams(), readable: true).Present);

        var one = Streams(new RustDeskLogEvent.StreamStarted(0));
        var obs = RustDeskRemote.Observation(one, readable: true);
        Assert.True(obs.Present);
        Assert.Empty(obs.Controllers);
        Assert.Null(obs.StreamedDisplay);
        Assert.Equal("推流=1路", obs.Evidence);
    }

    [Fact]
    public void Streamed_ReportsDisplayOnlyWhenSingleStreamAndAnnotated()
    {
        var watching = Streams(
            new RustDeskLogEvent.StreamStarted(2),
            new RustDeskLogEvent.StreamDisplay(2, 126u));
        var obs = RustDeskRemote.Observation(watching, readable: true);
        Assert.Equal(126u, obs.StreamedDisplay);
        Assert.Equal("推流=1路 #126", obs.Evidence);

        var two = Streams(
            new RustDeskLogEvent.StreamStarted(2),
            new RustDeskLogEvent.StreamDisplay(2, 126u),
            new RustDeskLogEvent.StreamStarted(0));
        var obsTwo = RustDeskRemote.Observation(two, readable: true);
        Assert.True(obsTwo.Present);
        Assert.Null(obsTwo.StreamedDisplay);
        Assert.Equal("推流=2路", obsTwo.Evidence);
    }

    [Fact]
    public void Unreadable_ReturnsAbsentEvenWhenStreamsCached()
    {
        var watching = Streams(
            new RustDeskLogEvent.StreamStarted(2),
            new RustDeskLogEvent.StreamDisplay(2, 126u));
        var obs = RustDeskRemote.Observation(watching, readable: false);
        Assert.False(obs.Present);
        Assert.Null(obs.StreamedDisplay);
        Assert.Equal("日志读不到", obs.Evidence);

        Assert.Contains(@"%APPDATA%\RustDesk\log", RustDeskRemote.UnwritableLogs([@"%APPDATA%\RustDesk\log"]));
    }

    private static RustDeskStreams Streams(params RustDeskLogEvent[] events)
    {
        var s = new RustDeskStreams();
        foreach (var ev in events)
            s.Take(ev);
        return s;
    }
}
