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
            Change(_settings.Style == PictureStyle.ScanLines ? _settings with { ScanLines = value } : _settings with { CrtScanLines = value });
        };
        LumaSlider.ValueChanged += (_, _) => Change(_settings with { LumaBandwidth = Read(LumaSlider) });
        ChromaSlider.ValueChanged += (_, _) => Change(_settings with { ChromaBandwidth = Read(ChromaSlider) });
        SaturationSlider.ValueChanged += (_, _) => Change(_settings with { Saturation = Read(SaturationSlider) });
        PhaseErrorSlider.ValueChanged += (_, _) => Change(_settings with { PhaseError = Read(PhaseErrorSlider) });
        DelayLineBox.IsCheckedChanged += (_, _) => Change(_settings with { DelayLine = DelayLineBox.IsChecked == true });
        GlowSlider.ValueChanged += (_, _) => Change(_settings with { Glow = Read(GlowSlider) });
        StripesSlider.ValueChanged += (_, _) => Change(_settings with { Stripes = Read(StripesSlider) });
        CurveSlider.ValueChanged += (_, _) => Change(_settings with { Curve = Read(CurveSlider) });
        BlendingBox.SelectionChanged += (_, _) => Change(_settings with { Blending = (FrameBlending)Math.Max(0, BlendingBox.SelectedIndex) });
        SharpnessSlider.ValueChanged += (_, _) => Change(_settings with { BlendSharpness = Read(SharpnessSlider) });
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
        bool isTube = settings.Style == PictureStyle.Crt || settings.IsTv;
        bool isColourTv = settings.Style == PictureStyle.PalTv;
        StyleBox.SelectedIndex = (int)settings.Style;
        ScanLinesSlider.IsEnabled = settings.Style != PictureStyle.Sharp;
        ScanLinesSlider.Value = isTube ? settings.CrtScanLines : settings.ScanLines;
        GlowSlider.Value = settings.Glow;
        StripesSlider.Value = settings.Stripes;
        CurveSlider.Value = settings.Curve;
        GlowSlider.IsEnabled = CurveSlider.IsEnabled = isTube && TvcScreen.HasShaders;
        StripesSlider.IsEnabled = isTube && TvcScreen.HasShaders && settings.Style != PictureStyle.BlackAndWhiteTv;
        LumaSlider.Value = settings.LumaBandwidth;
        ChromaSlider.Value = settings.ChromaBandwidth;
        SaturationSlider.Value = settings.Saturation;
        PhaseErrorSlider.Value = settings.PhaseError;
        DelayLineBox.IsChecked = settings.DelayLine;
        LumaSlider.IsEnabled = settings.IsTv && TvcScreen.HasShaders;
        ChromaSlider.IsEnabled = SaturationSlider.IsEnabled = PhaseErrorSlider.IsEnabled = DelayLineBox.IsEnabled =
            isColourTv && TvcScreen.HasShaders && TvcScreen.HasColourSignal;
        TvText.Text = !settings.IsTv ? "The TV sliders are for the PAL TV and the black and white TV."
            : !TvcScreen.HasColourSignal ? "The switch at the back of the TVC is on black and white (Setup), so the TV gets no colour."
            : $"Brightness {settings.LumaBandwidth / 10.0:0.0} MHz" + (isColourTv ? $", colour {settings.ChromaBandwidth / 10.0:0.0} MHz, hue {settings.PhaseError:+0;-0;0}°." : ".");
        NoShadersText.IsVisible = isTube && !TvcScreen.HasShaders;
        NoShadersText.Text = settings.IsTv
            ? "The TV pictures need a graphics card. Here they show only scan lines."
            : "The CRT TV needs a graphics card. Here it shows only scan lines.";
        BlendingBox.SelectedIndex = (int)settings.Blending;
        SharpnessSlider.Value = settings.BlendSharpness;
        SharpnessSlider.IsEnabled = settings.Blending != FrameBlending.Off;
        BlendingText.Text = DescribeBlending(settings.Blending);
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

    private static string DescribeBlending(FrameBlending blending)
    {
        string rate = TvcScreen.RefreshRate is { } hz ? $"The display refreshes about {hz:0} times a second" : "The display's rate is not known yet";
        return blending switch
        {
            FrameBlending.Off => "Each frame is shown whole; on a 60 Hz display scrolling jerks a little.",
            FrameBlending.On => rate + "; the frames are blended.",
            _ => rate + (TvcScreen.IsBlending ? "; the frames are blended." : "; the frames are not blended at about 50 or 100 Hz.")
        };
    }

    private static int Read(Slider slider) => (int)Math.Round(slider.Value);

    private void OnDefaultsClick(object? sender, RoutedEventArgs e) => Change(PictureSettings.Default with { Style = _settings.Style });

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
