using System.Collections.Generic;
using System.Linq;
using SnugWin.Core.Remotes.RustDesk;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskBackoffTests
{
    private static List<int> Asked(bool[] results, int ticks)
    {
        var backoff = new RustDeskBackoff();
        var askedTicks = new List<int>();
        int idx = 0;
        for (int t = 0; t < ticks; t++)
        {
            if (!backoff.ShouldAsk())
                continue;
            bool ok = idx < results.Length ? results[idx++] : true;
            backoff.Record(ok);
            askedTicks.Add(t);
        }
        return askedTicks;
    }

    [Fact]
    public void Healthy_AsksEveryTick()
    {
        Assert.Equal([0, 1, 2, 3, 4], Asked([], ticks: 5));
    }

    [Fact]
    public void Doubles_CapsAtMaxSkipOf32()
    {
        Assert.Equal([0, 2, 5, 10, 19], Asked([false, false, false, false], ticks: 20));

        var longRun = Asked(Enumerable.Repeat(false, 20).ToArray(), ticks: 200);
        var lastThree = longRun.Skip(longRun.Count - 3).ToArray();
        Assert.Equal([33, 33], [lastThree[1] - lastThree[0], lastThree[2] - lastThree[1]]);
    }

    [Fact]
    public void Recovers_ImmediatelyAfterSuccess()
    {
        Assert.Equal([0, 2, 5, 6, 7], Asked([false, false, true], ticks: 8));
    }

    [Fact]
    public void Reset_ClearsPendingSkipInterval()
    {
        var backoff = new RustDeskBackoff();
        Assert.True(backoff.ShouldAsk());
        backoff.Record(false);
        Assert.False(backoff.ShouldAsk());

        backoff.Reset();
        Assert.True(backoff.ShouldAsk());
    }
}
