using System;
using System.Text;
using System.Text.Json;

namespace SnugWin.Core.Remotes.RustDesk;

public enum RustDeskWireFailure
{
    TooLarge,
    UnexpectedReply
}

public sealed class RustDeskWireException : Exception
{
    public RustDeskWireFailure Failure { get; }

    public RustDeskWireException(RustDeskWireFailure failure)
        : base(failure switch
        {
            RustDeskWireFailure.TooLarge => $"回包超过 {RustDeskWire.MaxBody} 字节",
            RustDeskWireFailure.UnexpectedReply => "回的不是桌面连接数",
            _ => failure.ToString()
        })
    {
        Failure = failure;
    }
}

/// <summary>
/// RustDesk local IPC framing and <c>VideoConnCount</c> codec
/// (BytesCodec varint header + JSON body; source: RustDesk 1.5.3 <c>src/ipc.rs</c>).
/// Ported from upstream <c>RustDeskWire.swift</c>.
/// </summary>
public static class RustDeskWire
{
    public const string Query = "VideoConnCount";
    public const int MaxBody = 4096;

    private static readonly byte[] RequestBytes = BuildRequest();

    public static ReadOnlyMemory<byte> Request => RequestBytes;

    private static byte[] BuildRequest()
    {
        byte[] body = Encoding.UTF8.GetBytes($"{{\"t\":\"{Query}\",\"c\":null}}");
        var frame = new byte[1 + body.Length];
        frame[0] = (byte)(body.Length << 2);
        Buffer.BlockCopy(body, 0, frame, 1, body.Length);
        return frame;
    }

    /// <summary>
    /// Extracts one complete payload frame from <paramref name="bytes"/>,
    /// returning <c>null</c> if more bytes are needed.
    /// </summary>
    public static byte[]? DecodeBody(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return null;

        byte first = bytes[0];
        int headerSize = (first & 3) + 1;
        if (bytes.Length < headerSize)
            return null;

        uint header = 0;
        for (int i = 0; i < headerSize; i++)
            header |= (uint)bytes[i] << (i * 8);

        int size = (int)(header >> 2);
        if (size < 0 || size > MaxBody)
            throw new RustDeskWireException(RustDeskWireFailure.TooLarge);

        if (bytes.Length < headerSize + size)
            return null;

        return bytes.Slice(headerSize, size).ToArray();
    }

    /// <summary>
    /// Decodes the authorized remote desktop connection count from a <c>VideoConnCount</c> JSON reply.
    /// </summary>
    public static int DecodeConnections(ReadOnlySpan<byte> body)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new RustDeskWireException(RustDeskWireFailure.UnexpectedReply);

            if (!root.TryGetProperty("t", out var typeProp)
                || typeProp.ValueKind != JsonValueKind.String
                || !string.Equals(typeProp.GetString(), Query, StringComparison.Ordinal))
            {
                throw new RustDeskWireException(RustDeskWireFailure.UnexpectedReply);
            }

            if (!root.TryGetProperty("c", out var countProp)
                || countProp.ValueKind != JsonValueKind.Number
                || !countProp.TryGetInt32(out int count)
                || count < 0)
            {
                throw new RustDeskWireException(RustDeskWireFailure.UnexpectedReply);
            }

            return count;
        }
        catch (JsonException)
        {
            throw new RustDeskWireException(RustDeskWireFailure.UnexpectedReply);
        }
    }
}
