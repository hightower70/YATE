namespace YATE.AvaloniaHost.Platform;

public enum PictureStyle
{
    Sharp,
    ScanLines,
    Crt,
    PalTv,
    BlackAndWhiteTv
}

/// <summary>How the picture of the TVC is shown. Strengths go from 0 to 100.</summary>
/// <param name="ScanLines">How dark the lower half of every line is, with <see cref="PictureStyle.ScanLines"/>.</param>
/// <param name="CrtScanLines">How thin the lines are on the CRT; the TVs use the CRT's tube.</param>
/// <param name="Blending">Whether the two frames around each refresh of the display are mixed.</param>
/// <param name="BlendSharpness">0 mixes all the way from one frame to the next, higher values only around the change; up to 90.</param>
/// <param name="LumaBandwidth">The TV's luma path, in tenths of a MHz: 20 to 60.</param>
/// <param name="ChromaBandwidth">The colour TV's U and V, in tenths of a MHz: 6 to 25.</param>
/// <param name="Saturation">The colour TV's colour, in percent: 0 to 200.</param>
/// <param name="DelayLine">The PAL delay line averages each line's colour with the line before.</param>
/// <param name="PhaseError">Degrees the colour TV's subcarrier is off, -45 to 45: hue bars without the delay line.</param>
public sealed record PictureSettings(PictureStyle Style, int ScanLines, int CrtScanLines, int Glow, int Stripes, int Curve,
    FrameBlending Blending = FrameBlending.Automatic, int BlendSharpness = 50, int LumaBandwidth = 35, int ChromaBandwidth = 13,
    int Saturation = 100, bool DelayLine = true, int PhaseError = 0)
{
    public static PictureSettings Default { get; } = new(PictureStyle.ScanLines, 25, 75, 30, 30, 25);

    /// <summary>The picture goes through the TV's signal path.</summary>
    public bool IsTv => Style is PictureStyle.PalTv or PictureStyle.BlackAndWhiteTv;
}
