using System;
using System.IO;

namespace SnugWin.Core.Persistence;

public sealed record SnugPaths(string DataDirectory)
{
    public static SnugPaths Default()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new SnugPaths(Path.Combine(baseDir, "SnugWin"));
    }

    public string ConfigFile => Path.Combine(DataDirectory, "config.json");
    public string PhoneRecordFile => Path.Combine(DataDirectory, "phone-screen.json");
    public string ZoomBookFile => Path.Combine(DataDirectory, "zoom.json");
    public string LeftBehindFile => Path.Combine(DataDirectory, "left-behind.json");
    public string OwnedDisplaysFile => Path.Combine(DataDirectory, "owned-displays.json");
    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public string RecordFileForScreen(string? screenId) =>
        string.IsNullOrWhiteSpace(screenId) || string.Equals(screenId, Config.ScreenConfig.LegacyPhoneId, StringComparison.OrdinalIgnoreCase)
            ? PhoneRecordFile
            : Path.Combine(DataDirectory, $"screen-{screenId}.json");

    public string BroughtFileForScreen(string screenId) =>
        Path.Combine(DataDirectory, $"computer-brought-{screenId}.json");

    /// <summary>
    /// Enumerates screen IDs that still have un-returned placed or brought records on disk.
    /// </summary>
    public IReadOnlyList<string> EnumeratePendingScreenIds()
    {
        if (!Directory.Exists(DataDirectory)) return [];

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(PhoneRecordFile))
            ids.Add(Config.ScreenConfig.LegacyPhoneId);

        foreach (var file in Directory.EnumerateFiles(DataDirectory, "screen-*.json"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (stem.Length > "screen-".Length)
                ids.Add(stem["screen-".Length..]);
        }

        foreach (var file in Directory.EnumerateFiles(DataDirectory, "computer-brought-*.json"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (stem.Length > "computer-brought-".Length)
                ids.Add(stem["computer-brought-".Length..]);
        }

        return ids.ToList();
    }
}
