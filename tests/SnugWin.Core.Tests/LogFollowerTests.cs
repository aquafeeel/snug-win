using System;
using System.IO;
using System.Linq;
using System.Text;
using SnugWin.Core.Remote;
using SnugWin.Windows.Sensing;
using Xunit;

namespace SnugWin.Core.Tests;

public sealed class LogFollowerTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void FirstReadFromTail_SkipsLeadingPartialLineWhenLargerThanInitialWindow()
    {
        var big = new LogFollower();
        long size = LogFollower.InitialWindow + 100;
        Assert.Equal((100L, (int)LogFollower.InitialWindow), big.NextRange(7, size));
        Assert.Equal(["第一行", "第二行"], big.Feed(Bytes("截的行\n第一行\n第二行\n")));

        var small = new LogFollower();
        Assert.Equal((0L, 12), small.NextRange(7, 12));
        Assert.Equal(["整行"], small.Feed(Bytes("整行\n")));
    }

    [Fact]
    public void FirstReadWhole_ReadsFromOffsetZeroWhenInitialWindowIsNull()
    {
        var whole = new LogFollower(initialWindow: null);
        long size = LogFollower.InitialWindow + 100;
        Assert.Equal((0L, (int)size), whole.NextRange(7, size));
        Assert.Equal(["第一行"], whole.Feed(Bytes("第一行\n")));
    }

    [Fact]
    public void PartialHeadSpansReads_DiscardsUntilFirstNewlineAcrossChunks()
    {
        var follower = new LogFollower();
        long window = LogFollower.InitialWindow;
        long size = window + 9;
        Assert.Equal((9L, (int)window), follower.NextRange(7, size));

        var filler = new byte[window];
        Array.Fill(filler, (byte)0x41);
        Assert.Empty(follower.Feed(filler));

        var next = Bytes("的\n新行\n");
        Assert.Equal((size, next.Length), follower.NextRange(7, size + next.Length));
        Assert.Equal(["新行"], follower.Feed(next));
    }

    [Fact]
    public void PendingLineJoins_AndSkipsReadWhenUnchanged()
    {
        var follower = new LogFollower();
        var first = Bytes("一行\r\n半");
        var second = Bytes("行\r\n");

        Assert.Null(follower.NextRange(7, 0));
        Assert.Null(follower.NextRange(7, 0));
        Assert.Equal((0L, first.Length), follower.NextRange(7, first.Length));
        Assert.Equal(["一行"], follower.Feed(first));

        long total = first.Length + second.Length;
        Assert.Equal((first.Length, second.Length), follower.NextRange(7, total));
        Assert.Equal(["半行"], follower.Feed(second));
    }

    [Fact]
    public void RotationAndTruncation_ResetOffsetAndDiscardPendingBytes()
    {
        var follower = new LogFollower();
        _ = follower.NextRange(7, 6);
        _ = follower.Feed(Bytes("旧\n半"));

        Assert.Equal((0L, 4), follower.NextRange(8, 4));
        Assert.Equal(["新"], follower.Feed(Bytes("新\n")));

        Assert.Equal((0L, 2), follower.NextRange(8, 2));
        follower.SkipToEnd(8, 100);
        Assert.Null(follower.NextRange(8, 100));

        follower.Reset();
        Assert.Equal((0L, 100), follower.NextRange(8, 100));
    }

    [Fact]
    public void LogTail_TailsAppendPartialLineAndRotationOnDisk()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"snug-logtail-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string logPath = Path.Combine(tempDir, "remote.log");
        try
        {
            var tail = new LogTail(logPath);
            Assert.Empty(tail.Poll());

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(logPath, "line-1\npartial", utf8NoBom);
            Assert.Equal(["line-1"], tail.Poll());
            Assert.Empty(tail.Poll());

            File.AppendAllText(logPath, "-done\nline-2\n", utf8NoBom);
            Assert.Equal(["partial-done", "line-2"], tail.Poll());

            // Truncate / rotate to fresh shorter content
            File.WriteAllText(logPath, "fresh-1\n", utf8NoBom);
            Assert.Equal(["fresh-1"], tail.Poll());

            // SeekToEnd skips existing lines
            File.AppendAllText(logPath, "skip-me\n", utf8NoBom);
            tail.SeekToEnd();
            Assert.Empty(tail.Poll());
            File.AppendAllText(logPath, "after-seek\n", utf8NoBom);
            Assert.Equal(["after-seek"], tail.Poll());

            // initialWindow: null reads entire file even beyond 1 MiB
            string largePath = Path.Combine(tempDir, "large.log");
            string padding = new('x', (int)LogFollower.InitialWindow + 64);
            File.WriteAllText(largePath, $"first-line\n{padding}\nlast-line\n", utf8NoBom);
            var fullTail = new LogTail(largePath, initialWindow: null);
            Assert.Equal(["first-line", padding, "last-line"], fullTail.Poll());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
