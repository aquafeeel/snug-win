using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SnugWin.App.Controllers;
using SnugWin.Core.PhoneScreen;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace SnugWin.App.Views;

/// <summary>
/// Floating App Library panel docked next to the left-edge tab on a computer virtual screen
/// (1:1 Windows port of upstream Snug v2.9.0 ComputerLibrary &amp; ComputerLibraryView).
/// </summary>
public partial class ComputerLibraryWindow : Window
{
    public const double PanelWidthDip = 324.0;
    public const double PanelMaxHeightDip = 520.0;
    private const double EdgeMarginDip = 16.0;
    private const double TabGapDip = 8.0;

    public enum RowKind { Focus, Pull, Open }

    public sealed class LibraryRowVm
    {
        public RowKind Kind { get; init; }
        public WindowInfo? Window { get; init; }
        public AppInfo? App { get; init; }
        public AppInfo PinTargetApp { get; init; } = null!;
        public bool IsPinned { get; init; }
        public string PinMenuHeader => IsPinned
            ? $"取消置顶「{PinTargetApp.Name}」"
            : $"置顶「{PinTargetApp.Name}」";
        public ImageSource Icon { get; init; } = null!;
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public Visibility SubtitleVis => string.IsNullOrEmpty(Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        public string ActionLabel { get; init; } = string.Empty;
        public Brush ActionBrush { get; init; } = Brushes.Gray;
        public Brush RowBackground { get; init; } = Brushes.Transparent;
        public Visibility RestoreVis { get; init; } = Visibility.Collapsed;
        public bool Enabled { get; init; } = true;
    }

    public sealed record AllAppGridVm(AppInfo App, ImageSource Icon, double RunningDotOpacity, bool IsPinned)
    {
        public string Name => App.Name;
        public string PinMenuHeader => IsPinned
            ? $"取消置顶「{App.Name}」"
            : $"置顶「{App.Name}」";
    }

    private readonly AppController _controller;
    private readonly string _screenId;
    private readonly Action _onOpenChanged;
    private bool _isOpen;
    private bool _showAllTab;
    private bool _closeWhenDone;
    private bool _contextMenuOpen;
    private LibraryRowVm? _firstSearchHit;

    public bool IsLibraryOpen => _isOpen;

    public ComputerLibraryWindow(AppController controller, string screenId, Action onOpenChanged)
    {
        InitializeComponent();
        _controller = controller;
        _screenId = screenId;
        _onOpenChanged = onOpenChanged;
        UpdateTabButtons();
    }

    public void PositionNextToTab(RectD workAreaPhysical, RectD tabPhysical, double dpiScale)
    {
        double scale = Math.Max(1.0, dpiScale);
        double edge = EdgeMarginDip * scale;
        double gap = TabGapDip * scale;
        double physW = Math.Round(Math.Min(PanelWidthDip * scale, Math.Max(220 * scale, workAreaPhysical.Width - tabPhysical.Width - edge * 2)));
        double physH = Math.Round(Math.Min(PanelMaxHeightDip * scale, Math.Max(200 * scale, workAreaPhysical.Height - edge * 2)));
        double physX = Math.Round(tabPhysical.MaxX + gap);
        double centeredY = tabPhysical.MidY - physH / 2.0;
        double physY = Math.Round(Math.Clamp(centeredY, workAreaPhysical.Y + edge, Math.Max(workAreaPhysical.Y + edge, workAreaPhysical.MaxY - edge - physH)));
        WindowPlacementHelper.PlacePhysical(
            this,
            new RectD(physX, physY, physW, physH),
            topmost: true,
            noActivate: false,
            focusIfActivated: _isOpen);
    }

    public void ShowOverlay(RectD workAreaPhysical, RectD tabPhysical, double dpiScale)
    {
        _closeWhenDone = false;
        _isOpen = true;
        SearchBox.Text = string.Empty;
        ContentScroll.ScrollToTop();
        SyncState();
        PositionNextToTab(workAreaPhysical, tabPhysical, dpiScale);
        Activate();
        Dispatcher.BeginInvoke(() => SearchBox.Focus());
        _onOpenChanged();
    }

