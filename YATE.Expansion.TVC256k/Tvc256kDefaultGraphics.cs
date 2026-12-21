using System;
using System.IO;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Loads the default graphics the real card's MCU firmware copies into fast RAM at power-on, so our
/// emulated card boots with the same content: the C16/plus4 Hungarian font at $1000 (font base
/// default), the 16-colour winter demo bitmap at $8000 (bitmap base default) and the firmware's
/// 16-colour "santa hat" demo sprite at $4000 (16-colour phase 64, sprite base 0). A placeholder
/// 2-colour mouse cursor is supplied at phase 0 for the mouse demos.
/// </summary>
internal static class Tvc256kDefaultGraphics
{
    private const string FontResource = "YATE.Expansion.TVC256k.Resources.c16font.bin";
    private const string BitmapResource = "YATE.Expansion.TVC256k.Resources.tvc16cimage.bmp";

    private const int FontAddress = 0x1000;   // $A3 font base default = 2 => $001000
    private const int BitmapAddress = 0x8000; // $A4 bitmap base default = 1 => $008000

    private const int BitmapWidth = 256;
    private const int BitmapHeight = 240;
    private const int BitmapRowBytes = BitmapWidth / 2; // 4 bits/pixel

    // Test sprite images (placeholders - the real firmware sprites are unavailable). Laid out at the
    // default sprite base ($0000): 2-colour phases 0-3 at $000/$040/$080/$0C0, one 16-colour phase at
    // 16c-phase 1 ($100). Fits below the font ($1000) and bitmap ($8000), no overlap.
    private const int SpriteWidth = 24;
    private const int SpriteHeight = 21;
    private const int Sprite2ColorRowBytes = 3;   // 24 px * 1 bit
    private const int Sprite16ColorRowBytes = 12;  // 24 px * 4 bits

    private const int ScreenRamAddress = 0x400; // $A1 screen base default = 1 => $000400
    private const int ColorRamAddress = 0x800;  // $A2 colour base default = 2 => $000800
    private const int TextCells = 32 * 30;      // 32x30 character cells
    private const byte DefaultTextColor = 0x0F; // firmware screenTextColor: white (IRGB 0b1111)

    // The firmware's 16-colour "santa hat" demo sprite lives at 16-colour phase 64 (sprite base 0),
    // i.e. 64 * 256 = $4000 in fast RAM. 24x21 px, 12 bytes/row (252 bytes). High nibble = left pixel;
    // colour 8 is transparent. (0x88.. = transparent, 0x?C = bright red body, 0x?F/0x?7 = white trim.)
    private const int SantaHatAddress = 64 * 256; // $4000

    private static readonly byte[] SantaHat16Color =
    {
        0x88, 0x88, 0x88, 0x88, 0x77, 0x77, 0x77, 0x88, 0x88, 0x88, 0x88, 0x88,
        0x88, 0x88, 0x87, 0x77, 0x77, 0x77, 0x77, 0x77, 0x77, 0x77, 0x88, 0x88,
        0x88, 0x88, 0x87, 0x77, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xF7, 0x77, 0x77,
        0x88, 0x88, 0x77, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xF7, 0x77,
        0x88, 0x88, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xF7, 0x77,
        0x78, 0x88, 0xFF, 0xFF, 0xF4, 0x44, 0x44, 0x44, 0x44, 0xFF, 0xF7, 0x77,
        0x78, 0x88, 0xFF, 0x44, 0x44, 0xCC, 0xCC, 0xC4, 0x44, 0x44, 0x44, 0x77,
        0x88, 0x88, 0x84, 0x4C, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0x44, 0x44,
        0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xC4, 0x48,
        0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xC4, 0x48,
        0x88, 0x88, 0x88, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0x44, 0x88,
        0x88, 0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xC4, 0x48, 0x88,
        0x88, 0x88, 0x88, 0x88, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xC4, 0x48, 0x77,
        0x78, 0x88, 0x88, 0x88, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0x44, 0x87, 0x7F,
        0xF8, 0x88, 0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xCC, 0xC4, 0x48, 0x87, 0xFF,
        0xF7, 0x88, 0x88, 0x88, 0x88, 0xCC, 0xCC, 0xCC, 0xC4, 0x48, 0x84, 0x4F,
        0x78, 0x88, 0x88, 0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xCC, 0x44, 0x44, 0xCC,
        0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
        0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xCC, 0xCC, 0xC8,
        0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x8C, 0xCC, 0xCC, 0xC8, 0x88,
        0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88, 0x88
    };

    public static void LoadInto(byte[] fastRam)
    {
        LoadFont(fastRam);
        LoadBitmap(fastRam);
        LoadTestSprites(fastRam);
        InitTextScreen(fastRam);
    }

    /// <summary>
    /// Initialises the text screen exactly as the firmware's clear_text_screen leaves it at boot:
    /// screen RAM filled with spaces (0x20) and colour RAM filled with the default text colour
    /// (0x0F = white). Programs that switch to text mode without setting colour RAM (e.g. the graphics
    /// demo's scroller) rely on this white default.
    /// </summary>
    private static void InitTextScreen(byte[] fastRam)
    {
        for (int cell = 0; cell < TextCells; cell++)
        {
            if (ScreenRamAddress + cell < fastRam.Length)
            {
                fastRam[ScreenRamAddress + cell] = 0x20; // space
            }

            if (ColorRamAddress + cell < fastRam.Length)
            {
                fastRam[ColorRamAddress + cell] = DefaultTextColor;
            }
        }
    }

