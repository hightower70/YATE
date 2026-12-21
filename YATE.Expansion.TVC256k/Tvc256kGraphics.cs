using System;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// The card's $C0 REG_FUNCTION_EXECUTE functions for drawing, text, memory and calculations, as in firmware v0.25
/// (tvc-routines.c by dikdom, MIT licence), including what looks odd there. The functions read their parameters from the
/// memory of the card and plot into the target bitmap in fast RAM (the displayed bitmap when $C7 = 0xFF, else
/// $C7 * 0x8000). Pixels are 4-bit IRGB, high nibble = left; colour 8 is transparent.
/// </summary>
internal sealed class Tvc256kGraphics : IPortableTvcState
{
    private const int ScreenWidth = 256;
    private const int RowBytes = ScreenWidth / 2; // 128
    private const byte TransparentPair = 0x88;     // two transparent (colour 8) pixels
    private const byte TransparentColor = 0x08;
    private const int TextBaseMask = 0xFFFF;       // most text functions reach only the first 64 KB

    private readonly Tvc256kMemory _memory;
    private readonly Tvc256kVideo _video;

    private byte _penColor;
    private byte _functionBitmapBase = 0xFF; // default: draw to the displayed bitmap
    private int _targetBase;

    // Text cursor + colour for the $C0 text functions.
    private int _textPosX;
    private int _textPosY;
    private byte _textColor = 0x0F;

    // ZX7 bit-stream reader state (source, absolute address).
    private byte[] _zxSource = Array.Empty<byte>();
    private int _zxSourceIndex;
    private int _zxBitMask;
    private int _zxBitValue;

    private const int TextColumns = 32;
    private static readonly byte[] Accents =
    {
        0xf0, 0xfc, 0xe1, 0xf6, 0xf4, 0xe5, 0xf5, 0xee, 0xfb, // small á é í ó ö ő ú ü ű
        0xeb, 0xf1, 0xe2, 0xf9, 0xf7, 0xe3, 0xf8, 0xf3, 0xf2  // capital
    };

    public Tvc256kGraphics(Tvc256kMemory memory, Tvc256kVideo video)
    {
        _memory = memory;
        _video = video;
    }

    public void RegisterInto(Tvc256kRegisterFile registers)
    {
        registers.Map(Tvc256kRegisters.REG_FUNCTION_BITMAP_BASE, _ => _functionBitmapBase, (_, value) => _functionBitmapBase = value == 0xFF ? value : (byte)(value & 0x03));
    }

    private int ScreenHeight => _video.ScreenHeight;

    public void PowerOn()
    {
        _penColor = 0;
        _functionBitmapBase = 0xFF;
        _targetBase = 0;
        _textPosX = 0;
        _textPosY = 0;
        _textColor = 0x0F;
        _zxSource = Array.Empty<byte>();
        _zxSourceIndex = 0;
        _zxBitMask = 0;
        _zxBitValue = 0;
    }

