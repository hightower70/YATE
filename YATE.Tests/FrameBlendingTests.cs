using SkiaSharp;
using YATE.AvaloniaHost.Platform;
using Xunit;

namespace YATE.Tests;

/// <summary>The two frames around each refresh of the display, mixed so that motion is even.</summary>
public sealed class FrameBlendingTests
{
    private const double Frame = 1 / FrameBlender.TvcFrameRate;

    /// <summary>
    /// A display at <paramref name="hz"/> shows the TVC's frames, which come up to 4 ms late. Gives the time in the machine
    /// that each refresh shows after the first second, and how many refreshes showed a frame alone.
    /// </summary>
    private static (List<double> Shown, int Alone) Show(double hz, double seconds = 3, int sharpness = 0)
    {
        var blender = new FrameBlender();
        var random = new Random(1);
        var frames = new List<FrameTime>();
        var shown = new List<double>();
        int alone = 0;
        int next = 1;
        double nextArrival = Frame;
        for (int refresh = 0; refresh * (1 / hz) < seconds; refresh++)
        {
            double now = refresh / hz;
            blender.NoteRefresh(now);
            while (nextArrival <= now)
            {
                frames.Add(new FrameTime(next * Frame, nextArrival));
                next++;
                nextArrival = next * Frame + random.NextDouble() * 0.004;
            }

            if (frames.Count == 0)
            {
                continue;
            }

            FrameTime[] kept = [.. frames.TakeLast(3)];
            FrameMix mix = blender.Advance(now, kept, sharpness);
            if (now < 1)
            {
                continue;
            }

            alone += mix.Older is null || mix.Share is 0 or 1 ? 1 : 0;
            shown.Add(mix.Older is { } older ? older + mix.Share * (mix.Newer - older) : mix.Newer);
        }

        return (shown, alone);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(75)]
    [InlineData(144)]
    public void Every_refresh_moves_on_by_the_same_time(double hz)
    {
        (List<double> shown, int alone) = Show(hz);
        double[] steps = [.. shown.Zip(shown.Skip(1), (a, b) => b - a)];
        Assert.All(steps, step => Assert.InRange(step, 1 / hz * 0.95, 1 / hz * 1.05));
        Assert.True(alone < shown.Count / 20, $"{alone} of {shown.Count} refreshes showed one frame");
    }

    [Fact]
    public void Without_blending_a_60_Hz_display_repeats_every_fifth_frame()
    {
        // What the display showed before: the newest frame at each refresh.
        double[] shown = [.. Enumerable.Range(60, 120).Select(refresh => Math.Floor(refresh / 60.0 / Frame) * Frame)];
        double[] steps = [.. shown.Zip(shown.Skip(1), (a, b) => b - a)];
        Assert.Contains(0.0, steps);
        Assert.Equal(steps.Length, steps.Count(step => step == 0 || Math.Abs(step - Frame) < 1e-9));
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(144, true)]
    [InlineData(50, false)]
    [InlineData(49.9, false)]
    [InlineData(100, false)]
    public void Automatic_blends_unless_the_display_runs_at_about_50_or_100_Hz(double hz, bool blends)
    {
        var blender = new FrameBlender();
        Assert.False(blender.Blends(FrameBlending.Automatic)); // the rate is not known yet
        for (int i = 0; i < 20; i++)
        {
            blender.NoteRefresh(i / hz);
        }

        Assert.Equal(hz, blender.RefreshRate!.Value, 3);
        Assert.Equal(blends, blender.Blends(FrameBlending.Automatic));
        Assert.True(blender.Blends(FrameBlending.On));
        Assert.False(blender.Blends(FrameBlending.Off));
    }

    [Fact]
    public void Sharpness_mixes_only_around_the_change()
    {
        Assert.Equal(0.25, FrameBlender.Shape(0.25, 0), 6);
        Assert.Equal(0, FrameBlender.Shape(0.25, 50), 6);
        Assert.Equal(0.5, FrameBlender.Shape(0.5, 50), 6);
        Assert.Equal(0.8, FrameBlender.Shape(0.65, 50), 6);
        Assert.Equal(1, FrameBlender.Shape(0.8, 50), 6);
        Assert.Equal(1, FrameBlender.Shape(0.51, 100), 6);
    }

    [Fact]
    public void A_stopped_machine_shows_its_newest_frame()
    {
        var blender = new FrameBlender();
        FrameTime[] frames = [new(1 * Frame, 1 * Frame), new(2 * Frame, 2 * Frame), new(3 * Frame, 3 * Frame)];
        FrameMix mix = default;
        for (int refresh = 0; refresh < 30; refresh++)
        {
            mix = blender.Advance(3 * Frame + refresh / 60.0, frames, 0);
        }

        Assert.Equal(new FrameMix(3 * Frame, null, 1), mix);
        Assert.True(blender.IsAtNewest(3 * Frame));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Frames_are_mixed_in_light(bool useShaders)
    {
        static SKImage Fill(SKColor color)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(8, 4, SKColorType.Bgra8888, SKAlphaType.Opaque));
            bitmap.Erase(color);
            return SKImage.FromBitmap(bitmap);
        }

        using SKImage white = Fill(SKColors.White);
        using SKImage black = Fill(SKColors.Black);
        using var screen = new SKBitmap(new SKImageInfo(16, 8, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(screen))
        {
            PictureRenderer.Draw(canvas, white, new SKSize(16, 8), new SKSize(1, 1), PictureSettings.Default with { Style = PictureStyle.Sharp },
                useShaders, black, 0.5f);
        }

        // Half the light of white is brighter than half the value; without a graphics card the values are mixed.
        Assert.InRange(screen.GetPixel(8, 4).Red, useShaders ? 175 : 125, useShaders ? 185 : 130);
    }
}