    public void DismissOverlay(string reason)
    {
        _closeWhenDone = false;
        _contextMenuOpen = false;
        if (!_isOpen) return;
        _isOpen = false;
        if (_controller.GetScreenState(_screenId).Notice is not null)
            _controller.DismissNotice(_screenId);
        Hide();
        _onOpenChanged();
    }

    public void SyncState()
    {
        var st = _controller.GetScreenState(_screenId);
        bool busy = st.Work is not null;

        if (_isOpen && _closeWhenDone && !busy)
        {
            _closeWhenDone = false;
            if (st.Notice is null)
            {
                DismissOverlay("done");
                return;
            }
            Activate();
        }

        if (!_isOpen) return;

        UpdateBanner(st);
        ScreenTitleText.Text = _controller.GetScreenConfig(_screenId)?.Name ?? "桌面屏";
        SwitchToTouchBtn.IsEnabled = !busy;
        ContentHost.IsEnabled = !busy;
        ContentHost.Opacity = busy ? 0.55 : 1.0;

        string query = SearchBox.Text.Trim();
        bool searching = !string.IsNullOrEmpty(query);
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        SegmentBar.IsEnabled = !searching;
        SegmentBar.Opacity = searching ? 0.5 : 1.0;

        if (!searching && _showAllTab)
        {
            GroupedPanel.Visibility = Visibility.Collapsed;
            AllAppsPanel.Visibility = Visibility.Visible;
            _firstSearchHit = null;
            PopulateAllApps();
        }
        else
        {
            AllAppsPanel.Visibility = Visibility.Collapsed;
            GroupedPanel.Visibility = Visibility.Visible;
            PopulateGroups(st, query, searching);
        }
    }

