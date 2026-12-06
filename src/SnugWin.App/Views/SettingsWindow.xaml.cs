using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using SnugWin.App.Controllers;
using SnugWin.Core.Config;
using SnugWin.Core.PhoneScreen;
using SnugWin.Core.Remote;
using SnugWin.Core.Support;
using SnugWin.Windows.Support;

namespace SnugWin.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppController _controller;
    private readonly Action _uiChangedHandler;
    private readonly Action<UpdateCheckResult?> _updateHandler;
    private readonly Action<string> _logHandler;
    private readonly Action<bool> _themeHandler;
    private bool _suppressEvents;
    private bool _isUpdating;
    private bool _isRestartingRemote;

    public SettingsWindow(AppController controller, int initialTab = 0)
    {
        InitializeComponent();
        _controller = controller;
        WindowPlacementHelper.ApplyMicaBackdrop(this, _controller.IsEffectiveDarkTheme);
        _uiChangedHandler = () => Dispatcher.BeginInvoke(Refresh);
        _updateHandler = upd => Dispatcher.BeginInvoke(() => RefreshUpdateUi(upd));
        _logHandler = line => Dispatcher.BeginInvoke(() =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
        _themeHandler = isDark => Dispatcher.BeginInvoke(() =>
        {
            WindowPlacementHelper.ApplyMicaBackdrop(this, isDark);
            Refresh();
        });

        _controller.UiStateChanged += _uiChangedHandler;
        _controller.UpdateStatusChanged += _updateHandler;
        _controller.LogAppended += _logHandler;
        _controller.ThemeChanged += _themeHandler;
        Activated += (_, _) => _controller.RefreshRemoteInstalls();
        Closed += (_, _) =>
        {
            _controller.UiStateChanged -= _uiChangedHandler;
            _controller.UpdateStatusChanged -= _updateHandler;
            _controller.LogAppended -= _logHandler;
            _controller.ThemeChanged -= _themeHandler;
        };

        LogBox.Text = string.Join(Environment.NewLine, _controller.GetRecentLogs()) + Environment.NewLine;
        LogBox.ScrollToEnd();
        ManyScreensHelpLink.SetContent(ReadyNotice.ManyScreens);
        ReadyHelpLink.SetContent(ReadyNotice.Why(_controller.RegisteredRemotes));
        ZoomGroupNoteText.Text = $"字号调整仅支持{ZoomBook.AppKinds}；手机上默认放大";
        _controller.RefreshRemoteInstalls();
        Refresh();
        SelectTab(initialTab);
    }

    public sealed record ScreenRowItem(
        string Id,
        string Name,
        string KindOrientationBadge,
        string DeviceSummary,
        string StatusLabel,
        bool Enabled,
        bool IsTouchMode,
        bool IsDesktopMode,
        string BehaviorSummary,
        HelpPopoverContent ModeHelpContent,
        string MainActionLabel,
        string OtherOrientationLabel,
        Visibility OtherOrientationVisibility,
        Visibility FitRemoteVisibility,
        IReadOnlyList<RemoteIdentity> FitRemoteOptions,
        string SelectedFitRemote,
        Visibility ResolutionVisibility,
        Visibility MainBadgeVisibility,
        Visibility ReadyBadgeVisibility,
        Visibility PreviewVisibility,
        Visibility DeleteVisibility);

    public void SelectTab(int index)
    {
        PageHome.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageGestures.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageDiagnostics.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageScreens.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;

        bool isHome = index == 0;
        HeaderBrandGroup.Visibility = isHome ? Visibility.Visible : Visibility.Collapsed;
        HeaderSubpageGroup.Visibility = isHome ? Visibility.Collapsed : Visibility.Visible;
        SubpageTitleText.Text = index switch
        {
            1 => "手势与交互细项",
            2 => "驱动状态与实时日志",
            3 => "关于与版本更新",
            4 => "多屏与设备管理",
            _ => string.Empty
        };
    }

    private void OnBackHome(object sender, RoutedEventArgs e) => SelectTab(0);
    private void OnOpenGesturesTab(object sender, RoutedEventArgs e) => SelectTab(1);
    private void OnOpenDiagnosticsTab(object sender, RoutedEventArgs e) => SelectTab(2);
    private void OnOpenAboutTab(object sender, RoutedEventArgs e) => SelectTab(3);
    private void OnOpenScreensTab(object sender, RoutedEventArgs e) => SelectTab(4);
    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnCloseToTrayClick(object sender, RoutedEventArgs e) => Close();

    private void Refresh()
    {
        _suppressEvents = true;
        try
        {
            VersionBadgeText.Text = $"v{_controller.CurrentVersion}";
            string pkgLabel = _controller.PackageKind == ReleasePackageKind.SelfContained ? "自包含版" : "框架依赖版";
            AboutVersionText.Text = $"当前版本：v{_controller.CurrentVersion}（{pkgLabel}）";

            StatusText.Text = _controller.GetStatusSummary();
            bool hasRemoteWarning = _controller.ScreensUnseenBy is not null;
            StatusIndicatorDot.Fill = hasRemoteWarning
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B))
                : (_controller.IsPhoneScreenReady
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xD3, 0x99))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x60, 0xA5, 0xFA)));

            bool pipeOk = _controller.IsDriverPipeAvailable;
            DiagPipeText.Text = pipeOk
                ? @"已连接命名管道 \\.\pipe\virtualdisplaydriver"
                : @"未检测到命名管道 \\.\pipe\virtualdisplaydriver";

            DiagAlertDot.Visibility = pipeOk ? Visibility.Collapsed : Visibility.Visible;

            if (!pipeOk)
            {
                DriverWarningText.Text = _controller.BundledDriverInstallerScript is not null
                    ? "已内置 virtual-display-rs 0.3.1，点击右侧一键校验安装"
                    : "请安装或重启 virtual-display-rs 0.3.1 虚拟显示器驱动";
                if (InstallDriverBtn.IsEnabled)
                    InstallDriverBtn.Content = _controller.BundledDriverInstallerScript is not null ? "一键安装" : "下载驱动";
                DriverWarningBanner.Visibility = Visibility.Visible;
                StatusHeroCard.Visibility = Visibility.Collapsed;
            }
            else
            {
                DriverWarningBanner.Visibility = Visibility.Collapsed;
                StatusHeroCard.Visibility = Visibility.Visible;
            }

            ElevationText.Text = _controller.IsElevated ? "管理员权限运行中" : "普通用户权限";
            bool showRestartRemote = !_controller.IsInReconnectGrace && _controller.CanRestartUnseenRemote;
            HeroEndNowBtn.Visibility = _controller.IsInReconnectGrace ? Visibility.Visible : Visibility.Collapsed;
            HeroRestartRemoteBtn.Visibility = showRestartRemote ? Visibility.Visible : Visibility.Collapsed;
            if (!_isRestartingRemote)
            {
                HeroRestartRemoteBtn.IsEnabled = true;
                HeroRestartRemoteBtn.Content = "一键重启远控";
            }
            ElevateBtn.Visibility = _controller.IsElevated ? Visibility.Collapsed : Visibility.Visible;
            HeroReentryBtn.Visibility = _controller.CanReenterPhoneScreen ? Visibility.Visible : Visibility.Collapsed;
            HeroReadyBadge.Visibility = !showRestartRemote && !_controller.CanReenterPhoneScreen && _controller.IsElevated
                ? Visibility.Visible
                : Visibility.Collapsed;

            var cfg = _controller.Config;
            PhoneScreenCheck.IsChecked = cfg.PhoneScreen;
            AutoStartCheck.IsChecked = _controller.IsAutoStartEnabled;
            GesturesCheck.IsChecked = cfg.Gestures;
            GestureScrollCheck.IsChecked = cfg.GestureScroll;
            GestureRightClickCheck.IsChecked = cfg.GestureLongPressRightClick;
            CopyAfterSelectionCheck.IsChecked = cfg.CopyAfterSelection;
            InjectedOnlyCheck.IsChecked = cfg.GesturesInjectedOnly;
            GestureScrollCheck.IsEnabled = cfg.Gestures;
            GestureRightClickCheck.IsEnabled = cfg.Gestures;
            CopyAfterSelectionCheck.IsEnabled = cfg.Gestures;
            InjectedOnlyCheck.IsEnabled = cfg.Gestures;
            ScreenshotCheck.IsChecked = cfg.Screenshot;
            ManualPhoneCheck.IsChecked = _controller.ManualOverride;
            AutoCheckUpdatesCheck.IsChecked = cfg.AutoCheckUpdates;

            var primaryCfg = _controller.GetScreenConfig(_controller.PrimaryTouchScreenId)
                ?? new ScreenConfig { Device = cfg.Phone };
            var primaryDevice = primaryCfg.Device;
            PhoneModelText.Text = primaryDevice.Model ?? "自定义比例";
            var fit = _controller.FitOf(primaryCfg);
            var (pxW, pxH) = fit.PixelSize(fit.BaseWidth);
            var primaryRes = _controller.ResolutionOf(primaryCfg);
            PhoneSpecText.Text = _controller.UsesDefaultResolution(primaryCfg)
                ? $"{pxW} × {pxH} · {fit.TargetDpiPercent(fit.BaseWidth)}%"
                : $"{pxW} × {pxH} · {_controller.ResolutionLabel(primaryCfg)}";
            bool canAdjustPrimaryRes = primaryRes is not null;
            HomeResolutionBtn.Visibility = canAdjustPrimaryRes ? Visibility.Visible : Visibility.Collapsed;
            HomeResBtnCol.Width = canAdjustPrimaryRes ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            HomeResGapCol.Width = canAdjustPrimaryRes ? new GridLength(6) : new GridLength(0);
            double ratio = (double)pxW / Math.Max(1, pxH);
            if (ratio >= 1.0)
            {
                PhoneFrameOutline.Width = 28;
                PhoneFrameOutline.Height = Math.Clamp(Math.Round(28 / ratio), 14, 28);
            }
            else
            {
                PhoneFrameOutline.Height = 34;
                PhoneFrameOutline.Width = Math.Clamp(Math.Round(34 * ratio), 14, 28);
            }

            var screens = _controller.ConfiguredScreens;
            int enabledCount = 0;
            foreach (var s in screens) if (s.Enabled) enabledCount++;
            ScreensSummaryBadge.Text = screens.Count > 1
                ? $"多屏 {enabledCount}/{screens.Count} ›"
                : $"多屏 {screens.Count}/{ScreenConfig.Limit} ›";

            RefreshScreensPage(screens);

            ZoomValueText.Text = cfg.ZoomSteps == 0 ? "0" : $"+{cfg.ZoomSteps}";
            ZoomMinusBtn.IsEnabled = cfg.ZoomSteps > AppConfig.MinZoomSteps;
            ZoomPlusBtn.IsEnabled = cfg.ZoomSteps < AppConfig.MaxZoomSteps;

            PhoneZoomValueText.Text = cfg.ZoomSteps == 0 ? "0" : $"+{cfg.ZoomSteps}";
            PhoneZoomMinusBtn.IsEnabled = cfg.ZoomSteps > AppConfig.MinZoomSteps;
            PhoneZoomPlusBtn.IsEnabled = cfg.ZoomSteps < AppConfig.MaxZoomSteps;

            TabletZoomValueText.Text = cfg.TabletZoomSteps == 0 ? "0" : $"+{cfg.TabletZoomSteps}";
            TabletZoomMinusBtn.IsEnabled = cfg.TabletZoomSteps > AppConfig.MinZoomSteps;
            TabletZoomPlusBtn.IsEnabled = cfg.TabletZoomSteps < AppConfig.MaxZoomSteps;

            ThemeLightBtn.IsChecked = cfg.Theme == AppThemeMode.Light;
            ThemeDarkBtn.IsChecked = cfg.Theme == AppThemeMode.Dark;
            ThemeAutoBtn.IsChecked = cfg.Theme == AppThemeMode.Auto;

            RefreshUpdateUi(_controller.LatestUpdate);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RefreshUpdateUi(UpdateCheckResult? upd)
    {
        if (_isUpdating) return;
        if (upd is null)
        {
            UpdateDot.Visibility = Visibility.Collapsed;
            InstallUpdateBtn.Visibility = Visibility.Collapsed;
            return;
        }

        if (upd.HasUpdate)
        {
            UpdateDot.Visibility = Visibility.Visible;
            UpdateStateText.Text = $"发现新版本 v{upd.LatestVersion}（点击可直接下载、校验 SHA-256 并重启升级）";
            InstallUpdateBtn.Visibility = string.IsNullOrWhiteSpace(upd.PackageDownloadUrl)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        else
        {
            UpdateDot.Visibility = Visibility.Collapsed;
            UpdateStateText.Text = $"已是最新版本（v{upd.CurrentVersion}）";
            InstallUpdateBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPhoneScreenChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetPhoneScreenEnabled(PhoneScreenCheck.IsChecked == true);
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool target = AutoStartCheck.IsChecked == true;
        try
        {
            _controller.SetAutoStartEnabled(target);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"设置开机自启动失败：{ex.Message}", "SnugWin", MessageBoxButton.OK, MessageBoxImage.Warning);
            Refresh();
        }
    }

    private void OnGesturesChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetGesturesEnabled(GesturesCheck.IsChecked == true);
    }

    private void OnGestureScrollChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetGestureScrollEnabled(GestureScrollCheck.IsChecked == true);
    }

    private void OnGestureRightClickChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetGestureLongPressRightClickEnabled(GestureRightClickCheck.IsChecked == true);
    }

    private void OnCopyAfterSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetCopyAfterSelectionEnabled(CopyAfterSelectionCheck.IsChecked == true);
    }

    private void OnInjectedOnlyChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetGesturesInjectedOnlyEnabled(InjectedOnlyCheck.IsChecked == true);
    }

    private void OnScreenshotChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetScreenshotEnabled(ScreenshotCheck.IsChecked == true);
    }

    private void OnManualChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetManualOverride(ManualPhoneCheck.IsChecked == true);
    }

    private void OnAutoCheckUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetAutoCheckUpdatesEnabled(AutoCheckUpdatesCheck.IsChecked == true);
    }

    private void OnZoomMinus(object sender, RoutedEventArgs e) =>
        _controller.SetDefaultZoomSteps(_controller.Config.ZoomSteps - 1, ZoomGroup.Phone);

    private void OnZoomPlus(object sender, RoutedEventArgs e) =>
        _controller.SetDefaultZoomSteps(_controller.Config.ZoomSteps + 1, ZoomGroup.Phone);

    private void OnPhoneZoomMinus(object sender, RoutedEventArgs e) =>
        _controller.SetDefaultZoomSteps(_controller.Config.ZoomSteps - 1, ZoomGroup.Phone);

    private void OnPhoneZoomPlus(object sender, RoutedEventArgs e) =>
        _controller.SetDefaultZoomSteps(_controller.Config.ZoomSteps + 1, ZoomGroup.Phone);

    private void OnTabletZoomMinus(object sender, RoutedEventArgs e) =>
        _controller.SetDefaultZoomSteps(_controller.Config.TabletZoomSteps - 1, ZoomGroup.Tablet);

    private void OnTabletZoomPlus(object sender, RoutedEventArgs e) =>
        _controller.SetDefaultZoomSteps(_controller.Config.TabletZoomSteps + 1, ZoomGroup.Tablet);

    private void OnSetScreenTouchModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id })
            _controller.SetScreenBehavior(id, ScreenBehavior.Touch);
    }

    private void OnSetScreenDesktopModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id })
            _controller.SetScreenBehavior(id, ScreenBehavior.Desktop);
    }

    private void OnScreenFitRemoteChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is not System.Windows.Controls.ComboBox { Tag: string screenId, SelectedValue: string logName } cb)
            return;
        if (!cb.IsDropDownOpen && e.RemovedItems.Count == 0)
            return;
        _controller.SetScreenFitRemote(screenId, logName);
    }

    private void OnThemeModeChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender == ThemeLightBtn) _controller.SetThemeMode(AppThemeMode.Light);
        else if (sender == ThemeDarkBtn) _controller.SetThemeMode(AppThemeMode.Dark);
        else if (sender == ThemeAutoBtn) _controller.SetThemeMode(AppThemeMode.Auto);
    }

    private void OnReenterClick(object sender, RoutedEventArgs e) => _controller.ReenterScreen();
    private void OnOpenPreview(object sender, RoutedEventArgs e) => _controller.OpenScreenPreview(_controller.PrimaryTouchScreenId);

    private void OnOpenPrimaryResolution(object sender, RoutedEventArgs e) =>
        new ResolutionWindow(_controller, _controller.PrimaryTouchScreenId) { Owner = this }.ShowDialog();

    private void OnOpenModels(object sender, RoutedEventArgs e) =>
        new PhoneModelWindow(_controller, _controller.PrimaryTouchScreenId) { Owner = this }.ShowDialog();

    private void RefreshScreensPage(IReadOnlyList<ScreenConfig> screens)
    {
        var fitOptions = _controller.FitRemotes.All;
        var rows = new List<ScreenRowItem>(screens.Count);
        foreach (var s in screens)
        {
            var state = _controller.GetScreenState(s.Id);
            string kindLabel = s.Device.Kind.DisplayName();
            string orientLabel = s.Orientation.DisplayName();
            var fit = _controller.FitOf(s);
            var res = _controller.ResolutionOf(s);
            var (pxW, pxH) = fit.PixelSize(fit.BaseWidth);
            string resSuffix = res is not null && !_controller.UsesDefaultResolution(s)
                ? $" · 分辨率 {_controller.ResolutionLabel(s)}"
                : string.Empty;
            string summary = $"{s.Device.Model ?? (s.Device.Kind.IsTouch() ? "自定义比例" : "自定义")} · {pxW} × {pxH}{resSuffix}";
            string status = state.ScreenPhase switch
            {
                PhoneScreenPhase.Ready => "已连接",
                PhoneScreenPhase.Preparing => "创建中",
                PhoneScreenPhase.Failed => "异常",
                _ => s.Enabled ? "待命" : "已停用"
            };
            var behavior = s.EffectiveBehavior;
            bool isMain = string.Equals(_controller.MainScreenId, s.Id, StringComparison.OrdinalIgnoreCase);
            var (otherLabel, otherVisibility) = FormatOtherOrientationAction(_controller.Config.OtherOrientation(s));
            rows.Add(new ScreenRowItem(
                Id: s.Id,
                Name: s.Name,
                KindOrientationBadge: $"{kindLabel} · {orientLabel}",
                DeviceSummary: summary,
                StatusLabel: status,
                Enabled: s.Enabled,
                IsTouchMode: behavior == ScreenBehavior.Touch,
                IsDesktopMode: behavior == ScreenBehavior.Desktop,
                BehaviorSummary: behavior.Summary(),
                ModeHelpContent: ReadyNotice.Modes,
                MainActionLabel: isMain ? "取消常驻" : "设为常驻",
                OtherOrientationLabel: otherLabel,
                OtherOrientationVisibility: otherVisibility,
                FitRemoteVisibility: ScreenPlan.AdaptsToRemote(s) ? Visibility.Visible : Visibility.Collapsed,
                FitRemoteOptions: fitOptions,
                SelectedFitRemote: _controller.FitRemoteOf(s).LogName,
                ResolutionVisibility: res is not null ? Visibility.Visible : Visibility.Collapsed,
                MainBadgeVisibility: isMain ? Visibility.Visible : Visibility.Collapsed,
                ReadyBadgeVisibility: state.ScreenPhase == PhoneScreenPhase.Ready ? Visibility.Visible : Visibility.Collapsed,
                PreviewVisibility: behavior == ScreenBehavior.Touch ? Visibility.Visible : Visibility.Collapsed,
                DeleteVisibility: screens.Count > 1 ? Visibility.Visible : Visibility.Collapsed));
        }

        ScreensList.ItemsSource = rows;
        var perConnection = _controller.PerConnectionRemotes;
        bool showReadyToggle = perConnection.Count > 0 || _controller.KeepScreensReady;
        bool showAutoRestart = _controller.IsLegacyCrossDeskDetected;
        KeepScreensReadyRow.Visibility = showReadyToggle ? Visibility.Visible : Visibility.Collapsed;
        AutoRestartRemoteRow.Visibility = showAutoRestart ? Visibility.Visible : Visibility.Collapsed;

        bool hasRowBeforeAutoRestart = showReadyToggle;
        AutoRestartRemoteRow.BorderThickness = hasRowBeforeAutoRestart ? new Thickness(0, 1, 0, 0) : new Thickness(0);
        AutoRestartRemoteRow.Margin = hasRowBeforeAutoRestart ? new Thickness(0, 9, 0, 0) : new Thickness(0);
        AutoRestartRemoteRow.Padding = hasRowBeforeAutoRestart ? new Thickness(0, 9, 0, 0) : new Thickness(0);

        bool hasRowBeforeAutoMatch = showReadyToggle || showAutoRestart;
        AutoMatchModelRow.BorderThickness = hasRowBeforeAutoMatch ? new Thickness(0, 1, 0, 0) : new Thickness(0);
        AutoMatchModelRow.Margin = hasRowBeforeAutoMatch ? new Thickness(0, 9, 0, 0) : new Thickness(0);
        AutoMatchModelRow.Padding = hasRowBeforeAutoMatch ? new Thickness(0, 9, 0, 0) : new Thickness(0);

        KeepScreensReadyCheck.IsChecked = _controller.KeepScreensReady;
        AutoRestartRemoteCheck.IsChecked = _controller.Config.AutoRestartUnseenRemote;
        AutoMatchModelCheck.IsChecked = _controller.Config.AutoMatchControllerModel;
        KeepScreensReadyDetailText.Text = ReadyNotice.Detail(_controller.RegisteredRemotes);

        AddScreenLimitHint.Text = $"{screens.Count} / {ScreenConfig.Limit}";
        bool canAdd = screens.Count < ScreenConfig.Limit;
        AddScreenFormPanel.Visibility = canAdd ? Visibility.Visible : Visibility.Collapsed;
        AddScreenFullText.Visibility = canAdd ? Visibility.Collapsed : Visibility.Visible;
        UpdateAddOrientationAvailability();
    }

    private void OnKeepScreensReadyClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool currentlyOn = _controller.KeepScreensReady;
        if (!currentlyOn)
        {
            _suppressEvents = true;
            KeepScreensReadyCheck.IsChecked = false;
            _suppressEvents = false;

            string msg = ReadyNotice.Confirm(_controller.PerConnectionRemotes);
            var ans = System.Windows.MessageBox.Show(
                msg,
                "提前准备虚拟屏？",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans == MessageBoxResult.Yes)
                _controller.SetKeepScreensReady(true);
        }
        else
        {
            _controller.SetKeepScreensReady(false);
        }
    }

    private void OnAutoRestartRemoteChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetAutoRestartUnseenRemote(AutoRestartRemoteCheck.IsChecked == true);
    }

    private void OnAutoMatchModelChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) _controller.SetAutoMatchControllerModel(AutoMatchModelCheck.IsChecked == true);
    }

    private DeviceKind SelectedAddKind()
    {
        if (AddTabletKindBtn.IsChecked == true) return DeviceKind.Tablet;
        if (AddComputerKindBtn.IsChecked == true) return DeviceKind.Computer;
        return DeviceKind.Phone;
    }

    private void UpdateAddOrientationAvailability()
    {
        var kind = SelectedAddKind();
        if (kind == DeviceKind.Computer)
        {
            AddLandscapeBtn.IsChecked = true;
            AddPortraitBtn.IsEnabled = false;
        }
        else
        {
            AddPortraitBtn.IsEnabled = true;
        }
    }

    private void OnAddKindChanged(object sender, RoutedEventArgs e) => UpdateAddOrientationAvailability();

    private void OnScreenEnabledClick(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is System.Windows.Controls.CheckBox { Tag: string id } cb)
            _controller.SetScreenEnabled(id, cb.IsChecked == true);
    }

    private void OnPreviewScreenClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id })
            _controller.OpenScreenPreview(id);
    }

    private void OnAdjustScreenResolutionClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id })
            new ResolutionWindow(_controller, id) { Owner = this }.ShowDialog();
    }

    private void OnSwapScreenModelClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id })
            new PhoneModelWindow(_controller, id) { Owner = this }.ShowDialog();
    }

    private void OnRenameScreenClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string id }) return;
        var current = _controller.GetScreenConfig(id);
        if (current is null) return;

        var dialog = new Window
        {
            Title = "重命名虚拟屏",
            Owner = this,
            Width = 340,
            Height = 158,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        dialog.SetResourceReference(BackgroundProperty, "BgCanvas");
        WindowPlacementHelper.ApplyWindowChromeTheme(dialog, _controller.IsEffectiveDarkTheme);

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        var label = new System.Windows.Controls.TextBlock
        {
            Text = "屏幕名字（名字下次远程连接时生效）：",
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 8)
        };
        label.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextSecondary");
        System.Windows.Controls.Grid.SetRow(label, 0);

        var input = new System.Windows.Controls.TextBox
        {
            Text = current.Name,
            FontSize = 13,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 12)
        };
        input.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "BgCardElevated");
        input.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimary");
        input.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "BorderControl");
        System.Windows.Controls.Grid.SetRow(input, 1);

        var btnRow = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var cancelBtn = new System.Windows.Controls.Button { Content = "取消", Width = 68, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancelBtn.SetResourceReference(StyleProperty, "SecondaryButton");
        var okBtn = new System.Windows.Controls.Button { Content = "保存", Width = 68, IsDefault = true };
        okBtn.SetResourceReference(StyleProperty, "PrimaryButton");
        okBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text))
                dialog.DialogResult = true;
        };
        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(okBtn);
        System.Windows.Controls.Grid.SetRow(btnRow, 2);

        root.Children.Add(label);
        root.Children.Add(input);
        root.Children.Add(btnRow);
        dialog.Content = root;
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(input.Text))
            _controller.RenameScreen(id, input.Text.Trim());
    }

    private void OnEndSessionNowClick(object sender, RoutedEventArgs e) => _controller.EndSessionNow();

    private async void OnRestartUnseenRemoteClick(object sender, RoutedEventArgs e)
    {
        if (_isRestartingRemote) return;
        _isRestartingRemote = true;
        HeroRestartRemoteBtn.IsEnabled = false;
        HeroRestartRemoteBtn.Content = "重启中...";
        try
        {
            var (ok, message) = await _controller.RestartUnseenRemoteAsync();
            if (!ok)
                System.Windows.MessageBox.Show(message, "一键重启远控", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"重启远控失败：{ex.Message}", "一键重启远控", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isRestartingRemote = false;
            Refresh();
        }
    }

    private void OnToggleMainScreenClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string id }) return;
        bool isMain = string.Equals(_controller.MainScreenId, id, StringComparison.OrdinalIgnoreCase);
        if (isMain)
        {
            _controller.SetMainScreen(null);
            return;
        }

        var ans = System.Windows.MessageBox.Show(
            "设为常驻屏后，该虚拟屏会在未连入远程时也保持在线，远程断开后屏上窗口原样保留，下次连入直接继续使用。\n\n确认将其设为常驻虚拟屏吗？",
            "设为常驻虚拟屏",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (ans == MessageBoxResult.Yes)
            _controller.SetMainScreen(id);
    }

    private static (string Label, Visibility Visibility) FormatOtherOrientationAction(AppConfig.OtherOrientationResult? other) =>
        other switch
        {
            AppConfig.OtherOrientationResult.Add add =>
                ($"添加{add.Orientation.DisplayName()}", Visibility.Visible),
            AppConfig.OtherOrientationResult.Existing existing when !existing.Screen.Enabled =>
                ($"启用{existing.Screen.Orientation.DisplayName()}", Visibility.Visible),
            _ => (string.Empty, Visibility.Collapsed)
        };

    private void OnUseOtherOrientationClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string id }) return;
        ScreenConfig? screen = null;
        foreach (var candidate in _controller.ConfiguredScreens)
        {
            if (string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                screen = candidate;
                break;
            }
        }
        if (screen is null) return;

        switch (_controller.Config.OtherOrientation(screen))
        {
            case AppConfig.OtherOrientationResult.Add add:
                _controller.AddScreen(add.Orientation, screen.Device, fitRemote: screen.FitRemote);
                break;
            case AppConfig.OtherOrientationResult.Existing existing when !existing.Screen.Enabled:
                _controller.SetScreenEnabled(existing.Screen.Id, true);
                break;
        }
    }

    private void OnDeleteScreenClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string id })
            _controller.RemoveScreen(id);
    }

    private void OnAddScreenWithPicker(object sender, RoutedEventArgs e)
    {
        var kind = SelectedAddKind();
        var orientation = AddLandscapeBtn.IsChecked == true
            ? SnugWin.Core.PhoneScreen.ScreenOrientation.Landscape
            : SnugWin.Core.PhoneScreen.ScreenOrientation.Portrait;
        if (kind == DeviceKind.Computer)
            orientation = SnugWin.Core.PhoneScreen.ScreenOrientation.Landscape;

        var picker = new PhoneModelWindow(
            _controller,
            screenId: null,
            allowedKinds: new HashSet<DeviceKind> { kind },
            selectionOnly: true,
            customTitle: $"选择{kind.DisplayName()}型号（{orientation.DisplayName()}）",
            orientation: orientation)
        {
            Owner = this
        };

        if (picker.ShowDialog() == true && picker.SelectedChoice is { } choice)
        {
            string? customName = string.IsNullOrWhiteSpace(AddScreenNameBox.Text) ? null : AddScreenNameBox.Text.Trim();
            if (_controller.AddScreen(orientation, choice, customName))
                AddScreenNameBox.Clear();
        }
    }

    private void OnOpenLogDir(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo { FileName = _controller.LogDirectory, UseShellExecute = true });

    private async void OnInstallDriver(object sender, RoutedEventArgs e)
    {
        InstallDriverBtn.IsEnabled = false;
        InstallDriverBtn.Content = "安装中...";
        DriverWarningText.Text = "正在进行 SHA256 校验、导入证书并静默安装，请稍候...";
        try
        {
            var (ready, message) = await _controller.InstallDriverAsync();
            if (!ready)
                DriverWarningText.Text = message;
            Refresh();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"启动驱动安装程序失败：{ex.Message}", "SnugWin", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            InstallDriverBtn.IsEnabled = true;
            InstallDriverBtn.Content = _controller.BundledDriverInstallerScript is not null ? "一键安装" : "下载驱动";
        }
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStateText.Text = "正在向 GitHub 查询最新版本...";
        try
        {
            var res = await _controller.CheckForUpdateAsync();
            RefreshUpdateUi(res);
        }
        catch (Exception ex)
        {
            UpdateStateText.Text = $"检查更新失败：{ex.Message}";
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        var upd = _controller.LatestUpdate;
        if (upd is null || !upd.HasUpdate || string.IsNullOrWhiteSpace(upd.PackageDownloadUrl))
            return;

        _isUpdating = true;
        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateStateText.Text = $"正在下载 v{upd.LatestVersion} ({upd.PackageAssetName})...";

        try
        {
            var progress = new Progress<double>(ratio =>
            {
                UpdateProgressBar.Value = ratio;
                UpdateStateText.Text = $"正在下载 v{upd.LatestVersion}... {ratio * 100:F0}%";
            });
            var prepared = await _controller.DownloadAndPrepareUpdateAsync(upd, progress, CancellationToken.None);
            UpdateStateText.Text = "校验通过，正在还原窗口并重启更新...";
            await _controller.ApplyPreparedUpdateAndRestartAsync(prepared);
        }
        catch (Exception ex)
        {
            _isUpdating = false;
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            CheckUpdateBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
            UpdateStateText.Text = $"更新失败：{ex.Message}";
            System.Windows.MessageBox.Show($"下载或校验更新失败：\n{ex.Message}", "更新失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenRepo(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "https://github.com/nicocart/snug-win",
            UseShellExecute = true
        });
    }

    private async void OnRestartElevated(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;
            await _controller.ShutdownAsync();
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"提权重启取消或失败：{ex.Message}", "SnugWin", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
