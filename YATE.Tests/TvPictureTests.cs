using SkiaSharp;
using Xunit;
using YATE.AvaloniaHost.Platform;
using YATE.Core.Emulation;

namespace YATE.Tests;

/// <summary>The PAL TV and the black and white TV: the TVC's TV signal decoded as a set does it, run on the processor.</summary>
public sealed class TvPictureTests
{
    private const int Width = 96;
    private const int Height = 6;

    private static readonly PictureSettings s_pal = PictureSettings.Default with { Style = PictureStyle.PalTv };
    private static readonly PictureSettings s_mono = PictureSettings.Default with { Style = PictureStyle.BlackAndWhiteTv };

    [Fact]
    public void The_signal_shaders_can_be_compiled() => Assert.Null(TvSignal.FindError());

    [Fact]
    public void Bandwidths_become_Gaussians_3_dB_down_there()
    {
        // H(f) = exp(-2 pi^2 sigma^2 f^2), sigma in seconds: 25 samples a microsecond.
        double sigma = TvSignal.Sigma(1.3) / 25e6;
        Assert.Equal(Math.Sqrt(0.5), Math.Exp(-2 * Math.PI * Math.PI * sigma * sigma * 1.3e6 * 1.3e6), 6);
        Assert.Equal(0.5, TvSignal.FramePhase(0.5 / 4.43361875e6), 6);
    }

    [Fact]
    public void A_colour_set_shows_a_plain_colour_as_it_is()
    {
        SKColor colour = new(0x30, 0xa0, 0x70);
        using SKBitmap tv = Decode(s_pal, Fill(_ => colour));

        Assert.Equal(Width * TvSignal.SamplesPerPixel, tv.Width);
        for (int line = 1; line < Height; line++)
        {
            SKColor shown = tv.GetPixel(tv.Width / 2, line);
            Assert.InRange(shown.Red, colour.Red - 10, colour.Red + 10);
            Assert.InRange(shown.Green, colour.Green - 10, colour.Green + 10);
            Assert.InRange(shown.Blue, colour.Blue - 10, colour.Blue + 10);
        }
    }

    [Fact]
    public void Colour_is_smeared_wider_than_brightness()
    {
        // A red stripe 2 pixels wide on grey of about the same brightness.
        SKColor grey = new(0x4c, 0x4c, 0x4c);
        using SKBitmap tv = Decode(s_pal, Fill(x => x is 48 or 49 ? new SKColor(0xff, 0, 0) : grey));

        int coloured = Enumerable.Range(0, tv.Width).Count(x => tv.GetPixel(x, 3) is var c && c.Red - c.Blue > 12);
        Assert.InRange(coloured, 10, 40); // the stripe is 4 samples
    }

    [Fact]
    public void A_black_and_white_set_shows_colours_as_dots_of_their_brightness()
    {
        using SKBitmap red = Decode(s_mono, Fill(_ => new SKColor(0xff, 0, 0)));
        byte[] line = [.. Enumerable.Range(40, 100).Select(x => red.GetPixel(x, 3).Red)];
        Assert.All(Enumerable.Range(40, 100), x => Assert.True(red.GetPixel(x, 3) is var c && c.Red == c.Green && c.Green == c.Blue));
        Assert.True(line.Max() - line.Min() > 20, "the subcarrier shows");
        Assert.InRange(line.Average(b => (double)b), 76 - 12, 76 + 12);

        using SKBitmap white = Decode(s_mono, Fill(_ => SKColors.White));
        Assert.All(Enumerable.Range(40, 100), x => Assert.True(white.GetPixel(x, 3).Red >= 0xfc));
    }

    [Theory]
    [InlineData(PictureStyle.PalTv)]
    [InlineData(PictureStyle.BlackAndWhiteTv)]
    public void Without_the_colour_signal_both_sets_show_plain_grey(PictureStyle style)
    {
        using SKBitmap tv = Decode(s_pal with { Style = style }, Fill(x => x < 48 ? new SKColor(0xff, 0, 0) : new SKColor(0, 0, 0xff)), colour: false);

        byte[] left = [.. Enumerable.Range(20, 40).Select(x => tv.GetPixel(x, 3).Red)];
        Assert.All(Enumerable.Range(0, tv.Width), x => Assert.True(tv.GetPixel(x, 3) is var c && c.Red == c.Green && c.Green == c.Blue));
        Assert.True(left.Max() - left.Min() <= 1, "no dots");
    }

    [Fact]
    public void The_delay_line_turns_a_hue_error_into_weaker_colour()
    {
        SKBitmap Lines(bool delay) => Decode(s_pal with { PhaseError = 30, DelayLine = delay }, Fill(_ => new SKColor(0xc0, 0x40, 0x40)));

        using SKBitmap bars = Lines(delay: false);
        using SKBitmap even = Lines(delay: true);
        int x = bars.Width / 2;
        Assert.True(Distance(bars.GetPixel(x, 2), bars.GetPixel(x, 3)) > 30, "Hanover bars");
        // What is left is the chroma trap's leftover in the brightness, which differs from line to line.
        Assert.True(Distance(even.GetPixel(x, 2), even.GetPixel(x, 3)) < 15, "the same colour on every line");
    }

    [Fact]
    public void The_tube_draws_the_decoded_picture()
    {
        using SKImage picture = SKImage.FromBitmap(Fill(_ => new SKColor(0x30, 0xa0, 0x70)));
        using SKImage decoded = TvSignal.DecodeImage(null, picture, 0, s_pal, colour: true)!;
        using var screen = new SKBitmap(4 * Width, 8 * Height);
        using (var canvas = new SKCanvas(screen))
        {
            PictureRenderer.Draw(canvas, decoded, new SKSize(screen.Width, screen.Height), new SKSize(1, 1), s_pal with { Curve = 0 }, true,
                samples: TvSignal.SamplesPerPixel);
        }

        Assert.True(screen.GetPixel(screen.Width / 2, screen.Height / 2 + 4).Green > 0x80);
    }

    [Fact]
    public void Programs_read_the_switch_at_the_back()
    {
        var core = new PortableTvcCore();
        Assert.Equal(0x40, core.Ports.Read(0x59) & 0x40);
        core.ColourSwitch = false;
        Assert.Equal(0, core.Ports.Read(0x59) & 0x40);
    }

    private static SKBitmap Fill(Func<int, SKColor> colourAt)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                bitmap.SetPixel(x, y, colourAt(x));
            }
        }

        return bitmap;
    }

    private static SKBitmap Decode(PictureSettings settings, SKBitmap pixels, bool colour = true)
    {
        using (pixels)
        {
            using SKImage picture = SKImage.FromBitmap(pixels);
            using SKImage decoded = TvSignal.DecodeImage(null, picture, 0.25, settings, colour) ?? throw new InvalidOperationException("no decode");
            return SKBitmap.FromImage(decoded);
        }
    }

    private static int Distance(SKColor a, SKColor b) => Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
}
