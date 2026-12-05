using System;
using System.Text;
using SnugWin.Core.Remotes.RustDesk;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskWireTests
{
    private static byte[] Frame(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        int header = (body.Length << 2) | (body.Length < 64 ? 0 : 1);
        byte[] headerBytes = body.Length < 64
            ? [(byte)header]
            : [(byte)(header & 0xFF), (byte)(header >> 8)];

        var result = new byte[headerBytes.Length + body.Length];
        Buffer.BlockCopy(headerBytes, 0, result, 0, headerBytes.Length);
        Buffer.BlockCopy(body, 0, result, headerBytes.Length, body.Length);
        return result;
    }

    [Fact]
    public void Request_MatchesOneByteHeaderPlusQueryJson()
    {
        byte[] json = Encoding.UTF8.GetBytes("""{"t":"VideoConnCount","c":null}""");
        byte[] expected = [(byte)(json.Length << 2), .. json];
        Assert.Equal(expected, RustDeskWire.Request.ToArray());
    }

    [Fact]
    public void DecodeBody_HandlesIncompleteOneByteAndTwoByteHeaders()
    {
        byte[] reply = Frame("""{"t":"VideoConnCount","c":2}""");
        Assert.Null(RustDeskWire.DecodeBody(ReadOnlySpan<byte>.Empty));
        Assert.Null(RustDeskWire.DecodeBody(reply.AsSpan(0, 10)));

        byte[]? body = RustDeskWire.DecodeBody(reply);
        Assert.NotNull(body);
        Assert.Equal(2, RustDeskWire.DecodeConnections(body));

        byte[] padded = Frame("""{"t":"VideoConnCount","c":0}""" + new string(' ', 80));
        Assert.Equal(1, padded[0] & 3);
        Assert.Null(RustDeskWire.DecodeBody(padded.AsSpan(0, 1)));
        byte[]? paddedBody = RustDeskWire.DecodeBody(padded);
        Assert.NotNull(paddedBody);
        Assert.Equal(0, RustDeskWire.DecodeConnections(paddedBody));
    }

    [Fact]
    public void MalformedOrOversizedReplies_ThrowSpecificFailureInsteadOfZero()
    {
        var wrongType = Assert.Throws<RustDeskWireException>(() =>
            RustDeskWire.DecodeConnections(Encoding.UTF8.GetBytes("""{"t":"Config","c":2}""")));
        Assert.Equal(RustDeskWireFailure.UnexpectedReply, wrongType.Failure);

        var negative = Assert.Throws<RustDeskWireException>(() =>
            RustDeskWire.DecodeConnections(Encoding.UTF8.GetBytes("""{"t":"VideoConnCount","c":-1}""")));
        Assert.Equal(RustDeskWireFailure.UnexpectedReply, negative.Failure);

        var notJson = Assert.Throws<RustDeskWireException>(() =>
            RustDeskWire.DecodeConnections(Encoding.UTF8.GetBytes("not json")));
        Assert.Equal(RustDeskWireFailure.UnexpectedReply, notJson.Failure);

        byte[] huge = [0xFF, 0xFF, 0xFF, 0x7F];
        var tooLarge = Assert.Throws<RustDeskWireException>(() => RustDeskWire.DecodeBody(huge));
        Assert.Equal(RustDeskWireFailure.TooLarge, tooLarge.Failure);
    }
}
