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
    public void Presence_RequiresAuthorizedConnectionsOrActiveLogStreams()
    {
        Assert.True(RustDeskRemote.Observation(connections: 2, streamed: null).Present);
        Assert.False(RustDeskRemote.Observation(connections: 0, streamed: null).Present);

        var unreadable = RustDeskRemote.Observation(connections: null, streamed: null);
        Assert.False(unreadable.Present);
        Assert.Equal("桌面连接=读不到", unreadable.Evidence);
        Assert.Empty(RustDeskRemote.Observation(connections: 1, streamed: null).Controllers);

        var streamFallback = RustDeskRemote.ObservationFromStreams(activeStreams: 1, streamed: 101u);
        Assert.True(streamFallback.Present);
        Assert.Equal(101u, streamFallback.StreamedDisplay);
        Assert.Equal("日志推流=1（IPC已退避） 推流=#101", streamFallback.Evidence);
        Assert.False(RustDeskRemote.ObservationFromStreams(activeStreams: 0, streamed: 101u).Present);
        Assert.Null(RustDeskRemote.ObservationFromStreams(activeStreams: 0, streamed: 101u).StreamedDisplay);
    }

    [Fact]
    public void StreamedOnlyWhilePresent()
    {
        var watching = RustDeskRemote.Observation(connections: 1, streamed: 126u);
        Assert.Equal(126u, watching.StreamedDisplay);
        Assert.Equal("桌面连接=1 推流=#126", watching.Evidence);
        Assert.Null(RustDeskRemote.Observation(connections: 0, streamed: 126u).StreamedDisplay);
        Assert.Null(RustDeskRemote.Observation(connections: null, streamed: 126u).StreamedDisplay);
    }
}