    private void PopulateGroups(PhoneDeskState st, string query, bool searching)
    {
        uint displayId = st.DisplayId ?? 0;
        var running = _controller.GetRunningAppsForDesktop(_screenId);
        var installed = _controller.InstalledApps;
        var spots = _controller.WindowSpots;
        var groups = ComputerList.Groups(displayId, query, running, installed, spots);

        AppInfo ResolveWindowApp(WindowInfo w) =>
            running.FirstOrDefault(r => r.Pid == w.Key.Pid)?.App
            ?? running.FirstOrDefault(r => !string.IsNullOrEmpty(w.AppId)
                && string.Equals(r.App.AppId, w.AppId, StringComparison.OrdinalIgnoreCase))?.App
            ?? new AppInfo(w.AppId ?? w.AppName, w.AppName, null);

        var accentBg = ResolveBrush("AccentSoftBg", Color.FromArgb(0x20, 0x25, 0x63, 0xEB));
        var accentFg = ResolveBrush("AccentSoftText", Color.FromRgb(0x1D, 0x4E, 0xD8));
        var secondaryFg = ResolveBrush("TextSecondary", Color.FromRgb(0x47, 0x55, 0x69));

        LibraryRowVm? first = null;

        var hereRows = new List<LibraryRowVm>(groups.Here.Count);
        foreach (var w in groups.Here)
        {
            bool quitting = st.Quitting.Contains(w.Key.Pid);
            bool closing = st.Closing.Contains(w.Key);
            bool enabled = !quitting && !closing;
            bool highlighted = searching && first is null && enabled;
            var app = ResolveWindowApp(w);
            bool pinned = _controller.IsPinned(app);
            spots.TryGetValue(w.Key, out var spot);
            bool fullScreen = ComputerList.LocationOf(w, spot, displayId) is ComputerLocation.Here { FullScreen: true };
            string? status = quitting ? "正在退出" : (closing ? "正在关闭" : null);
            var vm = new LibraryRowVm
            {
                Kind = RowKind.Focus,
                Window = w,
                PinTargetApp = app,
                IsPinned = pinned,
                Icon = _controller.Icons.GetIcon(w),
                Title = string.IsNullOrEmpty(w.Title) ? w.AppName : w.Title,
                Subtitle = ComputerList.WindowSubtitle(w.AppName, pinned, fullScreen ? "全屏" : null, status),
                ActionLabel = "切换",
                ActionBrush = highlighted ? accentFg : secondaryFg,
                RowBackground = highlighted ? accentBg : Brushes.Transparent,
                RestoreVis = st.Brought.Contains(w.Key) ? Visibility.Visible : Visibility.Collapsed,
                Enabled = enabled
            };
            if (highlighted) first = vm;
            hereRows.Add(vm);
        }

        var elsewhereRows = new List<LibraryRowVm>(groups.Elsewhere.Count);
        foreach (var w in groups.Elsewhere)
        {
            bool quitting = st.Quitting.Contains(w.Key.Pid);
            bool closing = st.Closing.Contains(w.Key);
            bool enabled = !quitting && !closing;
            bool highlighted = searching && first is null && enabled;
            var app = ResolveWindowApp(w);
            bool pinned = _controller.IsPinned(app);
            spots.TryGetValue(w.Key, out var spot);
            var loc = ComputerList.LocationOf(w, spot, displayId);
            string locLabel = loc switch
            {
                ComputerLocation.Minimized => "已最小化",
                ComputerLocation.Shown s => _controller.GetDisplayLabel(s.DisplayId),
                _ => "其他位置"
            };
            string? status = quitting ? "正在退出" : (closing ? "正在关闭" : null);

            var vm = new LibraryRowVm
            {
                Kind = RowKind.Pull,
                Window = w,
                PinTargetApp = app,
                IsPinned = pinned,
                Icon = _controller.Icons.GetIcon(w),
                Title = string.IsNullOrEmpty(w.Title) ? w.AppName : w.Title,
                Subtitle = ComputerList.WindowSubtitle(w.AppName, pinned, locLabel, status),
                ActionLabel = "移到此屏幕",
                ActionBrush = highlighted ? accentFg : secondaryFg,
                RowBackground = highlighted ? accentBg : Brushes.Transparent,
                Enabled = enabled
            };
            if (highlighted) first = vm;
            elsewhereRows.Add(vm);
        }

        var windowlessRows = new List<LibraryRowVm>(groups.Windowless.Count);
        foreach (var app in groups.Windowless)
        {
            bool quitting = running.Any(r =>
                string.Equals(r.App.AppId, app.AppId, StringComparison.OrdinalIgnoreCase) && st.Quitting.Contains(r.Pid));
            bool enabled = !quitting;
            bool highlighted = searching && first is null && enabled;
            bool pinned = _controller.IsPinned(app);
            var vm = new LibraryRowVm
            {
                Kind = RowKind.Open,
                App = app,
                PinTargetApp = app,
                IsPinned = pinned,
                Icon = _controller.Icons.GetIcon(app),
                Title = app.Name,
                Subtitle = ComputerList.AppSubtitle(pinned, quitting),
                ActionLabel = "打开",
                ActionBrush = highlighted ? accentFg : secondaryFg,
                RowBackground = highlighted ? accentBg : Brushes.Transparent,
                Enabled = enabled
            };
            if (highlighted) first = vm;
            windowlessRows.Add(vm);
        }

        var unopenedRows = new List<LibraryRowVm>(groups.Unopened.Count);
        foreach (var app in groups.Unopened)
        {
            bool highlighted = searching && first is null;
            bool pinned = _controller.IsPinned(app);
            var vm = new LibraryRowVm
            {
                Kind = RowKind.Open,
                App = app,
                PinTargetApp = app,
                IsPinned = pinned,
                Icon = _controller.Icons.GetIcon(app),
                Title = app.Name,
                Subtitle = ComputerList.AppSubtitle(pinned, quitting: false),
                ActionLabel = "打开",
                ActionBrush = highlighted ? accentFg : secondaryFg,
                RowBackground = highlighted ? accentBg : Brushes.Transparent
            };
            if (highlighted) first = vm;
            unopenedRows.Add(vm);
        }

        _firstSearchHit = first;

        HereList.ItemsSource = hereRows;
        HereSection.Visibility = hereRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        ElsewhereList.ItemsSource = elsewhereRows;
        ElsewhereSection.Visibility = elsewhereRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        WindowlessList.ItemsSource = windowlessRows;
        WindowlessSection.Visibility = windowlessRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        UnopenedList.ItemsSource = unopenedRows;
        UnopenedSection.Visibility = unopenedRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyStateText.Visibility = groups.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = searching ? "没有匹配的应用或窗口" : (_controller.CatalogLoaded ? "没有正在运行的 App" : "正在读取…");
    }