    /// <summary>The target and the position in packed data are set at the start of every function, so they are left out.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _penColor);
        archive.Sync(ref _functionBitmapBase);
        archive.Sync(ref _textPosX);
        archive.Sync(ref _textPosY);
        archive.Sync(ref _textColor);
    }

    /// <summary>
    /// Executes a graphics function code if it is one this engine owns. Returns false for codes it
    /// does not handle (so the file-system function path can try them). <paramref name="paramBase"/>
    /// is the address of the parameters in <see cref="Tvc256kMemory.Ram"/>.
    /// </summary>
    public bool TryExecute(byte code, int paramBase, out byte result)
    {
        result = 0;
        switch (code)
        {
            case 0: ClearTextScreen(); return true;
            case 1: ClearBitmap(); return true;
            case 2: PrintCharacterScreenCode(paramBase); return true;
            case 3: PrintHexByte(paramBase); return true;
            case 4: PrintHexWord(paramBase); return true;
            case 5: PrintStringScreenCode(paramBase); return true;
            case 6: PrintStringAscii(paramBase); return true;
            case 7: GetTextColor(paramBase); return true;
            case 8: SetTextColor(paramBase); return true;
            case 9: GetXy(paramBase); return true;
            case 10: SetXy(paramBase); return true;
            case 11: result = MemoryMoveShort(paramBase); return true;
            case 12: result = MemoryMoveFull(paramBase); return true;
            case 13: result = MemoryMoveFromSlow(paramBase); return true;
            case 14: result = MemoryMoveToSlow(paramBase); return true;
            case 16: result = ReplacePixelColor(paramBase); return true;
            case 17: result = MemoryMoveChunksFromBlock(paramBase); return true;
            case 18: result = MemoryMoveChunks(paramBase, sourceIncrementOffset: 10); return true;
            case 19: result = MirrorSpritePhase(paramBase); return true;
            case 20: Zx7Decompress(paramBase); return true;
            case 21: GetPenColor(paramBase); return true;
            case 22: SetPenColor(paramBase); return true;
            case 23: result = GetDotColor(paramBase); return true;
            case 24: result = SetDotColor(paramBase); return true;
            case 25: DrawLine(paramBase); return true;
            case 26: DrawRectangle(paramBase); return true;
            case 27: FillRectangle(paramBase); return true;
            case 28: result = DrawMultiLine(paramBase); return true;
            case 29: result = FloodFill(paramBase); return true;
            case 30: result = Ellipse(paramBase, fill: false); return true;
            case 31: result = Ellipse(paramBase, fill: true); return true;
            case 32: CopyImageBlock(paramBase); return true;
            case 33: CopySubImage(paramBase); return true;
            case 37: result = Tvc256kMathExpression.Evaluate(_memory, paramBase); return true;
            case 38: FillTriangle(paramBase); return true;
            case 39: FillRectangleTwoColors(paramBase); return true;
            case 40: result = FloodFillTwoColors(paramBase); return true;
            case 41: result = MemoryMoveChunks(paramBase, sourceIncrementOffset: 12); return true;
            default: return false; // 15 and 34-36 (PSRAM drive) are handled by the file system
        }
    }

    private void RefreshTargetBase()
    {
        _targetBase = _functionBitmapBase == 0xFF
            ? _video.DisplayBitmapBaseAddress
            : _functionBitmapBase * 0x8000;
    }

    // --- Parameter access ---

    private byte Param(int paramBase, int offset) => SourceByte(_memory.Ram, paramBase + offset);

    private short ParamWord(int paramBase, int offset)
    {
        return (short)(Param(paramBase, offset) | (Param(paramBase, offset + 1) << 8));
    }

    private int ParamWordUnsigned(int paramBase, int offset)
    {
        return Param(paramBase, offset) | (Param(paramBase, offset + 1) << 8);
    }

    private int Param24(int paramBase, int offset)
    {
        return Param(paramBase, offset) | (Param(paramBase, offset + 1) << 8) | (Param(paramBase, offset + 2) << 16);
    }

    /// <summary>Resolves a 24-bit source address: bit 23 selects PSRAM, the low bits are the offset.</summary>
    private (byte[] Array, int Base) ResolveSource(int sourceAddress)
    {
        bool psram = (sourceAddress & 0x800000) != 0;
        return (psram ? _memory.Psram : _memory.Ram, sourceAddress & 0x7FFFFF);
    }

    private static byte SourceByte(byte[] source, int address)
    {
        return (uint)address < (uint)source.Length ? source[address] : (byte)0;
    }

    // --- Pixel plotting (into fast RAM) ---

    private void SetPixel(int x, int y, int color)
    {
        x = (byte)x;
        y = (byte)y;
        byte[] fastRam = _memory.Ram;
        int offset = _targetBase + (y * RowBytes) + (x >> 1);
        if ((uint)offset >= (uint)fastRam.Length)
        {
            return;
        }

        fastRam[offset] = (x & 1) == 0
            ? (byte)((fastRam[offset] & 0x0F) | (color << 4)) // even pixel -> high nibble
            : (byte)((fastRam[offset] & 0xF0) | (color & 0x0F));
    }

    private byte GetPixel(int x, int y)
    {
        byte[] fastRam = _memory.Ram;
        int offset = _targetBase + (y * RowBytes) + (x >> 1);
        if ((uint)offset >= (uint)fastRam.Length)
        {
            return 0;
        }

        byte data = fastRam[offset];
        return (byte)((x & 1) == 0 ? (data >> 4) & 0x0F : data & 0x0F);
    }

    // --- Functions ---

    private void ClearBitmap()
    {
        RefreshTargetBase();
        byte[] fastRam = _memory.Ram;
        FillFast(fastRam, _targetBase, RowBytes * ScreenHeight, TransparentPair);
    }

    private void SetPenColor(int paramBase) => _penColor = (byte)(Param(paramBase, 0) & 0x0F);

    private void GetPenColor(int paramBase) => WriteFast(_memory.Ram, paramBase, _penColor);

    private byte SetDotColor(int paramBase)
    {
        int x = Param(paramBase, 0);
        int y = Param(paramBase, 1);
        if (y >= ScreenHeight)
        {
            return 1;
        }

        RefreshTargetBase();
        SetPixel(x, y, _penColor);
        return 0;
    }

    private byte GetDotColor(int paramBase)
    {
        int x = Param(paramBase, 0);
        int y = Param(paramBase, 1);
        if (y >= ScreenHeight)
        {
            return 1;
        }

        RefreshTargetBase();
        WriteFast(_memory.Ram, paramBase, GetPixel(x, y));
        return 0;
    }

    private void DrawLine(int paramBase)
    {
        RefreshTargetBase();
        DrawLineImpl(ParamWord(paramBase, 0), ParamWord(paramBase, 2), ParamWord(paramBase, 4), ParamWord(paramBase, 6));
    }

    private void DrawRectangle(int paramBase)
    {
        int x = ParamWord(paramBase, 0);
        int y = ParamWord(paramBase, 2);
        int w = Param(paramBase, 4);
        int h = Param(paramBase, 5);
        RefreshTargetBase();
        DrawEdge(y);
        DrawLineImpl(x + w, y, x + w, y + h);
        DrawEdge(y + h);
        DrawLineImpl(x, y + h, x, y);

        void DrawEdge(int edgeY)
        {
            if (edgeY >= 0 && edgeY < ScreenHeight)
            {
                DrawHorizontalLine(Math.Max(0, x), Math.Min(x + w, ScreenWidth - 1), edgeY, BothPixels(_penColor));
            }
        }
    }

    private void FillRectangle(int paramBase)
    {
        (int x, int y, int w, int h) = GetClippedRectangle(paramBase);
        RefreshTargetBase();
        for (int i = y; i < y + h; i++) // the last line of the screen is never filled
        {
            DrawHorizontalLine(x, x + w, i, BothPixels(_penColor));
        }
    }

    /// <summary>Function 39: a chequered rectangle with an outline in the pen colour.</summary>
    private void FillRectangleTwoColors(int paramBase)
    {
        (int x, int y, int w, int h) = GetClippedRectangle(paramBase);
        byte colors = Param(paramBase, 6);
        RefreshTargetBase();
        for (int i = y; i <= y + h; i++)
        {
            DrawTwoColorLine(x, x + w, i, colors);
        }

        if (_penColor != TransparentColor)
        {
            DrawRectangle(paramBase);
        }
    }

    /// <summary>The part of a rectangle on the screen. Width and height are bytes, which overflow when all of it is off the screen.</summary>
    private (int X, int Y, int W, int H) GetClippedRectangle(int paramBase)
    {
        int x = ParamWord(paramBase, 0);
        int y = ParamWord(paramBase, 2);
        byte w = Param(paramBase, 4);
        byte h = Param(paramBase, 5);
        if (x is < -255 or > 255 || y < -255 || y >= ScreenHeight || w == 0 || h == 0)
        {
            return (0, 0, 0, 0);
        }

        if (x < 0)
        {
            w = (byte)(w + x);
            x = 0;
        }

        if (y < 0)
        {
            h = (byte)(h + y);
            y = 0;
        }

        return (x, y, Math.Min((int)w, ScreenWidth - 1 - x), Math.Min((int)h, ScreenHeight - 1 - y));
    }

    /// <summary>
    /// Function 38: a chequered triangle with an outline in the pen colour. If the corners do not go round in the visible
    /// direction, it is the back of something and is not drawn.
    /// </summary>
    private void FillTriangle(int paramBase)
    {
        int x1 = ParamWord(paramBase, 0);
        int y1 = ParamWord(paramBase, 2);
        int x2 = ParamWord(paramBase, 4);
        int y2 = ParamWord(paramBase, 6);
        int x3 = ParamWord(paramBase, 8);
        int y3 = ParamWord(paramBase, 10);
        byte colors = Param(paramBase, 12);
        const int height = Tvc256kVideo.OverlayHeight; // whatever is set in $A9
        if (((x2 - x1) * (y3 - y1)) - ((y2 - y1) * (x3 - x1)) > 0)
        {
            return;
        }

        RefreshTargetBase();
        if (y1 > y2)
        {
            (x1, y1, x2, y2) = (x2, y2, x1, y1);
        }

        if (y1 > y3)
        {
            (x1, y1, x3, y3) = (x3, y3, x1, y1);
        }

        if (y2 > y3)
        {
            (x2, y2, x3, y3) = (x3, y3, x2, y2);
        }

        if (y3 < 0 || y1 >= height || y1 == y3)
        {
            return;
        }

        int longStep = ((x3 - x1) << 16) / (y3 - y1); // the edge from the top to the bottom, 16 bits are the fraction
        if (y2 > y1 && y2 > 0)
        {
            Fill(y1, Math.Min(y2, height), x1 << 16, x1 << 16, ((x2 - x1) << 16) / (y2 - y1));
        }

        if (y3 > y2 && y2 < height && y3 > 0)
        {
            Fill(y2, Math.Min(y3, height - 1) + 1, (x1 << 16) + (longStep * (y2 - y1)), x2 << 16, ((x3 - x2) << 16) / (y3 - y2));
        }

        if (_penColor != TransparentColor)
        {
            DrawLineImpl(x1, y1, x2, y2);
            DrawLineImpl(x2, y2, x3, y3);
            DrawLineImpl(x3, y3, x1, y1);
        }

        void Fill(int startY, int endY, int longX, int shortX, int shortStep)
        {
            if (startY < 0)
            {
                longX -= longStep * startY;
                shortX -= shortStep * startY;
                startY = 0;
            }

            for (int y = startY; y < endY; y++)
            {
                int from = Math.Clamp(longX >> 16, 0, ScreenWidth - 1);
                int to = Math.Clamp(shortX >> 16, 0, ScreenWidth - 1);
                DrawTwoColorLine(Math.Min(from, to), Math.Max(from, to), y, colors);
                longX += longStep;
                shortX += shortStep;
            }
        }
    }

    private byte DrawMultiLine(int paramBase)
    {
        int pointCount = Param(paramBase, 0);
        if (pointCount < 2)
        {
            return 1;
        }

        RefreshTargetBase();
        for (int i = 0; i < pointCount - 1; i++)
        {
            int x1 = ParamWord(paramBase, 1 + (i * 4));
            int y1 = ParamWord(paramBase, 3 + (i * 4));
            int x2 = ParamWord(paramBase, 5 + (i * 4));
            int y2 = ParamWord(paramBase, 7 + (i * 4));
            DrawLineImpl(x1, y1, x2, y2);
        }

        return 0;
    }

    private void DrawLineImpl(int x1, int y1, int x2, int y2)
    {
        // Bresenham. What is off the screen is left out.
        int dx = Math.Abs(x2 - x1);
        int dy = Math.Abs(y2 - y1);
        int sx = x1 < x2 ? 1 : -1;
        int sy = y1 < y2 ? 1 : -1;
        int err = dx - dy;

        while (true)
        {
            if (x1 >= 0 && x1 < ScreenWidth && y1 >= 0 && y1 < ScreenHeight)
            {
                SetPixel(x1, y1, _penColor);
            }

            if (x1 == x2 && y1 == y2)
            {
                break;
            }

            int e2 = 2 * err;
            if (e2 > -dy)
            {
                err -= dy;
                x1 += sx;
            }

            if (e2 < dx)
            {
                err += dx;
                y1 += sy;
            }
        }
    }

    private static byte BothPixels(int color) => (byte)((color << 4) | color);

    /// <summary>A line of the pattern of the two-colour functions: the colours change places from line to line.</summary>
    private void DrawTwoColorLine(int x1, int x2, int y, byte colors) =>
        DrawHorizontalLine(x1, x2, y, (y & 1) == 0 ? colors : (byte)((colors << 4) | (colors >> 4)));

    /// <param name="colors">The colours of the even (high nibble) and of the odd pixels.</param>
    private void DrawHorizontalLine(int x1, int x2, int y, byte colors)
    {
        if (x1 % 2 != 0)
        {
            SetPixel(x1, y, colors & 0x0F);
            x1++;
        }

        if (x2 % 2 == 0)
        {
            SetPixel(x2, y, colors >> 4);
            x2--;
        }

        if (x2 > x1)
        {
            FillFast(_memory.Ram, _targetBase + (y * RowBytes) + (x1 >> 1), (x2 - x1 + 1) >> 1, colors);
        }
    }

    private byte FloodFill(int paramBase) => FloodFill(paramBase, _penColor, BothPixels(_penColor));

    private byte FloodFillTwoColors(int paramBase)
    {
        byte colors = Param(paramBase, 2);

        return FloodFill(paramBase, colors & 0x0F, colors);
    }

    private byte FloodFill(int paramBase, int fillColor, byte colors)
    {
        int startX = Param(paramBase, 0);
        int startY = Param(paramBase, 1);
        if (startY >= ScreenHeight)
        {
            return 1;
        }

        RefreshTargetBase();
        byte targetColor = GetPixel(startX, startY);
        if (targetColor == fillColor)
        {
            return 0;
        }

        // With the colour of the area as the other colour, the card never stops.
        const int stackCapacity = 1024;
        const int maxSteps = 1_000_000;
        var stack = new (int X, int Y)[stackCapacity];
        int sp = 0;
        stack[sp++] = (startX, startY);

        for (int steps = 0; sp > 0; steps++)
        {
            if (steps == maxSteps)
            {
                return 2;
            }

            (int x, int y) = stack[--sp];

            int leftX = x;
            while (leftX >= 0 && GetPixel(leftX, y) == targetColor)
            {
                leftX--;
            }

            leftX++;

            int rightX = x;
            while (rightX < ScreenWidth && GetPixel(rightX, y) == targetColor)
            {
                rightX++;
            }

            rightX--;

            if (rightX >= leftX)
            {
                DrawTwoColorLine(leftX, rightX, y, colors);
            }

            // The card goes one line too far down.
            if ((y > 0 && !ScanSeed(stack, ref sp, leftX, rightX, y - 1, targetColor)) ||
                (y < ScreenHeight && !ScanSeed(stack, ref sp, leftX, rightX, y + 1, targetColor)))
            {
                return 2;
            }
        }

        return 0;
    }

    private bool ScanSeed((int X, int Y)[] stack, ref int sp, int leftX, int rightX, int y, byte targetColor)
    {
        bool inSegment = false;
        for (int i = leftX; i <= rightX; i++)
        {
            if (GetPixel(i, y) == targetColor)
            {
                if (!inSegment)
                {
                    if (sp >= stack.Length)
                    {
                        return false;
                    }

                    stack[sp++] = (i, y);
                    inSegment = true;
                }
            }
            else
            {
                inSegment = false;
            }
        }

        return true;
    }

    private byte Ellipse(int paramBase, bool fill)
    {
        int xc = ParamWord(paramBase, 0);
        int yc = ParamWord(paramBase, 2);
        int a = Param(paramBase, 4);
        int b = Param(paramBase, 5);
        RefreshTargetBase();

        long x = 0;
        long y = b;
        long a2 = (long)a * a;
        long b2 = (long)b * b;
        long twoA2 = 2 * a2;
        long twoB2 = 2 * b2;
        long dx = twoB2 * x;
        long dy = twoA2 * y;

        // Region 1
        long p = b2 - (a2 * b) + (a2 / 4);
        while (dx < dy)
        {
            PlotEllipse(xc, yc, (int)x, (int)y, fill);
            x++;
            dx += twoB2;
            if (p < 0)
            {
                p += b2 + dx;
            }
            else
            {
                y--;
                dy -= twoA2;
                p += b2 + dx - dy;
            }
        }

        // Region 2
        p = (b2 * ((x * x) + x)) + (b2 / 4) + (a2 * (y - 1) * (y - 1)) - (a2 * b2);
        while (y >= 0)
        {
            PlotEllipse(xc, yc, (int)x, (int)y, fill);
            y--;
            dy -= twoA2;
            if (p > 0)
            {
                p += a2 - dy;
            }
            else
            {
                x++;
                dx += twoB2;
                p += a2 - dy + dx;
            }
        }

        return 0;
    }

    private void PlotEllipse(int xc, int yc, int x, int y, bool fill)
    {
        if (fill)
        {
            if (xc - x > ScreenWidth || xc + x < 0 || yc - y > ScreenHeight || yc + y < 0)
            {
                return;
            }

            int leftX = Math.Max(xc - x, 0);
            int rightX = Math.Min(xc + x, ScreenWidth - 1);
            int topY = yc >= y ? yc - y : 0;
            int bottomY = yc + y < ScreenHeight ? yc + y : ScreenHeight - 1;
            DrawHorizontalLine(leftX, rightX, topY, BothPixels(_penColor));
            DrawHorizontalLine(leftX, rightX, bottomY, BothPixels(_penColor));
            return;
        }

        PlotEllipsePixel(xc + x, yc + y);
        PlotEllipsePixel(xc - x, yc + y);
        PlotEllipsePixel(xc + x, yc - y);
        PlotEllipsePixel(xc - x, yc - y);
    }

    private void PlotEllipsePixel(int x, int y)
    {
        if (x >= 0 && x < ScreenWidth && y >= 0 && y < ScreenHeight)
        {
            SetPixel(x, y, _penColor);
        }
    }

    /// <summary>
    /// Function $10 (16): replaces one colour with another in a fast-RAM block, per nibble, for 16-colour
    /// bitmap/sprite/font data. Operates directly on fast RAM (absolute address), not the draw target.
    /// </summary>
    private byte ReplacePixelColor(int paramBase)
    {
        int startAddress = Param24(paramBase, 0);
        int length = Param24(paramBase, 3);
        int colorFrom = Param(paramBase, 6) & 0x0F;
        int colorTo = Param(paramBase, 7) & 0x0F;

        byte[] fastRam = _memory.Ram;
        if (startAddress + length > Tvc256kMemory.FastRamSize)
        {
            return 1;
        }

        for (int i = 0; i < length; i++)
        {
            byte pixel = fastRam[startAddress + i];
            if ((pixel & 0x0F) == colorFrom)
            {
                pixel = (byte)((pixel & 0xF0) | colorTo);
            }

            if ((pixel >> 4) == colorFrom)
            {
                pixel = (byte)((pixel & 0x0F) | (colorTo << 4));
            }

            fastRam[startAddress + i] = pixel;
        }

        return 0;
    }

    /// <summary>
    /// Function $20 (32): copies a source image onto the draw target, skipping transparent (colour 8)
    /// source pixels. Source rows are byte-padded; the source may be fast RAM or PSRAM (bit 23).
    /// </summary>
    private void CopyImageBlock(int paramBase)
    {
        int destX = ParamWord(paramBase, 0);
        int destY = ParamWord(paramBase, 2);
        int width = Param(paramBase, 4);
        int height = Param(paramBase, 5);
        if (width == 0 || height == 0)
        {
            return;
        }

        (byte[] source, int sourceBase) = ResolveSource(Param24(paramBase, 6));
        RefreshTargetBase();

        int rowBytes = ((width - 1) >> 1) + 1;
        for (int y = Math.Max(0, -destY); y < height; y++)
        {
            if (destY + y >= ScreenHeight)
            {
                break;
            }

            int rowOffset = sourceBase + (y * rowBytes);
            for (int x = Math.Max(0, -destX); x < width; x++)
            {
                if (destX + x >= ScreenWidth)
                {
                    break;
                }

                byte data = SourceByte(source, rowOffset + (x >> 1));
                int color = (x & 1) == 0 ? (data >> 4) & 0x0F : data & 0x0F;
                if (color != 0x08)
                {
                    SetPixel(destX + x, destY + y, (byte)color);
                }
            }
        }
    }

    /// <summary>
    /// Function $21 (33): copies a sub-rectangle of a source image onto the draw target. Pixels outside
    /// the source use defColor (low nibble of opts); when the high nibble of opts is non-zero,
    /// transparent (colour 8) pixels are skipped instead of overwriting the destination.
    /// </summary>
    private void CopySubImage(int paramBase)
    {
        int destX = ParamWord(paramBase, 0);
        int destY = ParamWord(paramBase, 2);
        int destWidth = Param(paramBase, 4);
        int destHeight = Param(paramBase, 5);
        int srcX = ParamWord(paramBase, 6);
        int srcY = ParamWord(paramBase, 8);
        int srcWidth = ParamWordUnsigned(paramBase, 10);
        int srcHeight = ParamWordUnsigned(paramBase, 12);
        byte options = Param(paramBase, 17);
        int defColor = options & 0x0F;
        bool skipTransparent = (options & 0xF0) != 0;
        if (srcWidth == 0 || srcHeight == 0 || destWidth == 0 || destHeight == 0)
        {
            return;
        }

        (byte[] source, int sourceBase) = ResolveSource(Param24(paramBase, 14));
        RefreshTargetBase();

        int rowBytes = ((srcWidth - 1) >> 1) + 1;
        for (int dy = 0; dy < destHeight; dy++)
        {
            int sy = srcY + dy;
            if (destY + dy < 0)
            {
                continue;
            }

            if (destY + dy >= ScreenHeight)
            {
                break;
            }

            int rowOffset = sourceBase + (sy * rowBytes);
            for (int dx = 0; dx < destWidth; dx++)
            {
                int sx = srcX + dx;
                if (destX + dx < 0)
                {
                    continue;
                }

                if (destX + dx > ScreenWidth - 1)
                {
                    break;
                }

                int color;
                if (sy < 0 || sy >= srcHeight || sx < 0 || sx >= srcWidth)
                {
                    color = defColor;
                }
                else
                {
                    byte data = SourceByte(source, rowOffset + (sx >> 1));
                    color = (sx & 1) == 0 ? (data >> 4) & 0x0F : data & 0x0F;
                }

                if (!(skipTransparent && color == 0x08))
                {
                    SetPixel(destX + dx, destY + dy, (byte)color);
                }
            }
        }
    }

    // --- Text functions ($C0 fns 0, 2-10) ---

    private int TextRowCount => ScreenHeight / 8;

    private void ClearTextScreen()
    {
        byte[] ram = _memory.Ram;
        int count = TextColumns * ScreenHeight / 8;
        FillFast(ram, _video.ScreenRamBaseAddress, count, 0x20); // space
        FillFast(ram, _video.ColorRamBaseAddress, count, _textColor);
        _textPosX = 0;
        _textPosY = 0;
    }

    private void PrintCharScreenCode(byte ch)
    {
        byte[] ram = _memory.Ram;
        int cell = (_textPosY * TextColumns) + _textPosX;
        WriteFast(ram, (_video.ScreenRamBaseAddress & TextBaseMask) + cell, ch);
        WriteFast(ram, (_video.ColorRamBaseAddress & TextBaseMask) + cell, _textColor);
        _textPosX++;
        if (_textPosX >= TextColumns)
        {
            _textPosX = 0;
            _textPosY++;
            if (_textPosY >= TextRowCount)
            {
                ScrollTextUp();
                _textPosY--;
            }
        }
    }

    private void ScrollTextUp()
    {
        byte[] ram = _memory.Ram;
        int rows = TextRowCount;
        int lastRow = (rows - 1) * TextColumns;
        ScrollRegion(ram, _video.ScreenRamBaseAddress & TextBaseMask, rows, lastRow, 0x20);
        ScrollRegion(ram, _video.ColorRamBaseAddress & TextBaseMask, rows, lastRow, _textColor);
    }

    private static void ScrollRegion(byte[] ram, int baseAddress, int rows, int lastRow, byte fill)
    {
        SafeCopy(ram, baseAddress + TextColumns, ram, baseAddress, TextColumns * (rows - 1));
        FillFast(ram, baseAddress + lastRow, TextColumns, fill);
    }

    private void PrintHexDigit(int digit)
    {
        PrintCharScreenCode(digit < 10 ? (byte)('0' + digit) : (byte)(1 + (digit - 10)));
    }

    private void PrintCharacterScreenCode(int paramBase) => PrintCharScreenCode(Param(paramBase, 0));

    private void PrintHexByte(int paramBase)
    {
        int value = Param(paramBase, 0);
        PrintHexDigit((value >> 4) & 0x0F);
        PrintHexDigit(value & 0x0F);
    }

    private void PrintHexWord(int paramBase)
    {
        int value = ParamWordUnsigned(paramBase, 0);
        PrintHexDigit((value >> 12) & 0x0F);
        PrintHexDigit((value >> 8) & 0x0F);
        PrintHexDigit((value >> 4) & 0x0F);
        PrintHexDigit(value & 0x0F);
    }

    private void PrintStringScreenCode(int paramBase)
    {
        for (int i = 0; ; i++)
        {
            byte ch = Param(paramBase, i);
            if (ch == 0)
            {
                break;
            }

            PrintCharScreenCode(ch);
        }
    }

    /// <summary>Switches to an empty text screen with white text.</summary>
    /// <returns>The video mode until now.</returns>
    public byte ShowTextScreen()
    {
        byte videoMode = _video.VideoMode;
        _textColor = 0x0F;
        ClearTextScreen();
        _video.VideoMode = 1;

        return videoMode;
    }

    public void SetVideoMode(byte value) => _video.VideoMode = value;

    public void PrintAscii(string text) => PrintStringAscii(i => i < text.Length ? (byte)text[i] : (byte)0);

    private void PrintStringAscii(int paramBase) => PrintStringAscii(i => Param(paramBase, i));

    private void PrintStringAscii(Func<int, byte> getCharacter)
    {
        for (int i = 0; ; i++)
        {
            byte ch = getCharacter(i);
            if (ch == 0)
            {
                break;
            }

            if (ch >= 'A' && ch <= ']')
            {
                PrintCharScreenCode((byte)(ch - 'A' + 1));
            }
            else if (ch >= 'a' && ch <= 'z')
            {
                PrintCharScreenCode((byte)(ch - 'a' + 0x81));
            }
            else if (ch >= 32 && ch <= 64)
            {
                PrintCharScreenCode(ch);
            }
            else if (ch == '_')
            {
                PrintCharScreenCode(0x52);
            }
            else if (ch == '^')
            {
                PrintCharScreenCode(0x1E);
            }
            else if (ch == '~')
            {
                PrintCharScreenCode(0x1F);
            }
            else if (ch == 0x0A) // LF
            {
                _textPosY++;
                if (_textPosY >= TextRowCount)
                {
                    ScrollTextUp();
                    _textPosY--;
                }
            }
            else if (ch == 0x0D) // CR
            {
                _textPosX = 0;
            }
            else if (ch == 0x04) // cursor right
            {
                _textPosX++;
                if (_textPosX > 31)
                {
                    _textPosX = 0;
                    _textPosY++;
                    if (_textPosY >= TextRowCount)
                    {
                        _textPosY--;
                        _textPosX = 31;
                    }
                }
            }
            else if (ch == 0x13) // cursor left
            {
                _textPosX--;
                if (_textPosX < 0)
                {
                    _textPosX = 31;
                    _textPosY--;
                    if (_textPosY < 0)
                    {
                        _textPosY = 0;
                        _textPosX = 0;
                    }
                }
            }
            else if (ch == 0x05) // cursor up
            {
                _textPosY--;
                if (_textPosY < 0)
                {
                    _textPosY = 0;
                }
            }
            else if (ch == 0x18) // cursor down
            {
                _textPosY++;
                if (_textPosY >= TextRowCount)
                {
                    _textPosY--;
                }
            }
            else if (ch >= 0x90 && ch <= 0x98)
            {
                PrintCharScreenCode(Accents[ch - 0x90]);
            }
            else if (ch >= 0x80 && ch <= 0x88)
            {
                PrintCharScreenCode(Accents[ch - 0x80 + 9]);
            }
            else if (ch >= 0xA0 && ch < 0xE0)
            {
                PrintCharScreenCode((byte)(ch - 0xA0 + 0x40));
            }
            else if (ch >= 0xF0)
            {
                _textColor = (byte)(ch - 0xF0);
            }
            else
            {
                PrintCharScreenCode((byte)'?');
            }
        }
    }

    private void GetTextColor(int paramBase) => WriteFast(_memory.Ram, paramBase, _textColor);

    private void SetTextColor(int paramBase) => _textColor = (byte)(Param(paramBase, 0) & 0x0F);

    private void GetXy(int paramBase)
    {
        WriteFast(_memory.Ram, paramBase, (byte)_textPosX);
        WriteFast(_memory.Ram, paramBase + 1, (byte)_textPosY);
    }

    private void SetXy(int paramBase)
    {
        int x = Param(paramBase, 0);
        int y = Param(paramBase, 1);
        if (x != 255)
        {
            _textPosX = Math.Min(x, 31);
        }

        if (y != 255)
        {
            _textPosY = Math.Min(y, 29);
        }
    }

    // --- Memory move functions ($C0 fns 11-14, 17, 18) ---

    private byte MemoryMoveShort(int paramBase)
    {
        int memoryBlock = Param(paramBase, 0);
        int destination = ParamWordUnsigned(paramBase, 1);
        int source = ParamWordUnsigned(paramBase, 3);
        int length = ParamWordUnsigned(paramBase, 5);
        if (source == destination || length == 0)
        {
            return 0;
        }

        if (memoryBlock > 0x11)
        {
            return 1;
        }

        if (source + length > Tvc256kMemory.PageSize || destination + length > Tvc256kMemory.PageSize)
        {
            return 2;
        }

        byte[] ram = _memory.Ram;
        SafeCopy(ram, (memoryBlock * Tvc256kMemory.PageSize) + source, ram, (memoryBlock * Tvc256kMemory.PageSize) + destination, length);
        return 0;
    }

    private byte MemoryMoveFull(int paramBase)
    {
        int destination = Param24(paramBase, 0);
        int source = Param24(paramBase, 3);
        int length = Param24(paramBase, 6);
        if (source + length > Tvc256kMemory.FastRamSize || destination + length > Tvc256kMemory.FastRamSize)
        {
            return 1;
        }

        SafeCopy(_memory.Ram, source, _memory.Ram, destination, length);
        return 0;
    }

    private byte MemoryMoveFromSlow(int paramBase)
    {
        int destination = Param24(paramBase, 0);
        int source = Param24(paramBase, 3);
        int length = Param24(paramBase, 6);
        if (source + length > Tvc256kMemory.PsramSize || destination + length > Tvc256kMemory.FastRamSize)
        {
            return 1;
        }

        SafeCopy(_memory.Psram, source, _memory.Ram, destination, length);
        return 0;
    }

    private byte MemoryMoveToSlow(int paramBase)
    {
        int destination = Param24(paramBase, 0);
        int source = Param24(paramBase, 3);
        int length = Param24(paramBase, 6);
        if (source + length > Tvc256kMemory.FastRamSize || destination + length > Tvc256kMemory.PsramSize)
        {
            return 1;
        }

        SafeCopy(_memory.Ram, source, _memory.Psram, destination, length);
        return 0;
    }

    private byte MemoryMoveChunksFromBlock(int paramBase)
    {
        int destination = Param24(paramBase, 0);
        int source = Param24(paramBase, 3);
        int chunkSize = ParamWordUnsigned(paramBase, 6);
        int count = ParamWordUnsigned(paramBase, 8);
        int increment = ParamWordUnsigned(paramBase, 10);
        bool sourceInPsram = (source & 0x800000) != 0;
        source &= 0x7FFFFF;
        if (chunkSize == 0 || increment == 0 || count == 0)
        {
            return 1;
        }

        if (destination + chunkSize + ((long)(count - 1) * increment) > Tvc256kMemory.FastRamSize)
        {
            return 2;
        }

        long sourceEnd = source + ((long)chunkSize * count);
        if ((sourceInPsram && sourceEnd > Tvc256kMemory.PsramSize) || (!sourceInPsram && sourceEnd > Tvc256kMemory.FastRamSize))
        {
            return 3;
        }

        byte[] sourceArray = sourceInPsram ? _memory.Psram : _memory.Ram;
        for (int i = 0; i < count; i++)
        {
            SafeCopy(sourceArray, source, _memory.Ram, destination, chunkSize);
            destination += increment;
            source += chunkSize;
        }

        return 0;
    }

    /// <param name="sourceIncrementOffset">Where the increment of the source is. Function 18 has only one, for both.</param>
    private byte MemoryMoveChunks(int paramBase, int sourceIncrementOffset)
    {
        int destination = Param24(paramBase, 0);
        int source = Param24(paramBase, 3);
        int chunkSize = ParamWordUnsigned(paramBase, 6);
        int count = ParamWordUnsigned(paramBase, 8);
        int increment = ParamWordUnsigned(paramBase, 10);
        int sourceIncrement = ParamWordUnsigned(paramBase, sourceIncrementOffset);
        bool sourceInPsram = (source & 0x800000) != 0;
        source &= 0x7FFFFF;
        if (chunkSize == 0 || (increment == 0 && sourceIncrement == 0) || count == 0)
        {
            return 1;
        }

        if (destination + chunkSize + ((long)(count - 1) * increment) > Tvc256kMemory.FastRamSize)
        {
            return 2;
        }

        long sourceSpan = source + chunkSize + ((long)(count - 1) * sourceIncrement);
        if ((sourceInPsram && sourceSpan > Tvc256kMemory.PsramSize) || (!sourceInPsram && sourceSpan > Tvc256kMemory.FastRamSize))
        {
            return 3;
        }

        if (sourceInPsram)
        {
            for (int i = 0; i < count; i++)
            {
                SafeCopy(_memory.Psram, source, _memory.Ram, destination, chunkSize);
                destination += increment;
                source += sourceIncrement;
            }
        }
        else if (destination < sourceSpan && destination > source)
        {
            // Overlap in fast RAM: copy backwards.
            destination += (count - 1) * increment;
            source += (count - 1) * sourceIncrement;
            for (int i = count - 1; i >= 0; i--)
            {
                SafeCopy(_memory.Ram, source, _memory.Ram, destination, chunkSize);
                destination -= increment;
                source -= sourceIncrement;
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                SafeCopy(_memory.Ram, source, _memory.Ram, destination, chunkSize);
                destination += increment;
                source += sourceIncrement;
            }
        }

        return 0;
    }

    // --- Sprite mirror ($C0 fn 19) ---

    private byte MirrorSpritePhase(int paramBase)
    {
        int phaseAddress = Param24(paramBase, 0) & 0xFFFFF;
        int phaseCount = Param(paramBase, 3);
        int colorMode = Param(paramBase, 4);
        int flipMode = Param(paramBase, 5);
        if (phaseCount == 0)
        {
            return 0;
        }

        int phaseSize = colorMode != 0 ? 256 : 64;
        if (phaseAddress + (phaseCount * phaseSize) - (colorMode != 0 ? 3 : 0) > Tvc256kMemory.FastRamSize)
        {
            return 1;
        }

        byte[] ram = _memory.Ram;
        for (int i = 0; i < phaseCount; i++)
        {
            int phaseBase = phaseAddress + (i * phaseSize);
            if (colorMode == 0)
            {
                if (flipMode == 0)
                {
                    for (int j = 0; j < 21; j++)
                    {
                        int b = phaseBase + (j * 3);
                        byte left = Reverse8(ram[b + 2]);
                        byte right = Reverse8(ram[b]);
                        ram[b + 1] = Reverse8(ram[b + 1]);
                        ram[b] = left;
                        ram[b + 2] = right;
                    }
                }
                else
                {
                    for (int j = 0; j < 10; j++)
                    {
                        SwapBytes(ram, phaseBase + (j * 3), phaseBase + ((20 - j) * 3), 3);
                    }
                }
            }
            else if (flipMode == 0)
            {
                for (int j = 0; j < 21; j++)
                {
                    int b = phaseBase + (j * 12);
                    for (int k = 0; k < 6; k++)
                    {
                        byte left = ReverseNibbles(ram[b + (11 - k)]);
                        byte right = ReverseNibbles(ram[b + k]);
                        ram[b + k] = left;
                        ram[b + (11 - k)] = right;
                    }
                }
            }
            else
            {
                for (int j = 0; j < 10; j++)
                {
                    SwapBytes(ram, phaseBase + (j * 12), phaseBase + ((20 - j) * 12), 12);
                }
            }
        }

        return 0;
    }

    // --- ZX7 decompression ($C0 fn 20) ---

    private void Zx7Decompress(int paramBase)
    {
        int destOffset = Param24(paramBase, 0);
        int sourceOffset = Param24(paramBase, 3);
        (byte[] source, int sourceBase) = ResolveSource(sourceOffset);
        (byte[] dest, int destBase) = ResolveSource(destOffset);

        int size = DecompressZx7(source, sourceBase, dest, destBase);

        WriteFast(_memory.Ram, paramBase + 6, (byte)(size & 0xFF));
        WriteFast(_memory.Ram, paramBase + 7, (byte)((size >> 8) & 0xFF));
        WriteFast(_memory.Ram, paramBase + 8, (byte)((size >> 16) & 0xFF));
        WriteFast(_memory.Ram, paramBase + 9, (byte)((size >> 24) & 0xFF));
    }

    private int DecompressZx7(byte[] source, int sourceBase, byte[] dest, int destBase)
    {
        _zxSource = source;
        _zxSourceIndex = sourceBase;
        _zxBitMask = 0;
        _zxBitValue = 0;

        int outIndex = destBase;
        WriteFast(dest, outIndex++, ZxReadByte()); // first byte is always literal

        while (_zxSourceIndex <= source.Length) // damaged data may have no end marker
        {
            if (!ZxReadBit())
            {
                WriteFast(dest, outIndex++, ZxReadByte());
                continue;
            }

            int length = ZxReadElias();
            if (length < 0)
            {
                break; // end marker
            }

            length++; // the encoder stored length-1
            int offset = ZxReadOffset();
            for (int i = 0; i < length; i++)
            {
                byte value = (uint)(outIndex - offset) < (uint)dest.Length ? dest[outIndex - offset] : (byte)0;
                WriteFast(dest, outIndex++, value);
            }
        }

        return outIndex - destBase;
    }

    private byte ZxReadByte()
    {
        int index = _zxSourceIndex++; // goes past the end of the memory, which ends the decompression

        return (uint)index < (uint)_zxSource.Length ? _zxSource[index] : (byte)0;
    }

    private bool ZxReadBit()
    {
        if (_zxBitMask == 0)
        {
            _zxBitMask = 0x80;
            _zxBitValue = ZxReadByte();
        }

        bool bit = (_zxBitValue & _zxBitMask) != 0;
        _zxBitMask >>= 1;
        return bit;
    }

    private int ZxReadElias()
    {
        int zeros = 0;
        while (!ZxReadBit())
        {
            zeros++;
            if (zeros > 15)
            {
                return -1; // end marker (16 leading zeros)
            }
        }

        int value = 1;
        for (int i = 0; i < zeros; i++)
        {
            value = (value << 1) | (ZxReadBit() ? 1 : 0);
        }

        return value;
    }

    private int ZxReadOffset()
    {
        int b = ZxReadByte();
        if ((b & 0x80) == 0)
        {
            return b + 1;
        }

        int high = 0;
        for (int k = 0; k < 4; k++)
        {
            high = (high << 1) | (ZxReadBit() ? 1 : 0);
        }

        return ((b & 0x7F) | (high << 7)) + 128 + 1;
    }

    // --- Shared helpers ---

    private static void WriteFast(byte[] ram, int address, byte value)
    {
        if ((uint)address < (uint)ram.Length)
        {
            ram[address] = value;
        }
    }

    private static void FillFast(byte[] ram, int address, int count, byte value)
    {
        count = Math.Min(count, ram.Length - address);
        if (address >= 0 && count > 0)
        {
            Array.Fill(ram, value, address, count);
        }
    }

    private static void SafeCopy(byte[] source, int sourceIndex, byte[] destination, int destinationIndex, int length)
    {
        if (length <= 0 || sourceIndex < 0 || destinationIndex < 0)
        {
            return;
        }

        if (sourceIndex + length > source.Length)
        {
            length = source.Length - sourceIndex;
        }

        if (destinationIndex + length > destination.Length)
        {
            length = destination.Length - destinationIndex;
        }

        if (length > 0)
        {
            Array.Copy(source, sourceIndex, destination, destinationIndex, length);
        }
    }

    private static void SwapBytes(byte[] ram, int a, int b, int count)
    {
        for (int i = 0; i < count; i++)
        {
            (ram[a + i], ram[b + i]) = (ram[b + i], ram[a + i]);
        }
    }

    private static byte Reverse8(byte value)
    {
        int b = value;
        b = ((b & 0xF0) >> 4) | ((b & 0x0F) << 4);
        b = ((b & 0xCC) >> 2) | ((b & 0x33) << 2);
        b = ((b & 0xAA) >> 1) | ((b & 0x55) << 1);
        return (byte)b;
    }

    private static byte ReverseNibbles(byte value) => (byte)(((value & 0xF0) >> 4) | ((value & 0x0F) << 4));
}
