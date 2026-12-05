using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SnugWin.Core.Remotes.RustDesk;

namespace SnugWin.Windows.Sensing;

public abstract record RustDeskIpcResult
{
    public sealed record Connected(int Count) : RustDeskIpcResult;
    public sealed record NotListening : RustDeskIpcResult;
    public sealed record AuthRejected(string Reason) : RustDeskIpcResult;
    public sealed record TimedOut : RustDeskIpcResult;
    public sealed record ProtocolError(string Reason) : RustDeskIpcResult;
    public sealed record SystemError(string Reason) : RustDeskIpcResult;
}

/// <summary>
/// Read-only Windows named-pipe client for RustDesk local IPC (<c>\\.\pipe\RustDesk\query</c>).
/// Uses a bounded timeout and strictly standard client credentials: if RustDesk 1.5.3+ rejects
/// external executables via <c>authorize_windows_main_ipc_connection</c> (immediate 0-byte EOF or
/// access denied), returns <see cref="RustDeskIpcResult.AuthRejected"/> so the caller suppresses
/// repeat probes for the active <c>rustdesk.exe</c> PID and falls back to log-stream detection.
/// </summary>
public static class RustDeskIpc
{
    public const string DefaultPipePath = @"\\.\pipe\RustDesk\query";
    public const int DefaultTimeoutMs = 100;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorBrokenPipe = 109;
    private const int ErrorSemTimeout = 121;
    private const int ErrorPipeBusy = 231;
    private const int ErrorPipeNotConnected = 233;

    public static RustDeskIpcResult Query(string pipePath = DefaultPipePath, int timeoutMs = DefaultTimeoutMs)
    {
        if (string.IsNullOrWhiteSpace(pipePath))
            throw new ArgumentException("Pipe path must not be empty.", nameof(pipePath));

        int effectiveTimeoutMs = Math.Max(1, timeoutMs);
        var (handle, errorCode) = OpenPipeHandle(pipePath, effectiveTimeoutMs);
        if (handle is null || handle.IsInvalid)
        {
            handle?.Dispose();
            return errorCode switch
            {
                ErrorFileNotFound or ErrorPathNotFound => new RustDeskIpcResult.NotListening(),
                ErrorAccessDenied => new RustDeskIpcResult.AuthRejected("权限不足或客户端校验拒绝"),
                ErrorSemTimeout or ErrorPipeBusy => new RustDeskIpcResult.TimedOut(),
                _ => new RustDeskIpcResult.SystemError(new Win32Exception(errorCode).Message)
            };
        }

        NamedPipeClientStream pipe;
        try
        {
            pipe = new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
        }
        catch (Exception ex)
        {
            handle.Dispose();
            return new RustDeskIpcResult.SystemError(ex.Message);
        }

        return Task.Run(async () =>
        {
            using (pipe)
            using (var cts = new CancellationTokenSource(effectiveTimeoutMs))
            {
                return await SendAndReceiveAsync(pipe, cts.Token).ConfigureAwait(false);
            }
        }).GetAwaiter().GetResult();
    }

    private static (SafePipeHandle? Handle, int ErrorCode) OpenPipeHandle(string pipePath, int timeoutMs)
    {
        var handle = CreateFileW(
            pipePath,
            GenericRead | GenericWrite,
            0,
            IntPtr.Zero,
            OpenExisting,
            FileFlagOverlapped,
            IntPtr.Zero);

        if (!handle.IsInvalid)
            return (handle, 0);

        int err = Marshal.GetLastWin32Error();
        handle.Dispose();

        if (err == ErrorPipeBusy && WaitNamedPipeW(pipePath, (uint)timeoutMs))
        {
            var retryHandle = CreateFileW(
                pipePath,
                GenericRead | GenericWrite,
                0,
                IntPtr.Zero,
                OpenExisting,
                FileFlagOverlapped,
                IntPtr.Zero);

            if (!retryHandle.IsInvalid)
                return (retryHandle, 0);

            err = Marshal.GetLastWin32Error();
            retryHandle.Dispose();
        }

        return (null, err);
    }

    private static async Task<RustDeskIpcResult> SendAndReceiveAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        int totalReceived = 0;
        try
        {
            await pipe.WriteAsync(RustDeskWire.Request, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);

            byte[] buffer = new byte[256];
            byte[] received = new byte[512];

            while (true)
            {
                int read = await pipe.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    return totalReceived == 0
                        ? new RustDeskIpcResult.AuthRejected("管道连接被服务端立即关闭（RustDesk 1.5.3 客户端校验限制）")
                        : new RustDeskIpcResult.ProtocolError("没回完就断了");
                }

                if (totalReceived + read > received.Length)
                {
                    if (totalReceived + read > RustDeskWire.MaxBody + 8)
                        return new RustDeskIpcResult.ProtocolError($"回包超过 {RustDeskWire.MaxBody} 字节");
                    Array.Resize(ref received, Math.Max(received.Length * 2, totalReceived + read));
                }

                Buffer.BlockCopy(buffer, 0, received, totalReceived, read);
                totalReceived += read;

                try
                {
                    byte[]? body = RustDeskWire.DecodeBody(received.AsSpan(0, totalReceived));
                    if (body is not null)
                    {
                        int count = RustDeskWire.DecodeConnections(body);
                        return new RustDeskIpcResult.Connected(count);
                    }
                }
                catch (RustDeskWireException ex)
                {
                    return new RustDeskIpcResult.ProtocolError(ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return new RustDeskIpcResult.TimedOut();
        }
        catch (IOException ex)
        {
            int hr = ex.HResult & 0xFFFF;
            if (totalReceived == 0 && (hr == ErrorBrokenPipe || hr == ErrorPipeNotConnected || hr == ErrorAccessDenied))
                return new RustDeskIpcResult.AuthRejected("管道连接被服务端立即关闭（RustDesk 1.5.3 客户端校验限制）");

            return totalReceived == 0
                ? new RustDeskIpcResult.AuthRejected($"管道连接被关闭（{ex.Message}）")
                : new RustDeskIpcResult.ProtocolError("没回完就断了");
        }
        catch (ObjectDisposedException)
        {
            return totalReceived == 0
                ? new RustDeskIpcResult.AuthRejected("管道连接被关闭")
                : new RustDeskIpcResult.ProtocolError("没回完就断了");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);
}