    private void PopulateAllApps()
    {
        var runningIds = new HashSet<string>(
            _controller.RunningApps.Select(r => r.App.AppId),
            StringComparer.OrdinalIgnoreCase);

        var split = AppList.SplitPinned(_controller.InstalledApps, _controller.PinnedApps);
        AllAppGridVm ToTile(AppInfo a, bool pinned) =>
            new(a, _controller.Icons.GetIcon(a), runningIds.Contains(a.AppId) ? 1.0 : 0.0, pinned);

        if (split.Pinned.Count == 0)
        {
            AllPinnedSection.Visibility = Visibility.Collapsed;
            AllPinnedAppsGrid.ItemsSource = null;
            AllOthersHeader.Visibility = Visibility.Collapsed;
            AllOthersSection.Visibility = Visibility.Visible;
            AllAppsGrid.ItemsSource = split.Others.Select(a => ToTile(a, pinned: false)).ToList();
        }
        else
        {
            AllPinnedSection.Visibility = Visibility.Visible;
            AllPinnedAppsGrid.ItemsSource = split.Pinned.Select(a => ToTile(a, pinned: true)).ToList();
            bool hasOthers = split.Others.Count > 0;
            AllOthersSection.Visibility = hasOthers ? Visibility.Visible : Visibility.Collapsed;
            AllOthersHeader.Visibility = hasOthers ? Visibility.Visible : Visibility.Collapsed;
            AllAppsGrid.ItemsSource = hasOthers
                ? split.Others.Select(a => ToTile(a, pinned: false)).ToList()
                : null;
        }
    }

