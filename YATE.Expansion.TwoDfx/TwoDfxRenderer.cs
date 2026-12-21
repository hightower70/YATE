namespace YATE.Expansion.TwoDfx;

/// <summary>
/// Draws a scene: the commands of the background, the sprites, the commands of the foreground and the logo. Programs give
/// the places as positions of the beam; the frame starts at column 0 and line <see cref="FirstLine"/>. Ported from the
/// portable 2dfx emulator of Károly Vaczkó (MIT, see LICENSE-2dfx.txt).
/// </summary>
internal sealed class TwoDfxRenderer(byte[] ram)
{
    public const int Width = 704;
    public const int Height = 256;
    public const int FirstLine = 41;

    private const int AddressMask = TwoDfxChip.RamSize - 1;
    private const int CenterX = (79 + 686) / 2;
    private const int CenterY = (41 + 296) / 2 - FirstLine;
    private const int LogoWidth = 206;
    private const int LogoHeight = 79;
    private const int LogoStride = 52;
    private const int LogoColour = 15;
    private const int LogoAccentColour = 3;

    private static readonly byte[] Logo = LoadLogo();

    /// <summary>A sprite with the part of it that is in the frame; Right and Bottom are the first ones outside.</summary>
    private readonly record struct Sprite(
        int Address, int X, int Y, int Width, int Height, int Left, int Top, int Right, int Bottom,
        int DoubleX, int DoubleY, bool FlipX, bool FlipY, bool HasCollision)
    {
        public bool IsVisible => Left < Right && Top < Bottom;
    }

    private readonly TwoDfxMeshRenderer _meshes = new();
    private readonly Sprite[] _sprites = new Sprite[TwoDfxScene.SpriteCount];
    private TwoDfxScene _scene = null!;
    private int _transparent;

    public TwoDfxRaster Raster { get; } = new(Width, Height);

    public void Draw(TwoDfxScene scene, int transparentColour, (int X, int Y)? logo)
    {
        _scene = scene;
        _transparent = transparentColour;
        Raster.Clear((byte)transparentColour);
        DrawCommands(0);
        Raster.ClipToFrame();
        for (int i = 0; i < _sprites.Length; i++)
        {
            _sprites[i] = DecodeSprite(scene.GetSprite(i));
            DrawSprite(_sprites[i]);
        }

        DrawCommands(1);
        Raster.ClipToFrame();
        if (logo is { } place)
        {
            DrawLogo(place.X, place.Y - FirstLine);
        }
    }

    private int GetPixel(int address, int x)
    {
        byte pair = ram[(address + x / 2) & AddressMask];

        return (x & 1) != 0 ? pair >> 4 : pair & 15;
    }

    // The high bits of up to four numbers are in one byte.
    private static int GetX(byte high, byte low) => (high & 0x30) << 4 | low;
    private static int GetY(byte high, byte low) => (high & 0x08) << 5 | low;
    private static int GetWidth(byte high, byte low) => (high & 0x06) << 7 | low;
    private static int GetHeight(byte high, byte low) => (high & 0x01) << 8 | low;
    private static int GetStroke(byte high) => (high >> 6) + 1;

