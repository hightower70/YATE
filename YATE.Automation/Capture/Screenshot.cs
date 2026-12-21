using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.Automation.Capture;

/// <summary>The picture without the doubled, dimmed lines of the display: 640 x 288 pixels, border included.</summary>
public sealed class Screenshot
{
    public const int Width = PortableTvcVideo.Width;
    public const int Height = PortableTvcVideo.Height / 2;

    private static readonly string[] ColorNames =
    [
        "black", "dark blue", "dark red", "dark magenta", "dark green", "dark cyan", "dark yellow", "grey",
        "black (bright)", "blue", "red", "magenta", "green", "cyan", "yellow", "white"
    ];

    private readonly int[] _pixels;

    private Screenshot(int[] pixels, string description)
    {
        _pixels = pixels;
        Description = description;
    }

    /// <summary>Video mode, palette and border.</summary>
    public string Description { get; }

    public ReadOnlySpan<int> Pixels => _pixels;

    /// <summary>
    /// Between two frames this is the last frame as the raster drew it. In the middle of a frame, as after a
    /// breakpoint, it is what the video memory shows now.
    /// </summary>
    public static Screenshot Take(PortableTvcCore core)
    {
        HostVideoFrame frame = core.IsFrameBoundary ? core.Video.GetCompletedFrame() : core.RenderFrame();
        var pixels = new int[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            Array.Copy(frame.Int32Pixels, 2 * y * Width, pixels, y * Width, Width);
        }

        return new Screenshot(pixels, Describe(core.Video));
    }

    public byte[] ToPng() => PngWriter.Write(_pixels, Width, Height);

    /// <summary>With every line twice, as high as the display.</summary>
    public byte[] ToPngAsDisplayed()
    {
        var pixels = new int[2 * _pixels.Length];
        for (int y = 0; y < 2 * Height; y++)
        {
            Array.Copy(_pixels, y / 2 * Width, pixels, y * Width, Width);
        }

        return PngWriter.Write(pixels, Width, 2 * Height);
    }

    /// <summary>Says in words where this picture differs from an earlier one.</summary>
    public string DescribeChanges(Screenshot? earlier)
    {
        if (earlier is null)
        {
            return "This is the first screenshot.";
        }

        int count = 0;
        int left = Width, top = Height, right = -1, bottom = -1;
        for (int i = 0; i < _pixels.Length; i++)
        {
            if (_pixels[i] != earlier._pixels[i])
            {
                count++;
                left = Math.Min(left, i % Width);
                right = Math.Max(right, i % Width);
                top = Math.Min(top, i / Width);
                bottom = i / Width;
            }
        }

        return count == 0
            ? "Nothing has changed since the last screenshot."
            : $"Since the last screenshot {count} pixels ({100.0 * count / _pixels.Length:0.#} %) have changed, all inside x {left}-{right}, y {top}-{bottom}.";
    }

    private static string Describe(PortableTvcVideo video)
    {
        string mode = (video.GraphicsModePort & 3) switch
        {
            0 => "GRAPHICS 2 (512 x 240, 2 colours)",
            1 => "GRAPHICS 4 (256 x 240, 4 colours)",
            _ => "GRAPHICS 16 (128 x 240, 16 colours)"
        };
        var palette = new List<string>();
        for (int i = 0; i < ((video.GraphicsModePort & 3) switch { 0 => 2, 1 => 4, _ => 0 }); i++)
        {
            palette.Add($"{i} = {PaletteColorName(video.PalettePorts[i])}");
        }

        string paletteText = palette.Count > 0 ? $" Palette: {string.Join(", ", palette)}." : string.Empty;

        return $"{mode}.{paletteText} Border: {BorderColorName(video.BorderColorPort)}.";
    }

    /// <summary>Palette ports hold the colour as 0 I 0 G 0 R 0 B.</summary>
    private static string PaletteColorName(byte value) =>
        ColorNames[(value & 1) | (value & 4) >> 1 | (value & 0x10) >> 2 | (value & 0x40) >> 3];

    /// <summary>The border port holds the same bits one place higher.</summary>
    private static string BorderColorName(byte value) => PaletteColorName((byte)(value >> 1));
}