    // Placeholder mouse-cursor arrow (phase 0). Mouse demos (e.g. mouse.bas) enable sprite 0 without
    // setting its shape, relying on the firmware cursor at phase 0; we don't have the firmware sprite,
    // so we supply an arrow here. '#' = drawn (in the sprite's colour register), space = transparent.
    private static readonly string[] CursorArrow =
    {
        "#",
        "##",
        "###",
        "####",
        "#####",
        "######",
        "#######",
        "########",
        "#########",
        "##########",
        "###########",
        "#######",
        "###  ##",
        "##    ##",
        "#     ##",
        "       ##",
        "        ##",
        "        ##",
        "         ##",
    };

    /// <summary>
    /// Writes a handful of placeholder sprite images so the sprite pipeline is testable before the
    /// real firmware sprites are available. 2-colour phase 0 = mouse cursor arrow, 1 = outline,
    /// 2 = vertical bars, 3 = horizontal bars; 16-colour phase 1 = vertical colour bars (col 8
    /// transparent).
    /// </summary>
    private static void LoadTestSprites(byte[] fastRam)
    {
        WriteTwoColorSpritePattern(fastRam, 0x000, CursorArrow);                    // phase 0: cursor arrow
        WriteTwoColorSprite(fastRam, 0x040, (x, y) => x == 0 || x == SpriteWidth - 1 || y == 0 || y == SpriteHeight - 1); // phase 1: outline
        WriteTwoColorSprite(fastRam, 0x080, (x, y) => (x & 1) == 0);                // phase 2: vertical bars
        WriteTwoColorSprite(fastRam, 0x0C0, (x, y) => (y & 1) == 0);                // phase 3: horizontal bars

        // The real firmware 16-colour sprite: the santa hat at 16-colour phase 64 ($4000). The firmware
        // data was converted from a bottom-up bitmap, so flip the rows back to top-down (like LoadBitmap).
        for (int row = 0; row < SpriteHeight; row++)
        {
            int source = row * Sprite16ColorRowBytes;
            int dest = SantaHatAddress + ((SpriteHeight - 1 - row) * Sprite16ColorRowBytes);
            if (source + Sprite16ColorRowBytes <= SantaHat16Color.Length &&
                dest >= 0 && dest + Sprite16ColorRowBytes <= fastRam.Length)
            {
                Array.Copy(SantaHat16Color, source, fastRam, dest, Sprite16ColorRowBytes);
            }
        }
    }

    private static void WriteTwoColorSpritePattern(byte[] fastRam, int address, string[] pattern)
    {
        for (int y = 0; y < pattern.Length && y < SpriteHeight; y++)
        {
            string row = pattern[y];
            for (int x = 0; x < row.Length && x < SpriteWidth; x++)
            {
                if (row[x] == ' ')
                {
                    continue;
                }

                int index = address + (y * Sprite2ColorRowBytes) + (x >> 3);
                if (index < fastRam.Length)
                {
                    fastRam[index] |= (byte)(0x80 >> (x & 7));
                }
            }
        }
    }

    private static void WriteTwoColorSprite(byte[] fastRam, int address, Func<int, int, bool> set)
    {
        for (int y = 0; y < SpriteHeight; y++)
        {
            for (int x = 0; x < SpriteWidth; x++)
            {
                if (!set(x, y))
                {
                    continue;
                }

                int index = address + (y * Sprite2ColorRowBytes) + (x >> 3);
                if (index < fastRam.Length)
                {
                    fastRam[index] |= (byte)(0x80 >> (x & 7)); // MSBit = leftmost pixel
                }
            }
        }
    }

    private static void LoadFont(byte[] fastRam)
    {
        byte[]? font = ReadResource(FontResource);
        if (font is null)
        {
            return;
        }

        int length = Math.Min(font.Length, fastRam.Length - FontAddress);
        if (length > 0)
        {
            Array.Copy(font, 0, fastRam, FontAddress, length);
        }
    }

    private static void LoadBitmap(byte[] fastRam)
    {
        byte[]? bmp = ReadResource(BitmapResource);
        if (bmp is null || bmp.Length < 30)
        {
            return;
        }

        // The BMP is a 4-bit, bottom-up image whose 16-entry palette is exactly the card IRGB order,
        // so each 4-bit index is already a card colour nibble (high nibble = left pixel, same as the
        // card). We only need to flip the bottom-up rows into top-down card rows.
        int pixelOffset = BitConverter.ToInt32(bmp, 10);
        for (int y = 0; y < BitmapHeight; y++)
        {
            int sourceRow = pixelOffset + ((BitmapHeight - 1 - y) * BitmapRowBytes);
            int destRow = BitmapAddress + (y * BitmapRowBytes);
            if (sourceRow < 0 || sourceRow + BitmapRowBytes > bmp.Length || destRow + BitmapRowBytes > fastRam.Length)
            {
                break;
            }

            Array.Copy(bmp, sourceRow, fastRam, destRow, BitmapRowBytes);
        }
    }

    private static byte[]? ReadResource(string resourceName)
    {
        using Stream? stream = typeof(Tvc256kDefaultGraphics).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return null;
        }

        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }
}
