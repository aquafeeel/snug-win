using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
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
    private readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public RustDeskWindowsAdapterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snug-rustdesk-win-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void RemoteAdapter_ReadsFullLogOnFirstTick_MergesMultiDirLogs_AndClearsOnExit()
    {
        string userLogDir = Path.Combine(_tempDir, "user");
        string serverLogDir = Path.Combine(_tempDir, "server");
        string missingDir = Path.Combine(_tempDir, "nonexistent");
        Directory.CreateDirectory(userLogDir);
        Directory.CreateDirectory(serverLogDir);

        string userLog = Path.Combine(userLogDir, "RustDesk_rCURRENT.log");
        string serverLog = Path.Combine(serverLogDir, "RustDesk_rCURRENT.log");
        string missingLog = Path.Combine(missingDir, "RustDesk_rCURRENT.log");

        // Write a >1 MiB user log where the active session started at the very top of the file:
        // initialWindow: null must catch it immediately on tick 1 when SnugWin opens mid-session.
        string filler = new string('x', (int)LogFollower.InitialWindow + 4096);
        File.WriteAllLines(userLog,
        [
            "[2026-12-10 06:00:00.000000 +08:00] INFO [src/ipc.rs:776] Started ipc server at path: \\\\.\\pipe\\RustDesk\\query",
            "[2026-12-10 06:00:01.000000 +08:00] INFO [src/server/video_service.rs:1043] new video service: monitor1",
            @"[2026-12-10 06:00:01.050000 +08:00] DEBUG [src/server/video_service.rs:487] #displays=2, current=1, origin: (1920, 0), width=540, height=950, cpus=16/16, name:\\.\DISPLAY2",
            $"[2026-12-10 06:00:02.000000 +08:00] TRACE [noise] {filler}"
        ], _utf8NoBom);

        var hostStart = new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.FromHours(8));
        var procState = new RustDeskProcessState([100], 100, hostStart);
        var unwritable = new List<string>();

        var adapter = new RustDeskRemoteAdapter(
            [userLog, serverLog, missingLog],
            findHostState: () => procState,
            isInstalled: () => true,
            findUnwritableDirs: () => unwritable,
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

        // Tick 1: mid-session launch reads from offset 0 -> active stream on \\.\DISPLAY2 mapped to #101
        var r1 = adapter.Sample(t0, wasConnected: false, [snug2]);
        Assert.Null(adapter.LogProblem);
        Assert.True(r1.Observation.Present);
        Assert.Equal(101u, r1.Observation.StreamedDisplay);
        Assert.Equal("推流=1路 #101", r1.Observation.Evidence);

        // Tick 2: --cm child spawns while PID 100 stays alive -> session stays present
        procState = new RustDeskProcessState([100, 200], 100, hostStart);
        var r2 = adapter.Sample(t0.AddSeconds(1), wasConnected: true, [snug2]);
        Assert.True(r2.Observation.Present);
        Assert.Equal(101u, r2.Observation.StreamedDisplay);

        // Tick 3: service handoff in server log emits Started ipc server -> clears older stream cleanly
        File.WriteAllLines(serverLog,
        [
            "[2026-12-10 06:00:12.000000 +08:00] INFO [src/ipc.rs:776] Started ipc server at path: \\\\.\\pipe\\RustDesk\\query"
        ], _utf8NoBom);
        var r3 = adapter.Sample(t0.AddSeconds(3), wasConnected: true, [snug2]);
        Assert.False(r3.Observation.Present);
        Assert.Null(r3.Observation.StreamedDisplay);
        Assert.Equal("推流=0路", r3.Observation.Evidence);

        // Tick 4: server log starts streaming \\.\DISPLAY2, then process exits -> streams reset
        File.AppendAllLines(serverLog,
        [
            "[2026-12-10 06:00:14.000000 +08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0",
            @"[2026-12-10 06:00:14.050000 +08:00] DEBUG [src/server/video_service.rs:487] #displays=2, current=0, origin: (1920, 0), width=540, height=950, cpus=16/16, name:\\.\DISPLAY2"
        ], _utf8NoBom);
        var r4 = adapter.Sample(t0.AddSeconds(5), wasConnected: false, [snug2]);
        Assert.True(r4.Observation.Present);
        Assert.Equal(101u, r4.Observation.StreamedDisplay);

        procState = new RustDeskProcessState(Array.Empty<int>(), null, null);
        var r5 = adapter.Sample(t0.AddSeconds(6), wasConnected: true, [snug2]);
        Assert.False(r5.Observation.Present);
        Assert.Null(r5.Observation.StreamedDisplay);

        // Tick 6: Unwritable log directory -> reports problem and absent even if process reopens and streams
        procState = new RustDeskProcessState([300], 300, t0.AddSeconds(7));
        unwritable.Add(@"%APPDATA%\RustDesk\log");
        File.AppendAllLines(serverLog,
        [
            "[2026-12-10 06:00:18.000000 +08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0",
            @"[2026-12-10 06:00:18.050000 +08:00] DEBUG [src/server/video_service.rs:487] #displays=2, current=0, origin: (1920, 0), width=540, height=950, cpus=16/16, name:\\.\DISPLAY2"
        ], _utf8NoBom);
        var r6 = adapter.Sample(t0.AddSeconds(9), wasConnected: false, [snug2]);
        Assert.NotNull(adapter.LogProblem);
        Assert.Contains(@"%APPDATA%\RustDesk\log", adapter.LogProblem);
        Assert.False(r6.Observation.Present);
        Assert.Equal("日志读不到", r6.Observation.Evidence);

        // Tick 7: Permission fixed -> recovers immediately
        unwritable.Clear();
        var r7 = adapter.Sample(t0.AddSeconds(10), wasConnected: false, [snug2]);
        Assert.Null(adapter.LogProblem);
        Assert.True(r7.Observation.Present);
        Assert.Equal(101u, r7.Observation.StreamedDisplay);
    }

    [Fact]
    public void RustDeskHost_ReadLogLinesAndUnwritableDirs_WorkPerDirectoryAndPreserveAclChecks()
    {
        string missing = Path.Combine(_tempDir, "does-not-exist");
        Assert.Null(RustDeskHost.ReadLogLines(DateTimeOffset.UtcNow.AddHours(-1), [missing]));

        string dir1 = Path.Combine(_tempDir, "logs1");
        string dir2 = Path.Combine(_tempDir, "logs2");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);

        File.WriteAllLines(Path.Combine(dir1, "RustDesk_rCURRENT.log"),
        [
            "[2026-12-03 19:00:16.252131 -08:00] INFO [src/server/video_service.rs:1043] new video service: monitor0"
        ]);
        File.WriteAllLines(Path.Combine(dir2, "RustDesk_rCURRENT.log"),
        [
            "[2026-12-03 19:00:18.000000 -08:00] INFO [src/ipc.rs:776] Started ipc server at path: \\\\.\\pipe\\RustDesk\\query"
        ]);

        var read = RustDeskHost.ReadLogLines(DateTimeOffset.UtcNow.AddHours(-1), [missing, dir1, dir2]);
        Assert.NotNull(read);
        Assert.Equal(2, read!.Count);
        Assert.Single(read[0]);
        Assert.Single(read[1]);

        string cfgPath = Path.Combine(_tempDir, "RustDesk2.toml");
        File.WriteAllText(cfgPath, "[options]\ncustom-rendezvous-server = 'my-host.local'\n");
        string? cfg = RustDeskHost.ReadConfigReadOnly([Path.Combine(_tempDir, "missing.toml"), cfgPath]);
        Assert.NotNull(cfg);
        Assert.True(RustDeskCheck.UsesOwnServer(cfg!));

        // AbbreviatePath hides %APPDATA% user path prefix
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string underAppData = Path.Combine(appData, "RustDesk", "log");
        Assert.Equal(@"%APPDATA%\RustDesk\log", RustDeskHost.AbbreviatePath(underAppData));

        // Explicit Deny CreateFiles ACE on a directory is reported as unwritable without writing files
        string deniedDir = Path.Combine(_tempDir, "denied");
        Directory.CreateDirectory(deniedDir);
        using var current = WindowsIdentity.GetCurrent();
        var userSid = current.User!;
        var denyRule = new FileSystemAccessRule(
            userSid,
            FileSystemRights.CreateFiles,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny);

        var dirInfo = new DirectoryInfo(deniedDir);
        var acl = dirInfo.GetAccessControl();
        acl.AddAccessRule(denyRule);
        dirInfo.SetAccessControl(acl);
        try
        {
            var unwritable = RustDeskHost.FindUnwritableLogDirectories([missing, dir1, deniedDir]);
            Assert.Equal([RustDeskHost.AbbreviatePath(deniedDir)], unwritable);
        }
        finally
        {
            var restore = dirInfo.GetAccessControl();
            restore.RemoveAccessRule(denyRule);
            dirInfo.SetAccessControl(restore);
        }
    }
}
