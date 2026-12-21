using System;

namespace YATE.Core.Emulation;

/// <summary>
/// An expansion-provided graphics overlay that is composited on top of the TVC image. The card (e.g.
/// TVC256k++) draws a fixed-size image with per-pixel transparency; the video renderer scales it to
/// the visible screen rectangle and blends it over the TVC frame.
/// <para>
/// The renderer keeps three buffers: the TVC background frame, this overlay, and the composited final
/// frame shown to the host. The final frame is only recomposited when the background changed or when
/// <see cref="Refresh"/> reports the overlay changed, so a static scene costs nothing.
/// </para>
/// </summary>
public interface IPortableTvcVideoOverlay
{
    /// <summary>Overlay width in overlay pixels (e.g. 256).</summary>
    int Width { get; }

    /// <summary>Overlay height in overlay pixels (e.g. 240).</summary>
    int Height { get; }

    /// <summary>
    /// Whether the overlay always fills the picture. Otherwise its pixels are those of a TVC picture with
    /// 512 of them in a line, from the top left corner on, and what does not fit is cut off.
    /// </summary>
    bool IsScaled => true;

    /// <summary>
    /// Called when the beam starts a line, also outside the picture. The first line of the picture is 0, those
    /// before it are negative. The first line of the frame is where the vertical sync starts.
    /// </summary>
    void StartRasterLine(int line, bool isFirstOfFrame)
    {
    }

    /// <summary>
    /// Called as the TVC raster passes each overlay line, in top-to-bottom order, while the CPU runs.
    /// The overlay renders that one line using the card's <em>current</em> register state, so a program
    /// that changes the video mode / scroll mid-frame (a raster split, e.g. bitmap on top and a text
    /// scroller at the bottom) is reproduced faithfully rather than collapsed to a single whole-frame
    /// mode. <paramref name="overlayLine"/> is 0-based in the range [0, <see cref="Height"/>).
    /// The composited result is only read at <see cref="Refresh"/> (end of frame).
    /// </summary>
    void RenderScanline(int overlayLine);

    /// <summary>
    /// Called once per rendered frame, after all <see cref="RenderScanline"/> calls. The overlay
    /// composites its accumulated line buffer (sprites, border, collisions) and returns <c>true</c>
    /// when the contents differ from the previous frame, so the renderer knows whether the final frame
    /// must be recomposited.
    /// </summary>
    bool Refresh();

    /// <summary>
    /// The overlay pixels, length <see cref="Width"/> * <see cref="Height"/>, in the host Bgr32 format
    /// (0xAARRGGBB). An alpha byte of 0 marks a transparent pixel through which the TVC image shows;
    /// any other alpha marks an opaque overlay pixel.
    /// </summary>
    ReadOnlySpan<int> Pixels { get; }
}
