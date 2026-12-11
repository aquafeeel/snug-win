using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SnugWin.Core.Remote;

namespace SnugWin.Windows.Sensing;

/// <summary>
/// Non-locking file reader wrapping <see cref="LogFollower"/> for remote-desktop logs.
/// Reads newly appended bytes with shared read/write/delete access and tracks Windows file IDs
/// across log rotations. Ported from upstream <c>LogTail.swift</c>.
/// </summary>
public sealed class LogTail
{
    private readonly LogFollower _follower;

    public string Path { get; }

    public LogTail(string path, long? initialWindow = LogFollower.InitialWindow)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        _follower = new LogFollower(initialWindow);
    }

    public IReadOnlyList<string> Poll()
    {
        if (!File.Exists(Path))
            return Array.Empty<string>();

        try
        {
            using var stream = new FileStream(
                Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            ulong? fileId = TryGetFileId(stream.SafeFileHandle);
            var range = _follower.NextRange(fileId, stream.Length);
            if (range is null)
                return Array.Empty<string>();

            stream.Seek(range.Value.Offset, SeekOrigin.Begin);
            var buffer = new byte[range.Value.Count];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int n = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (n == 0) break;
                totalRead += n;
            }

            return totalRead == 0
                ? Array.Empty<string>()
                : _follower.Feed(buffer.AsSpan(0, totalRead));
        }
        catch (FileNotFoundException)
        {
            return Array.Empty<string>();
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<string>();
        }
    }

    public void SeekToEnd()
    {
        if (!File.Exists(Path)) return;
        try
        {
            using var stream = new FileStream(
                Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            ulong? fileId = TryGetFileId(stream.SafeFileHandle);
            _follower.SkipToEnd(fileId, stream.Length);
        }
        catch
        {
            // ignore inaccessible candidate
        }
    }

    public void Reset() => _follower.Reset();

    internal static ulong? TryGetFileId(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info)
            ? ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow
            : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);
}
