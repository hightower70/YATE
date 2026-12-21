using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using YATE.AvaloniaHost.Platform;

namespace YATE.AvaloniaHost.Views;

/// <summary>The screen of the TVC, as large as it fits with its proportions.</summary>
public sealed class TvcScreen : Control
{
    public static readonly StyledProperty<TvcPicture?> PictureProperty = AvaloniaProperty.Register<TvcScreen, TvcPicture?>(nameof(Picture));

    public static readonly StyledProperty<PictureSettings> SettingsProperty =
        AvaloniaProperty.Register<TvcScreen, PictureSettings>(nameof(Settings), PictureSettings.Default);

    static TvcScreen()
    {
        AffectsRender<TvcScreen>(PictureProperty, SettingsProperty);
    }

    private readonly FrameBlender _blender = new();
    private bool _isTickRequested;

    /// <summary>False if the last picture was drawn without a graphics card.</summary>
    public static bool HasShaders { get; private set; } = true;

    /// <summary>How often the display of the last screen refreshes, in Hz, once it is known.</summary>
    public static double? RefreshRate { get; private set; }

    /// <summary>The last picture was blended from two frames.</summary>
    public static bool IsBlending { get; private set; }

    /// <summary>The switch at the back of the TVC is on colour; on black and white its TV output has no colour.</summary>
    public static bool HasColourSignal { get; set; } = true;

    public TvcPicture? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public PictureSettings Settings
    {
        get => GetValue(SettingsProperty);
        set => SetValue(SettingsProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Picture is not { } picture)
        {
            return;
        }

        PictureSettings settings = Settings;
        FrameTime[] frames = picture.Times;
        if (frames.Length == 0)
        {
            return;
        }

        FrameMix mix = new(frames[^1].Time, null, 1);
        IsBlending = _blender.Blends(settings.Blending);
        if (IsBlending)
        {
            mix = _blender.Advance(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, frames, settings.BlendSharpness);
        }

        // Refreshes are counted while blending, and until their rate is known.
        if (_blender.RefreshPeriod is null || (IsBlending && !_blender.IsAtNewest(frames[^1].Time)))
        {
            RequestTick();
        }

        context.Custom(new DrawPicture(picture, settings, new Rect(Bounds.Size), mix));
    }

    private void RequestTick()
    {
        if (_isTickRequested || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        _isTickRequested = true;
        topLevel.RequestAnimationFrame(time =>
        {
            _isTickRequested = false;
            _blender.NoteRefresh(time.TotalSeconds);
            RefreshRate = _blender.RefreshRate;
            InvalidateVisual();
        });
    }

    private sealed class DrawPicture(TvcPicture picture, PictureSettings settings, Rect bounds, FrameMix mix) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point point) => bounds.Contains(point);

        public bool Equals(ICustomDrawOperation? other) => false; // the picture may have changed

        public void Render(ImmediateDrawingContext context)
        {
            long serial;
            double newer = mix.Newer;
            using SKImage? image = picture.CreateImage(mix.Newer, out serial) ?? picture.CreateImage(out serial, out newer);
            long olderSerial = 0;
            using SKImage? older = mix.Older is { } time && mix.Share < 1 ? picture.CreateImage(time, out olderSerial) : null;
            if (image is null || context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } skia)
            {
                return;
            }

            using ISkiaSharpApiLease lease = skia.Lease();
            HasShaders = lease.GrContext is not null;
            SKMatrix matrix = lease.SkCanvas.TotalMatrix;
            SKImage shown = image;
            SKImage? shownOlder = older;
            int samples = 1;
            // A TV decodes its signal first; the decoded frames stay with TvSignal.
            if (settings.IsTv && TvSignal.Decode(lease.GrContext, image, serial, newer, settings, HasColourSignal) is { } decoded)
            {
                shown = decoded;
                shownOlder = older is null || mix.Older is not { } olderTime ? null
                    : TvSignal.Decode(lease.GrContext, older, olderSerial, olderTime, settings, HasColourSignal);
                samples = TvSignal.SamplesPerPixel;
            }

            PictureRenderer.Draw(
                lease.SkCanvas, shown, new SKSize((float)bounds.Width, (float)bounds.Height),
                new SKSize(Math.Abs(matrix.ScaleX), Math.Abs(matrix.ScaleY)), settings, HasShaders,
                shownOlder, shownOlder is null ? 1 : (float)mix.Share, samples);
        }

        public void Dispose()
        {
        }
    }
}