    private void DrawCommands(int layer)
    {
        int colour = 15;
        int background = _transparent;
        int offsetX = 0;
        int offsetY = -FirstLine;
        Raster.ClipToFrame();
        for (int slot = 0; slot < TwoDfxScene.SlotCount; slot++)
        {
            ReadOnlySpan<byte> entry = _scene.GetSlot(layer, slot);
            byte command = entry[0];
            ReadOnlySpan<byte> p = entry[2..];
            if (command == TwoDfxScene.Return)
            {
                return;
            }

            if (entry[1] != TwoDfxChip.GetArgumentCount(command) - 1)
            {
                continue; // empty
            }

            int x = GetX(p[0], p[1]) + offsetX;
            int y = GetY(p[0], p[2]) + offsetY;
            int w = GetWidth(p[0], p[3]);
            int h = GetHeight(p[0], p[4]);
            int stroke = GetStroke(p[0]);
            int? fill = background == _transparent ? null : background;
            switch (command)
            {
                case 0x61:
                    (colour, background) = (p[0] >> 4, p[0] & 15);
                    break;

                case 0x62:
                    Raster.Plot(x, y, colour);
                    break;

                case 0x63 or 0x64:
                    Raster.DrawLine(x, y, w + offsetX, h + offsetY, stroke, command == 0x63 ? colour : background);
                    break;

                case 0x65:
                    Raster.Flood(x, y, colour);
                    break;

                case 0x66:
                    Raster.DrawRectangle(x, y, w, h, stroke, colour, fill);
                    break;

                case 0x67 when w > 0 && h > 0:
                    Raster.FillRectangle(x, y, x + w - 1, y + h - 1, colour);
                    break;

                case 0x68 or 0x69:
                    Raster.DrawRoundRectangle(x, y, w, h, p[5], p[6], stroke, colour, fill, command == 0x69);
                    break;

                case 0x6a or 0x6b:
                    Raster.DrawEllipse(x, y, w, h, stroke, colour, fill, command == 0x6b);
                    break;

                case 0x6c or 0x6d:
                    Raster.DrawArc(x, y, w, h, p[5], p[6], stroke, colour, command == 0x6d);
                    break;

                case 0x6e:
                    (offsetX, offsetY) = ((sbyte)p[0], (sbyte)p[1] - FirstLine);
                    break;

                case 0x6f:
                    slot += p[0];
                    break;

                case 0x70:
                    DrawText(_scene.Fonts[p[3] & 63], x, y, TwoDfxChip.GetAddress(p[4..]), colour, background);
                    break;

                case 0x71:
                {
                    TwoDfxBitmap bitmap = _scene.Bitmaps[p[3]];
                    DrawBitmap(bitmap, x, y, bitmap.Width, bitmap.Height, 0, 0, bitmap.Width, bitmap.Height, HasKey(p[0]));
                    break;
                }

                case 0x72 when _scene.Patterns[p[5] & 63] >= 0:
                    FillWithPattern(GetPattern(p[5], p[6]), x & ~1, y, w & ~1, h);
                    break;

                case 0x73:
                    DrawTileMap(
                        _scene.TileMaps[p[0] >> 3], ((p[0] & 6) << 7 | p[1]) + offsetX, ((p[0] & 1) << 8 | p[2]) + offsetY,
                        p[3], p[4], p[5], p[6]);
                    break;

                case 0x74 when _scene.Patterns[p[3] & 63] >= 0:
                {
                    int pattern = GetPattern(p[3], p[4]);
                    Raster.Flood(x, y, (px, py) => GetPatternPixel(pattern, px, py + FirstLine));
                    break;
                }

                case 0x75 or 0x76:
                    DrawTriangle(p, offsetX, offsetY, colour, command == 0x76);
                    break;

                case 0x77:
                    DrawBitmap(
                        _scene.Bitmaps[p[8]], GetX(p[5], p[6]) + offsetX, GetY(p[5], p[7]) + offsetY, w, h,
                        GetX(p[0], p[1]), GetY(p[0], p[2]), w, h, HasKey(p[0]));
                    break;

                case 0x78:
                    DrawBitmap(
                        _scene.Bitmaps[p[10]], GetX(p[5], p[6]) + offsetX, GetY(p[5], p[7]) + offsetY,
                        GetWidth(p[5], p[8]), GetHeight(p[5], p[9]), GetX(p[0], p[1]), GetY(p[0], p[2]), w, h, HasKey(p[0]));
                    break;

                case 0x79: // the offset does not move it
                    x -= offsetX;
                    y -= offsetY + FirstLine;
                    Raster.Clip(x, y, x + w - 1, y + h - 1);
                    break;

                case 0x7a or 0x7b or 0x7c:
                    _meshes.Draw(
                        ram, Raster, _scene.Meshes[p[0]], TwoDfxPose.Read(p[1..]), _scene.Camera, _scene.Projection,
                        (TwoDfxMeshMode)(command - 0x7a), colour, CenterX + offsetX, CenterY + offsetY + FirstLine);
                    break;
            }
        }
    }

