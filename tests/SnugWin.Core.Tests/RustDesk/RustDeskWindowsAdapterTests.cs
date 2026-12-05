using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Remotes.RustDesk;
using SnugWin.Windows.Display;
using SnugWin.Windows.Sensing;
using Xunit;

namespace SnugWin.Core.Tests.RustDesk;

public sealed class RustDeskWindowsAdapterTests : IDisposable
{
    private readonly string _tempDir;

    public RustDeskWindowsAdapterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snug-rustdesk-win-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static byte[] Frame(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        int header = (body.Length << 2) | (body.Length < 64 ? 0 : 1);
        byte[] headerBytes = body.Length < 64 ? [(byte)header] : [(byte)(header & 0xFF), (byte)(header >> 8)];
        byte[] result = new byte[headerBytes.Length + body.Length];
        Buffer.BlockCopy(headerBytes, 0, result, 0, headerBytes.Length);
        Buffer.BlockCopy(body, 0, result, headerBytes.Length, body.Length);
        return result;
    }

    [Fact]
    public async Task RustDeskIpc_Query_HandlesValidReplyAuthRejectTimeoutMissingAndMalformed()
    {
        // 1. Missing pipe -> NotListening
        var missing = RustDeskIpc.Query($@"\\.\pipe\snug-missing-{Guid.NewGuid():N}", timeoutMs: 100);
        Assert.IsType<RustDeskIpcResult.NotListening>(missing);

        // 2. Valid VideoConnCount frame -> Connected(3)
        string validPipe = $"snug-rd-valid-{Guid.NewGuid():N}";
        using (var server = new NamedPipeServerStream(validPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            var serverTask = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                byte[] reqBuf = new byte[64];
                _ = await server.ReadAsync(reqBuf);
                byte[] reply = Frame("""{"t":"VideoConnCount","c":3}""");
                await server.WriteAsync(reply);
                await server.FlushAsync();
                // Wait for client to close before tearing down server pipe
                using var drainCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { while (await server.ReadAsync(reqBuf, drainCts.Token) > 0) { } } catch { }
            });

            var res = RustDeskIpc.Query($@"\\.\pipe\{validPipe}", timeoutMs: 1000);
            var conn = Assert.IsType<RustDeskIpcResult.Connected>(res);
            Assert.Equal(3, conn.Count);
            await serverTask;
        }

        // 3. Immediate 0-byte EOF (RustDesk 1.5.3 peer-exe rejection) -> AuthRejected
        string rejectPipe = $"snug-rd-reject-{Guid.NewGuid():N}";
        using (var server = new NamedPipeServerStream(rejectPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            var serverTask = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                server.Disconnect();
            });

