using System;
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

    /// <summary>False if the last picture was drawn without a graphics card.</summary>
    public static bool HasShaders { get; private set; } = true;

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
        if (Picture is { } picture)
        {
            context.Custom(new DrawPicture(picture, Settings, new Rect(Bounds.Size)));
        }
    }

    private sealed class DrawPicture(TvcPicture picture, PictureSettings settings, Rect bounds) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point point) => bounds.Contains(point);

        public bool Equals(ICustomDrawOperation? other) => false; // the picture may have changed

        public void Render(ImmediateDrawingContext context)
        {
            using SKImage? image = picture.CreateImage();
            if (image is null || context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } skia)
            {
                return;
            }

            using ISkiaSharpApiLease lease = skia.Lease();
            HasShaders = lease.GrContext is not null;
            SKMatrix matrix = lease.SkCanvas.TotalMatrix;
            PictureRenderer.Draw(
                lease.SkCanvas, image, new SKSize((float)bounds.Width, (float)bounds.Height),
                new SKSize(Math.Abs(matrix.ScaleX), Math.Abs(matrix.ScaleY)), settings, HasShaders);
        }

        public void Dispose()
        {
        }
    }
}
