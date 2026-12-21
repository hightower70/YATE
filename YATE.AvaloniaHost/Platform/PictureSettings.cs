namespace YATE.AvaloniaHost.Platform;

public enum PictureStyle
{
    Sharp,
    ScanLines,
    Crt
}

/// <summary>How the picture of the TVC is shown. All strengths go from 0 to 100.</summary>
/// <param name="ScanLines">How dark the lower half of every line is, with <see cref="PictureStyle.ScanLines"/>.</param>
/// <param name="CrtScanLines">How thin the lines are on the CRT.</param>
/// <param name="Blending">Whether the two frames around each refresh of the display are mixed.</param>
/// <param name="BlendSharpness">0 mixes all the way from one frame to the next, higher values only around the change; up to 90.</param>
public sealed record PictureSettings(PictureStyle Style, int ScanLines, int CrtScanLines, int Glow, int Stripes, int Curve,
    FrameBlending Blending = FrameBlending.Automatic, int BlendSharpness = 50)
{
    public static PictureSettings Default { get; } = new(PictureStyle.ScanLines, 25, 75, 30, 30, 25);
}
