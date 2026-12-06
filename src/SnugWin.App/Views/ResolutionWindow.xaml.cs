using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnugWin.App.Controllers;
using SnugWin.Core.PhoneScreen;

namespace SnugWin.App.Views;

public partial class ResolutionWindow : Window
{
    private readonly AppController _controller;
    private readonly string _screenId;
    private readonly Action<bool> _themeHandler;
    private ScreenResolution _resolution;
    private int _width;
    private bool _suppressSlider;

    public ResolutionWindow(AppController controller, string screenId)
    {
        InitializeComponent();
        _controller = controller;
        _screenId = screenId;

        var screen = controller.GetScreenConfig(screenId);
        var res = screen is null ? null : controller.ResolutionOf(screen);
        if (screen is null || res is null)
        {
            Loaded += (_, _) => Close();
            _resolution = ScreenResolution.Create(PhoneChoice.Standard, SnugWin.Core.PhoneScreen.ScreenOrientation.Portrait, controller.FitRemotes.Fallback.Viewport)!;
            _width = _resolution.MinWidth;
            _themeHandler = _ => { };
            return;
        }

        _resolution = res;
        _width = res.WidthFromStored(screen.BaseWidth);

        string title = $"调整分辨率 · {screen.Name}";
        Title = title;
        WindowTitleText.Text = title;

        ApplyInitialWindowSize(res);
        WindowPlacementHelper.ApplyMicaBackdrop(this, _controller.IsEffectiveDarkTheme);
        _themeHandler = isDark => Dispatcher.BeginInvoke(() => WindowPlacementHelper.ApplyMicaBackdrop(this, isDark));
        _controller.ThemeChanged += _themeHandler;
        Closed += (_, _) => _controller.ThemeChanged -= _themeHandler;

        _suppressSlider = true;
        WidthSlider.Minimum = res.MinWidth;
        WidthSlider.Maximum = res.MaxWidth;
        WidthSlider.SmallChange = ScreenFit.Step;
        WidthSlider.LargeChange = ScreenFit.Step * 4;
        WidthSlider.Value = _width;
        _suppressSlider = false;

        Loaded += (_, _) =>
        {
            RefreshReadoutAndPreview();
            PositionMarkers();
        };
    }

    private void ApplyInitialWindowSize(ScreenResolution res)
    {
        var wa = SystemParameters.WorkArea;
        const double chromeW = 72;
        const double chromeH = 190;
        var room = new System.Windows.Size(
            Math.Max(360, wa.Width * 0.72 - chromeW),
            Math.Max(320, wa.Height * 0.78 - chromeH));
        var box = ResolutionPreviewControl.ComputeBoxSize(res, room);
        Width = Math.Clamp(box.Width + chromeW, MinWidth, Math.Max(MinWidth, wa.Width * 0.85));
        Height = Math.Clamp(box.Height + chromeH, MinHeight, Math.Max(MinHeight, wa.Height * 0.88));
    }

    private void SetWidth(int targetWidth)
    {
        _width = Math.Clamp(targetWidth, _resolution.MinWidth, _resolution.MaxWidth);
        if (!_suppressSlider)
        {
            _suppressSlider = true;
            WidthSlider.Value = _width;
            _suppressSlider = false;
        }
        RefreshReadoutAndPreview();
    }

    private void RefreshReadoutAndPreview()
    {
        ReadoutText.Text = _resolution.Readout(_width);
        var (pxW, pxH) = _resolution.PixelSize(_width);
        PixelHintText.Text = $"推送 {pxW} × {pxH} 像素（200% 渲染）";

        if (_resolution.ClarityAt(_width) is { } clarity)
        {
            ClarityRow.Visibility = Visibility.Visible;
            ClarityIconText.Text = clarity.IsSharp ? "✓" : "◐";
            ClarityText.Text = clarity.Text;
            string brushKey = clarity.IsSharp ? "SuccessText" : "TextSecondary";
            ClarityIconText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            ClarityText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }
        else
        {
            ClarityRow.Visibility = Visibility.Collapsed;
        }

        bool isDefault = _width == _resolution.MinWidth;
        ResetDefaultBtn.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
        PreviewControl.UpdatePreview(_resolution, _width);
    }

    private void PositionMarkers()
    {
        double trackW = MarkersCanvas.ActualWidth;
        if (trackW <= 20) return;

        const double inset = 8.0;
        double span = Math.Max(1.0, trackW - 2 * inset);

        Canvas.SetLeft(DefaultMarker, 0);
        Canvas.SetTop(DefaultMarker, 0);

        if (_resolution.Sharpest is { } sharpest && _resolution.MaxWidth > _resolution.MinWidth)
        {
            SharpestMarker.Visibility = Visibility.Visible;
            SharpestMarker.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double ratio = (double)(sharpest - _resolution.MinWidth) / (_resolution.MaxWidth - _resolution.MinWidth);
            double x = inset + span * ratio - SharpestMarker.DesiredSize.Width / 2.0;
            x = Math.Clamp(x, 28, Math.Max(28, trackW - SharpestMarker.DesiredSize.Width));
            Canvas.SetLeft(SharpestMarker, x);
            Canvas.SetTop(SharpestMarker, 0);
        }
        else
        {
            SharpestMarker.Visibility = Visibility.Collapsed;
        }
    }

    private void OnMarkersSizeChanged(object sender, SizeChangedEventArgs e) => PositionMarkers();

    private void OnSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSlider) return;
        int snapped = _resolution.Snapped(e.NewValue);
        _suppressSlider = true;
        WidthSlider.Value = snapped;
        _suppressSlider = false;
        if (snapped != _width)
            SetWidth(snapped);
    }

    private void OnJumpDefault(object sender, MouseButtonEventArgs e) => SetWidth(_resolution.MinWidth);

    private void OnJumpSharpest(object sender, MouseButtonEventArgs e)
    {
        if (_resolution.Sharpest is { } s)
            SetWidth(s);
    }

    private void OnResetDefaultClick(object sender, RoutedEventArgs e) => SetWidth(_resolution.MinWidth);

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        _controller.SetScreenResolution(_screenId, _resolution.Stored(_width));
        DialogResult = true;
        Close();
    }
}