            var res = RustDeskIpc.Query($@"\\.\pipe\{rejectPipe}", timeoutMs: 1000);
            Assert.IsType<RustDeskIpcResult.AuthRejected>(res);
            await serverTask;
        }

        // 4. Malformed reply -> ProtocolError
        string badPipe = $"snug-rd-bad-{Guid.NewGuid():N}";
        using (var server = new NamedPipeServerStream(badPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            var serverTask = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                byte[] reqBuf = new byte[64];
                _ = await server.ReadAsync(reqBuf);
                await server.WriteAsync(Frame("""{"t":"Wrong","c":1}"""));
                await server.FlushAsync();
                using var drainCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { while (await server.ReadAsync(reqBuf, drainCts.Token) > 0) { } } catch { }
            });

            var res = RustDeskIpc.Query($@"\\.\pipe\{badPipe}", timeoutMs: 1000);
            Assert.IsType<RustDeskIpcResult.ProtocolError>(res);
            await serverTask;
        }

        // 5. Partial frame closed mid-frame -> ProtocolError
        string partialPipe = $"snug-rd-partial-{Guid.NewGuid():N}";
        using (var server = new NamedPipeServerStream(partialPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            var serverTask = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                byte[] reqBuf = new byte[64];
                _ = await server.ReadAsync(reqBuf);
                await server.WriteAsync(new byte[] { 0x40, (byte)'{' });
                await server.FlushAsync();
                server.Disconnect();
            });

            var res = RustDeskIpc.Query($@"\\.\pipe\{partialPipe}", timeoutMs: 1000);
            Assert.IsType<RustDeskIpcResult.ProtocolError>(res);
            await serverTask;
        }

        // 6. Silent hang -> TimedOut
        string hangPipe = $"snug-rd-hang-{Guid.NewGuid():N}";
        using (var server = new NamedPipeServerStream(hangPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            using var releaseServer = new CancellationTokenSource();
            var serverTask = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                try { await Task.Delay(1500, releaseServer.Token); } catch { }
            });

            var res = RustDeskIpc.Query($@"\\.\pipe\{hangPipe}", timeoutMs: 80);
            Assert.IsType<RustDeskIpcResult.TimedOut>(res);
            releaseServer.Cancel();
            await serverTask;
        }
    }

    [Fact]
    public void RemoteAdapter_SuppressesAuthRejectedIpcPerPidGenerationAndFallsBackToLogStreams()
    {
        string userLogDir = Path.Combine(_tempDir, "user");
        string serverLogDir = Path.Combine(_tempDir, "server");
        string missingDir = Path.Combine(_tempDir, "nonexistent");
        Directory.CreateDirectory(userLogDir);
        Directory.CreateDirectory(serverLogDir);

        string userLog = Path.Combine(userLogDir, "RustDesk_rCURRENT.log");
        string serverLog = Path.Combine(serverLogDir, "RustDesk_rCURRENT.log");
        string missingLog = Path.Combine(missingDir, "RustDesk_rCURRENT.log");

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var hostStart = new DateTimeOffset(2026, 12, 3, 19, 0, 0, TimeSpan.FromHours(8));

        // Write a stale pre-launch stream line that must be ignored for the new host generation
        File.WriteAllLines(serverLog,
        [
            "[2026-12-03 18:50:00.000000 +08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0"
        ], utf8NoBom);

        var procState = new RustDeskProcessState([100], 100, hostStart);
        int ipcCalls = 0;
        RustDeskIpcResult nextIpc = new RustDeskIpcResult.AuthRejected("peer-exe mismatch");

        var adapter = new RustDeskRemoteAdapter(
            [userLog, serverLog, missingLog],
            findHostState: () => procState,
            queryIpc: () =>
            {
                ipcCalls++;
                return nextIpc;
            },
            isInstalled: () => true,
            activeMonitors: static () =>
            [
                new MonitorSnapshot(
                    StableId: 1u,
                    DeviceName: @"\\.\DISPLAY1",
                    FriendlyName: "Primary",
                    DeviceString: "GPU",
                    Bounds: new RectD(0, 0, 1920, 1080),
                    WorkArea: new RectD(0, 0, 1920, 1040),
                    IsPrimary: true,
                    Mode: new DisplayModeInfo(1920, 1080, 60, 100),
                    AdapterId: new AdapterLuid(1, 0),
                    SourceId: 0)
            ]);

        var snug2 = new SnugDisplayInfo(101u, @"\\.\DISPLAY2", new RectD(1920, 0, 540, 950));
        var t0 = hostStart.AddSeconds(10);

        // Tick 1: AuthRejected probes ONCE; stale pre-launch stream line ignored -> not present
        var r1 = adapter.Sample(t0, wasConnected: false, [snug2]);
        Assert.Equal(1, ipcCalls);
        Assert.False(r1.Observation.Present);
        Assert.Null(r1.Observation.StreamedDisplay);

        // Tick 2: Stream starts on \\.\DISPLAY2 in server log -> Present = true, IPC NOT probed again
        File.AppendAllLines(serverLog,
        [
            "[2026-12-03 19:00:15.100000 +08:00] INFO [src/server/video_service.rs:1043] new video service: monitor1",
            @"[2026-12-03 19:00:15.105000 +08:00] DEBUG [src/server/video_service.rs:487] #displays=2, current=1, origin: (1920, 0), width=540, height=950, cpus=16/16, name:\\.\DISPLAY2"
        ], utf8NoBom);

        var r2 = adapter.Sample(t0.AddSeconds(1), wasConnected: false, [snug2]);
        Assert.Equal(1, ipcCalls);
        Assert.True(r2.Observation.Present);
        Assert.Equal(101u, r2.Observation.StreamedDisplay);
        Assert.Contains("IPC已退避", r2.Observation.Evidence);

        // Tick 3: --cm child process spawns while anchor PID 100 stays alive -> no reset, IPC still suppressed
        procState = new RustDeskProcessState([100, 200], 100, hostStart);
        var r3 = adapter.Sample(t0.AddSeconds(2), wasConnected: true, [snug2]);
        Assert.Equal(1, ipcCalls);
        Assert.True(r3.Observation.Present);
        Assert.Equal(101u, r3.Observation.StreamedDisplay);

        // Tick 4: Stream stops -> Present drops to false
        File.AppendAllLines(serverLog,
        [
            "[2026-12-03 19:00:25.000000 +08:00] INFO [src/server/video_service.rs:1055] stop video service: monitor1"
        ], utf8NoBom);
        var r4 = adapter.Sample(t0.AddSeconds(3), wasConnected: true, [snug2]);
        Assert.Equal(1, ipcCalls);
        Assert.False(r4.Observation.Present);
        Assert.Null(r4.Observation.StreamedDisplay);

        // Tick 5: RustDesk exits completely -> immediate absence without IPC probe
        procState = new RustDeskProcessState(Array.Empty<int>(), null, null);
        var r5 = adapter.Sample(t0.AddSeconds(4), wasConnected: false, [snug2]);
        Assert.Equal(1, ipcCalls);
        Assert.False(r5.Observation.Present);

        // Tick 6: New host generation starts (PID 300) and supports IPC Connected(2) -> probes again!
        procState = new RustDeskProcessState([300], 300, t0.AddSeconds(5));
        nextIpc = new RustDeskIpcResult.Connected(2);
        var r6 = adapter.Sample(t0.AddSeconds(6), wasConnected: false, [snug2]);
        Assert.Equal(2, ipcCalls);
        Assert.True(r6.Observation.Present);
        Assert.Equal("桌面连接=2", r6.Observation.Evidence);
    }

    [Fact]
    public void RustDeskHost_ReadLogLinesAndConfig_SkipMissingDirectoriesSafely()
    {
        string missing = Path.Combine(_tempDir, "does-not-exist");
        Assert.Null(RustDeskHost.ReadLogLines(DateTimeOffset.UtcNow.AddHours(-1), [missing]));

        string dir = Path.Combine(_tempDir, "logs");
        Directory.CreateDirectory(dir);
        string logFile = Path.Combine(dir, "RustDesk_rCURRENT.log");
        File.WriteAllLines(logFile,
        [
            "[2026-12-03 19:00:16.252131 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0"
        ]);

        var read = RustDeskHost.ReadLogLines(DateTimeOffset.UtcNow.AddHours(-1), [missing, dir]);
        Assert.NotNull(read);
        Assert.Single(read!);

        string cfgPath = Path.Combine(_tempDir, "RustDesk2.toml");
        File.WriteAllText(cfgPath, "[options]\ncustom-rendezvous-server = 'my-host.local'\n");
        string? cfg = RustDeskHost.ReadConfigReadOnly([Path.Combine(_tempDir, "missing.toml"), cfgPath]);
        Assert.NotNull(cfg);
        Assert.True(RustDeskCheck.UsesOwnServer(cfg!));
    }
}