    private static bool HasKey(byte flags) => (flags & 0x80) != 0;

    private void DrawTriangle(ReadOnlySpan<byte> p, int offsetX, int offsetY, int colour, bool isFilled)
    {
        int x0 = GetX(p[0], p[2]) + offsetX;
        int y0 = GetY(p[0], p[3]) + offsetY;
        int x1 = GetWidth(p[0], p[4]) + offsetX;
        int y1 = GetHeight(p[0], p[5]) + offsetY;
        int x2 = GetX(p[1], p[6]) + offsetX;
        int y2 = GetY(p[1], p[7]) + offsetY;
        if (isFilled)
        {
            Raster.FillTriangle(x0, y0, x1, y1, x2, y2, colour);
        }
        else
        {
            Raster.DrawTriangle(x0, y0, x1, y1, x2, y2, colour);
        }
    }

    private void DrawBitmap(
        TwoDfxBitmap bitmap, int x, int y, int w, int h, int sourceX, int sourceY, int sourceWidth, int sourceHeight, bool hasKey)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0 || sourceWidth == 0 || sourceHeight == 0)
        {
            return;
        }

        int rowLength = (bitmap.Width + 1) / 2;
        for (int py = Math.Max(y, Raster.Top); py <= Math.Min(y + h - 1, Raster.Bottom); py++)
        {
            int row = sourceY + (py - y) * sourceHeight / h;
            for (int px = Math.Max(x, Raster.Left); px <= Math.Min(x + w - 1, Raster.Right) && row < bitmap.Height; px++)
            {
                int column = sourceX + (px - x) * sourceWidth / w;
                if (column >= bitmap.Width)
                {
                    break;
                }

                int colour = GetPixel(bitmap.Address + row * rowLength, column);
                if (!hasKey || colour != _transparent)
                {
                    Raster.Plot(px, py, colour);
                }
            }
        }
    }

    private void DrawText(TwoDfxFont font, int x, int y, int text, int colour, int background)
    {
        const int MaxLength = 255;

        int width = font.WidthInBytes * 8;
        int height = font.HeightInBytes * 8;
        for (int i = 0; i < MaxLength && x <= Raster.Right && width > 0; i++, x += width)
        {
            byte character = ram[(text + i) & AddressMask];
            if (character >= 0x80)
            {
                return;
            }

            if (background != _transparent)
            {
                Raster.FillRectangle(x, y, x + width - 1, y + height - 1, background);
            }

            for (int row = 0; row < height; row++)
            {
                for (int column = 0; column < width; column++)
                {
                    int address = font.Address + (character * height + row) * font.WidthInBytes + column / 8;
                    if ((ram[address & AddressMask] & 0x80 >> (column & 7)) != 0)
                    {
                        Raster.Plot(x + column, y + row, colour);
                    }
                }
            }
        }
    }

    // Patterns and tiles have 16 x 8 pixels.
    private int GetPattern(byte bank, byte number) => _scene.Patterns[bank & 63] + number * 64;

    private int GetPatternPixel(int pattern, int x, int y) => GetPixel(pattern + (y & 7) * 8, x & 15);

    private void FillWithPattern(int pattern, int x, int y, int w, int h)
    {
        for (int py = Math.Max(y, Raster.Top); py <= Math.Min(y + h - 1, Raster.Bottom); py++)
        {
            for (int px = Math.Max(x, Raster.Left); px <= Math.Min(x + w - 1, Raster.Right); px++)
            {
                Raster.Plot(px, py, GetPatternPixel(pattern, px - x, py - y));
            }
        }
    }

    private void DrawTileMap(TwoDfxTileMap map, int x, int y, int firstColumn, int firstRow, int columns, int rows)
    {
        int tiles = _scene.TileSets[map.TileSet & 63];
        if (tiles < 0)
        {
            return;
        }

        x &= ~1;
        columns = Math.Min(columns, map.Columns - firstColumn);
        rows = Math.Min(rows, map.Rows - firstRow);
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                int left = x + column * 16;
                int top = y + row * 8;
                if (left <= Raster.Right && left + 15 >= Raster.Left && top <= Raster.Bottom && top + 7 >= Raster.Top)
                {
                    int cell = map.Address + (firstRow + row) * map.Columns + firstColumn + column;
                    FillWithPattern(tiles + ram[cell & AddressMask] * 64, left, top, 16, 8);
                }
            }
        }
    }

    private void DrawLogo(int x, int y)
    {
        for (int row = 0; row < LogoHeight; row++)
        {
            for (int column = 0; column < LogoWidth; column++)
            {
                int value = Logo[row * LogoStride + column / 4] >> (column & 3) * 2 & 3;
                if (value != 0)
                {
                    Raster.Plot(x + column, y + row, value == 1 ? LogoColour : LogoAccentColour);
                }
            }
        }
    }

    private static Sprite DecodeSprite(ReadOnlySpan<byte> data)
    {
        byte high = data[0];
        byte flags = data[6];
        int width = GetWidth(high, data[7]);
        int height = GetHeight(high, data[8]);
        if ((high & 0x80) == 0 || width == 0 || height == 0)
        {
            return default;
        }

        int doubleX = flags >> 7;
        int doubleY = flags >> 6 & 1;
        int x = GetX(high, data[1]);
        int y = GetY(high, data[2]) - FirstLine;

        return new Sprite(
            TwoDfxChip.GetAddress(data[3..]), x, y, width, height,
            x, Math.Max(y, 0), Math.Min(x + (width << doubleX), Width), Math.Min(y + (height << doubleY), Height),
            doubleX, doubleY, (flags & 0x20) != 0, (flags & 0x10) != 0, (high & 0x40) != 0);
    }

    private int GetSpritePixel(in Sprite sprite, int x, int y)
    {
        int column = (x - sprite.X) >> sprite.DoubleX;
        int row = (y - sprite.Y) >> sprite.DoubleY;
        column = sprite.FlipX ? sprite.Width - 1 - column : column;
        row = sprite.FlipY ? sprite.Height - 1 - row : row;

        return GetPixel(sprite.Address + row * ((sprite.Width + 1) / 2), column);
    }

    private void DrawSprite(in Sprite sprite)
    {
        for (int y = sprite.Top; y < sprite.Bottom; y++)
        {
            for (int x = sprite.Left; x < sprite.Right; x++)
            {
                int colour = GetSpritePixel(sprite, x, y);
                if (colour != _transparent)
                {
                    Raster.Plot(x, y, colour);
                }
            }
        }
    }

    /// <summary>Whether two sprites of the frame just drawn touch. The hardware looks at pairs of pixels.</summary>
    public bool FindCollision()
    {
        for (int i = 0; i < _sprites.Length; i++)
        {
            for (int j = i + 1; j < _sprites.Length && _sprites[i].HasCollision && _sprites[i].IsVisible; j++)
            {
                if (_sprites[j].HasCollision && _sprites[j].IsVisible && IsTouching(_sprites[i], _sprites[j]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsTouching(in Sprite a, in Sprite b)
    {
        int left = Math.Max(a.Left, b.Left);
        int right = Math.Min(a.Right, b.Right);
        int bottom = Math.Min(a.Bottom, b.Bottom);
        for (int y = Math.Max(a.Top, b.Top); y < bottom; y++)
        {
            for (int x = left & ~1; x < right && left < right; x += 2)
            {
                if ((IsSolid(a, x, y) || IsSolid(a, x + 1, y)) && (IsSolid(b, x, y) || IsSolid(b, x + 1, y)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsSolid(in Sprite sprite, int x, int y) =>
        x >= sprite.Left && x < sprite.Right && GetSpritePixel(sprite, x, y) != _transparent;

    private static byte[] LoadLogo()
    {
        using Stream stream = typeof(TwoDfxRenderer).Assembly.GetManifestResourceStream("YATE.Expansion.TwoDfx.Resources.logo.bin")!;
        byte[] logo = new byte[LogoStride * LogoHeight];
        stream.ReadExactly(logo);

        return logo;
    }
}
