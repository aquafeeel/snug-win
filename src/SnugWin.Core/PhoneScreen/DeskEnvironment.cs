using System;
using System.Collections.Generic;
using SnugWin.Core.Persistence;
using SnugWin.Core.Support;

namespace SnugWin.Core.PhoneScreen;

/// <summary>
/// Shared services, zoom/left-behind ledgers, and coordinate translation helpers
/// shared across every desk managed by <see cref="DeskSet"/>.
/// </summary>
public sealed class DeskEnvironment
{
    public IPhoneDisplays Displays { get; }
    public IWindowControl Windows { get; }
    public IAppControl Apps { get; }
    public ITimeline Timeline { get; }
    public SnugPaths Paths { get; }
    public ZoomSteps DefaultZoom { get; set; }
    public ZoomBook ZoomBook { get; }
    public JsonFileStore<ZoomBook> ZoomFile { get; }
    public LeftBehindBook LeftBehind { get; }
    public JsonFileStore<LeftBehindBook> LeftBehindFile { get; }

    public DeskEnvironment(
        IPhoneDisplays displays,
        IWindowControl windows,
        IAppControl apps,
        ITimeline timeline,
        SnugPaths paths,
        ZoomSteps defaultZoom,
        ZoomBook? sharedZoomBook = null,
        JsonFileStore<ZoomBook>? sharedZoomFile = null,
        LeftBehindBook? sharedLeftBehind = null,
        JsonFileStore<LeftBehindBook>? sharedLeftBehindFile = null)
    {
        Displays = displays;
        Windows = windows;
        Apps = apps;
        Timeline = timeline;
        Paths = paths;
        DefaultZoom = defaultZoom.Sanitize();
        ZoomFile = sharedZoomFile ?? new JsonFileStore<ZoomBook>(paths.ZoomBookFile);
        ZoomBook = sharedZoomBook ?? ZoomFile.LoadOrQuarantine() ?? new ZoomBook();
        LeftBehindFile = sharedLeftBehindFile ?? new JsonFileStore<LeftBehindBook>(paths.LeftBehindFile);
        LeftBehind = sharedLeftBehind ?? LeftBehindFile.LoadOrQuarantine() ?? new LeftBehindBook();
    }

    public RectD OriginalFrame(RectD frame, uint displayId)
    {
        if (Displays.BoundsOf(displayId) is { } screenBounds
            && screenBounds.Contains(frame.Center)
            && Displays.MainArea() is { } main)
        {
            double w = Math.Min(frame.Width, main.Width);
            double h = Math.Min(frame.Height, main.Height);
            return new RectD(Math.Round(main.MidX - w / 2), Math.Round(main.MidY - h / 2), w, h);
        }
        return frame;
    }

    public async System.Threading.Tasks.Task<DeskNotice> UnreachableAsync(WindowInfo window) =>
        await Windows.ExistsAsync(window.Key)
            ? new DeskNotice.WindowUnresponsive(window.AppName)
            : new DeskNotice.WindowGone(window.AppName);

    public void SaveZoomBook()
    {
        try
        {
            ZoomFile.Save(ZoomBook);
        }
        catch (Exception ex)
        {
            Log.Error($"zoom.json 保存失败：{ex.Message}");
        }
    }

    public void SaveLeftBehind()
    {
        try
        {
            LeftBehindFile.Save(LeftBehind);
        }
        catch (Exception ex)
        {
            Log.Error($"left-behind.json 保存失败：{ex.Message}");
        }
    }
}