    private void UpdateBanner(PhoneDeskState st)
    {
        if (st.Work is { } work)
        {
            BannerCard.Visibility = Visibility.Visible;
            BannerCloseBtn.Visibility = Visibility.Collapsed;
            BannerTitle.Text = work.Kind switch
            {
                DeskWorkKind.Opening => $"正在打开 {work.Label}…",
                DeskWorkKind.Placing => $"正在移动 {work.Label}…",
                DeskWorkKind.PuttingBack => "正在还原…",
                DeskWorkKind.Reshaping => "正在调整屏幕比例…",
                DeskWorkKind.Switching => $"正在切换到{(work.SwitchingTo ?? ScreenBehavior.Touch).ModeTitle()}…",
                DeskWorkKind.Dismissing => "正在退出此屏幕…",
                _ => "请稍候…"
            };
            BannerDetail.Text = string.Empty;
            BannerDetail.Visibility = Visibility.Collapsed;
            return;
        }

        if (st.Notice is { } notice)
        {
            BannerCard.Visibility = Visibility.Visible;
            BannerCloseBtn.Visibility = Visibility.Visible;
            (string head, string detail) = notice switch
            {
                DeskNotice.WindowGone g => ($"{g.App} 窗口已关闭", "请另选一个窗口"),
                DeskNotice.WindowUnresponsive u => ($"{u.App} 无响应", "可能正忙，请稍后再试"),
                DeskNotice.RecordUnwritable => ("无法保存原位置", "为确保能放回原处，窗口未移动"),
                DeskNotice.ScreenNotReady => ("屏幕未就绪", "屏幕正在调整，请稍后再试"),
                DeskNotice.OpenFailed o => ($"无法打开 {o.App}", "请稍后再试"),
                DeskNotice.NoWindow n => ($"未找到 {n.App} 的窗口", "App 已打开，但没有可显示的窗口"),
                _ => ("提示", string.Empty)
            };
            BannerTitle.Text = head;
            BannerDetail.Text = detail;
            BannerDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        BannerCard.Visibility = Visibility.Collapsed;
    }

    private void ExecuteRow(LibraryRowVm vm)
    {
        if (!vm.Enabled) return;
        switch (vm.Kind)
        {
            case RowKind.Focus when vm.Window is { } fw:
                _controller.FocusComputerWindow(_screenId, fw);
                DismissOverlay("focus");
                break;
            case RowKind.Pull when vm.Window is { } pw:
                _controller.PullComputerWindow(_screenId, pw);
                SettleAfterAction();
                break;
            case RowKind.Open when vm.App is { } app:
                _controller.OpenComputerApp(_screenId, app);
                SettleAfterAction();
                break;
        }
    }

    private void SettleAfterAction()
    {
        var st = _controller.GetScreenState(_screenId);
        if (st.Work is not null)
            _closeWhenDone = true;
        else if (st.Notice is null)
            DismissOverlay("settled");
    }

    private void OnRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: LibraryRowVm vm })
            ExecuteRow(vm);
    }

    private void OnRestoreRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: LibraryRowVm { Window: { } w } })
            _controller.PutBackComputerWindow(_screenId, w.Key);
    }

    private void OnAllAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: AppInfo app }) return;
        var st = _controller.GetScreenState(_screenId);
        uint displayId = st.DisplayId ?? 0;
        switch (ComputerList.ActionFor(app, displayId, _controller.RunningApps, _controller.WindowSpots))
        {
            case ComputerAppAction.Focus f:
                _controller.FocusComputerWindow(_screenId, f.Window);
                DismissOverlay("focus-app");
                break;
            case ComputerAppAction.Pull p:
                _controller.PullComputerWindow(_screenId, p.Window);
                SettleAfterAction();
                break;
            case ComputerAppAction.Open o:
                _controller.OpenComputerApp(_screenId, o.App);
                SettleAfterAction();
                break;
        }
    }

    private void OnSelectRunningTab(object sender, RoutedEventArgs e)
    {
        _showAllTab = false;
        UpdateTabButtons();
        SyncState();
    }

    private void OnSelectAllTab(object sender, RoutedEventArgs e)
    {
        _showAllTab = true;
        UpdateTabButtons();
        SyncState();
    }

    private void UpdateTabButtons()
    {
        RunningTabBtn.SetResourceReference(
            System.Windows.Controls.Control.BackgroundProperty,
            !_showAllTab ? "PhoneSegmentBg" : "TransparentBrushFallback");
        AllTabBtn.SetResourceReference(
            System.Windows.Controls.Control.BackgroundProperty,
            _showAllTab ? "PhoneSegmentBg" : "TransparentBrushFallback");
        if (_showAllTab) RunningTabBtn.Background = Brushes.Transparent;
        else AllTabBtn.Background = Brushes.Transparent;

        RunningTabBtn.SetResourceReference(
            System.Windows.Controls.Control.ForegroundProperty,
            !_showAllTab ? "TextPrimary" : "TextSecondary");
        AllTabBtn.SetResourceReference(
            System.Windows.Controls.Control.ForegroundProperty,
            _showAllTab ? "TextPrimary" : "TextSecondary");
    }

    private void OnPinContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        _contextMenuOpen = true;
    }

    private void OnPinMenuOpened(object sender, RoutedEventArgs e)
    {
        _contextMenuOpen = true;
    }

    private void OnPinMenuClosed(object sender, RoutedEventArgs e)
    {
        _contextMenuOpen = false;
    }

    private void OnPinMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem { Tag: AppInfo app })
            _controller.SetPinned(app, !_controller.IsPinned(app));
    }

    private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => SyncState();
    private void OnClearSearch(object sender, RoutedEventArgs e) => SearchBox.Text = string.Empty;
    private void OnDismissBanner(object sender, RoutedEventArgs e) => _controller.DismissNotice(_screenId);
    private void OnSwitchToTouchMode(object sender, RoutedEventArgs e) =>
        _controller.SetScreenBehavior(_screenId, ScreenBehavior.Touch);

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
                SearchBox.Text = string.Empty;
            else
                DismissOverlay("Esc");
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(SearchBox.Text) && _firstSearchHit is { } hit)
        {
            var st = _controller.GetScreenState(_screenId);
            if (st.Work is null)
                ExecuteRow(hit);
            e.Handled = true;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isOpen || _closeWhenDone || _contextMenuOpen) return;
        if (_controller.GetScreenState(_screenId).Work is not null)
            _closeWhenDone = true;
        else
            DismissOverlay("deactivated");
    }

    private static Brush ResolveBrush(string key, Color fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is Brush b)
            return b;
        var created = new SolidColorBrush(fallback);
        created.Freeze();
        return created;
    }
}
