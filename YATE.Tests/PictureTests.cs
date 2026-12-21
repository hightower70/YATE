using SkiaSharp;
using YATE.AvaloniaHost.Platform;
using Xunit;

namespace YATE.Tests;

/// <summary>The picture styles. Without a graphics card the shaders run on the processor, only slower.</summary>
public sealed class PictureTests
{
    private const int Width = 64;
    private const int Height = 32;

    private static readonly SKColor s_color = new(0xff, 0x80, 0x00);

    [Fact]
    public void The_shaders_can_be_compiled() => Assert.Null(PictureRenderer.FindError());

    [Theory]
    [InlineData(PictureStyle.Sharp, true, 0x80)]
    [InlineData(PictureStyle.Sharp, false, 0x80)]
    [InlineData(PictureStyle.ScanLines, true, 0x60)]
    [InlineData(PictureStyle.ScanLines, false, 0x60)]
    public void Every_line_gets_two_rows(PictureStyle style, bool useShaders, int secondRow)
    {
        using SKBitmap screen = Draw(style, useShaders, Width, 2 * Height);

        for (int y = 0; y < screen.Height; y++)
        {
            for (int x = 0; x < screen.Width; x++)
            {
                SKColor color = screen.GetPixel(x, y);
                int expected = IsSet(x, y / 2) ? y % 2 == 0 ? 0x80 : secondRow : 0;
                Assert.InRange(color.Green, expected - 1, expected + 1);
                Assert.Equal(0, color.Blue);
            }
        }
    }

    [Fact]
    public void Scan_lines_are_even_at_any_size()
    {
        using SKBitmap screen = Draw(PictureStyle.ScanLines, true, 3 * Width, 173, isFull: true);

        // Over each line the rows have the same light: one full half and one with 75 %.
        double[] rows = [.. Enumerable.Range(0, screen.Height).Select(y => (double)screen.GetPixel(20, y).Red)];
        Assert.InRange(rows.Average(), 0xff * 0.87, 0xff * 0.88);
        Assert.InRange(rows.Min(), 0xff * 0.74, 0xff * 0.76);
        Assert.Equal(0xff, rows.Max());
    }

    [Fact]
    public void The_Crt_has_dark_corners_and_gaps_between_the_lines()
    {
        using SKBitmap screen = Draw(PictureStyle.Crt, true, 8 * Width, 16 * Height, isFull: true, new PictureSettings(PictureStyle.Crt, 0, 100, 0, 0, 100));

        Assert.Equal(SKColors.Black, screen.GetPixel(0, 0));
        int[] middle = [.. Enumerable.Range(screen.Height / 2 - 16, 32).Select(y => (int)screen.GetPixel(screen.Width / 2, y).Red)];
        Assert.True(middle.Max() > 0xf0);
        Assert.True(middle.Min() < 0xa0);
    }

    [Fact]
    public void The_Crt_keeps_the_brightness()
    {
        foreach (int strength in new[] { 0, 50, 100 })
        {
            using SKBitmap screen = Draw(PictureStyle.Crt, true, 9 * Width, 9 * 2 * Height, isFull: true, new PictureSettings(PictureStyle.Crt, 0, strength, 0, strength, 0));
            double light = Enumerable.Range(0, 180).Average(i => Math.Pow(screen.GetPixel(200 + i % 9, 200 + i / 9 * 9 / 10).Green / 255.0, 2));
            Assert.InRange(light, 0.8 * 0.252, 1.2 * 0.252); // the square of 80h
        }
    }

    private static bool IsSet(int x, int y) => (x * 7 + y * 3) % 5 < 2;

    private static SKBitmap Draw(PictureStyle style, bool useShaders, int width, int height, bool isFull = false, PictureSettings? settings = null)
    {
        using var source = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                source.SetPixel(x, y, isFull || IsSet(x, y) ? s_color : SKColors.Black);
            }
        }

        var screen = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(screen);
        using SKImage image = SKImage.FromBitmap(source);
        PictureRenderer.Draw(canvas, image, new SKSize(width, height), new SKSize(1, 1), settings ?? PictureSettings.Default with { Style = style }, useShaders);

        return screen;
    }
}
