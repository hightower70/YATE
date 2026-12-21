using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>Draws a <see cref="MemoryPicture"/>. A dot is twice as high as wide, as on the screen.</summary>
public sealed class MemoryPictureView : Control
{
    public static readonly StyledProperty<MemoryPicture?> PictureProperty =
        AvaloniaProperty.Register<MemoryPictureView, MemoryPicture?>(nameof(Picture));

    public static readonly StyledProperty<int> ZoomProperty = AvaloniaProperty.Register<MemoryPictureView, int>(nameof(Zoom), 1);

    public static readonly StyledProperty<int?> SelectedProperty = AvaloniaProperty.Register<MemoryPictureView, int?>(nameof(Selected));

    private const int DotHeight = 2;
    private static readonly Pen s_outerPen = new(Brushes.Black, 3);
    private static readonly Pen s_innerPen = new(Brushes.White);

    private WriteableBitmap? _bitmap;
    private MemoryPicture? _drawn;

    static MemoryPictureView()
    {
        AffectsRender<MemoryPictureView>(ZoomProperty, SelectedProperty);
        AffectsMeasure<MemoryPictureView>(ZoomProperty);
    }

    public MemoryPictureView()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
    }

    public MemoryPicture? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public int Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    /// <summary>The marked byte, counted from the upper left.</summary>
    public int? Selected
    {
        get => GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }

    /// <summary>The byte at a point, or null.</summary>
    public int? GetByteAt(Point point)
    {
        int column = (int)Math.Floor(point.X / (MemoryPicture.DotsPerByte * Zoom));
        int line = (int)Math.Floor(point.Y / (DotHeight * Zoom));

        return Picture is { } picture && column >= 0 && column < picture.BytesPerLine && line >= 0 && line < picture.Lines
            ? line * picture.BytesPerLine + column
            : null;
    }

    public override void Render(DrawingContext context)
    {
        if (Picture is not { } picture || _bitmap is null)
        {
            return;
        }

        context.DrawImage(_bitmap, new Rect(_bitmap.Size), new Rect(0, 0, picture.Width * Zoom, picture.Lines * DotHeight * Zoom));
        if (Selected is { } index)
        {
            var mark = new Rect(
                index % picture.BytesPerLine * MemoryPicture.DotsPerByte * Zoom, index / picture.BytesPerLine * DotHeight * Zoom,
                MemoryPicture.DotsPerByte * Zoom, DotHeight * Zoom);
            context.DrawRectangle(s_outerPen, mark.Inflate(1.5));
            context.DrawRectangle(s_innerPen, mark.Inflate(1.5));
        }
    }

    protected override Size MeasureOverride(Size availableSize) =>
        Picture is { } picture ? new Size(picture.Width * Zoom, picture.Lines * DotHeight * Zoom) : default;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PictureProperty)
        {
            UpdateBitmap();
        }
    }

    private void UpdateBitmap()
    {
        if (Picture is not { } picture || (_drawn is not null && picture.LooksLike(_drawn)))
        {
            return;
        }

        if (_drawn is null || _drawn.Width != picture.Width || _drawn.Lines != picture.Lines)
        {
            _bitmap = new WriteableBitmap(new PixelSize(picture.Width, picture.Lines), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            InvalidateMeasure();
        }

        using (ILockedFramebuffer target = _bitmap!.Lock())
        {
            for (int line = 0; line < picture.Lines; line++)
            {
                Marshal.Copy(picture.Pixels, line * picture.Width, target.Address + line * target.RowBytes, picture.Width);
            }
        }

        _drawn = picture;
        InvalidateVisual();
    }
}
