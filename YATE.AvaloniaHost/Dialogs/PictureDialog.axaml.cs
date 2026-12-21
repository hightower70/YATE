using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.Views;

namespace YATE.AvaloniaHost.Dialogs;

/// <summary>Changes the picture while the user moves the sliders.</summary>
public partial class PictureDialog : Window
{
    private PictureSettings _settings = PictureSettings.Default;
    private bool _isShowing;

    public PictureDialog()
    {
        InitializeComponent();
        StyleBox.SelectionChanged += (_, _) => Change(_settings with { Style = (PictureStyle)Math.Max(0, StyleBox.SelectedIndex) });
        ScanLinesSlider.ValueChanged += (_, _) =>
        {
            int value = Read(ScanLinesSlider);
            Change(_settings.Style == PictureStyle.Crt ? _settings with { CrtScanLines = value } : _settings with { ScanLines = value });
        };
        GlowSlider.ValueChanged += (_, _) => Change(_settings with { Glow = Read(GlowSlider) });
        StripesSlider.ValueChanged += (_, _) => Change(_settings with { Stripes = Read(StripesSlider) });
        CurveSlider.ValueChanged += (_, _) => Change(_settings with { Curve = Read(CurveSlider) });
    }

    public PictureDialog(PictureSettings settings)
        : this()
    {
        Show(settings);
    }

    public event Action<PictureSettings>? SettingsChanged;

    public void Show(PictureSettings settings)
    {
        _settings = settings;
        _isShowing = true;
        bool isCrt = settings.Style == PictureStyle.Crt;
        StyleBox.SelectedIndex = (int)settings.Style;
        ScanLinesSlider.IsEnabled = settings.Style != PictureStyle.Sharp;
        ScanLinesSlider.Value = isCrt ? settings.CrtScanLines : settings.ScanLines;
        GlowSlider.Value = settings.Glow;
        StripesSlider.Value = settings.Stripes;
        CurveSlider.Value = settings.Curve;
        GlowSlider.IsEnabled = StripesSlider.IsEnabled = CurveSlider.IsEnabled = isCrt && TvcScreen.HasShaders;
        NoShadersText.IsVisible = isCrt && !TvcScreen.HasShaders;
        _isShowing = false;
    }

    private void Change(PictureSettings settings)
    {
        if (!_isShowing && settings != _settings)
        {
            Show(settings);
            SettingsChanged?.Invoke(settings);
        }
    }

    private static int Read(Slider slider) => (int)Math.Round(slider.Value);

    private void OnDefaultsClick(object? sender, RoutedEventArgs e) => Change(PictureSettings.Default with { Style = _settings.Style });

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
