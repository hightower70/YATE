using System;
using YATE.Core.Emulation;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// The card's 256x240 graphics overlay, composited over the TVC image by the Core renderer. This is
/// the functional emulation of the MCU's overlay generator.
/// <para>
/// Like the card, it draws each line completely when the raster reaches it, with the registers of that moment: sprites,
/// graphics and border. So a program can change the video mode or scroll in the middle of the picture, or use a sprite again
/// further down. The collisions of the line go into the registers at the same time.
/// </para>
/// A line consists of transparent pixels, then background sprites (foreground bit clear), then the graphics layer, then
/// foreground sprites; within a layer the higher-numbered sprite draws on top.
/// </summary>
internal sealed class Tvc256kVideo : IPortableTvcVideoOverlay, IPortableTvcState
{
    public const int OverlayWidth = 256;
    public const int OverlayHeight = 240;

    private const int SpriteCount = 16;
    private const int SpritePixelWidth = 24;
    private const int SpritePixelHeight = 21;
    private const int SpriteOriginX = 24; // sprite coord (24,21) maps to overlay pixel (0,0)
    private const int SpriteOriginY = 21;
    private const int Sprite2ColorBytes = 64;  // 3x21 = 63, padded to 64
    private const int Sprite16ColorBytes = 256; // 12x21 = 252, padded to 256
    private const int SpriteBaseUnit = 0x4000;

    private const int BitmapRowBytes = OverlayWidth / 2; // 4 bits per pixel => 128 bytes/row
    private const byte TransparentColor = 0x08;          // IRGB 0b1000 marks a transparent pixel

    private const int TextColumns = 32;
    private const int CharSize = 8;
    private const int CollisionWidth = 24 + OverlayWidth + SpritePixelWidth; // in sprite coordinates, with what is off the screen
    private const byte DefaultPhase = 0x40;                                  // the santa hat

    private readonly Tvc256kMemory _memory;
    private readonly Tvc256kLogger _logger;
    private readonly int[] _palette = BuildPalette();
    private readonly int[] _pixels = new int[OverlayWidth * OverlayHeight];
    private readonly int[] _scratch = new int[OverlayWidth * OverlayHeight];
    private readonly BorderKind[] _borders = new BorderKind[OverlayHeight];

    // For the collisions of the line being drawn: the sprites on each pixel, and where the graphics layer counts as drawn.
    private readonly ushort[] _spriteCover = new ushort[CollisionWidth];
    private readonly bool[] _background = new bool[CollisionWidth];

    private readonly int[] _spriteX = new int[SpriteCount];
    private readonly int[] _spriteY = new int[SpriteCount];
    private readonly byte[] _spriteColor = new byte[SpriteCount];
    private readonly byte[] _spritePhase = new byte[SpriteCount];

    private int _enableMask;
    private int _foregroundMask;
    private int _colormodeMask;
    private byte _spriteBase;

    // Collision registers accumulate detected overlaps until read (reading the low byte clears the whole
    // 16-bit register and acknowledges the IRQ). The card requests the IRQ only at the end of the picture.
    private int _spCollision;
    private int _bgCollision;
    private int _spIrqMask;
    private int _bgIrqMask;
    private Action<bool>? _setInterrupt;
    private Func<int>? _rasterLine;
    private bool _isInterruptDecided;
    private bool _isBorderColorFromTvc;

    // Runtime sprite-position sampling: after a sprite is enabled, log a few frames so the actual
    // (post-enable) positions are captured without logging every per-frame move.
    private int _frameCount;
    private int _runtimeSnapshotsRemaining;

    private byte _videoMode;
    private byte _bitmapBase;
    private byte _screenBase;
    private byte _colorBase;
    private byte _fontBase;
    private byte _scrollX;
    private byte _scrollY;
    private byte _borderColor;
    private byte _screenHeight;

    /// <summary>The edges of a line that the border covers.</summary>
    private enum BorderKind : byte
    {
        None,
        Sides,
        Full,
    }

    public Tvc256kVideo(Tvc256kMemory memory, Tvc256kLogger logger)
    {
        _memory = memory;
        _logger = logger;
        PowerOn();
    }

    public int Width => OverlayWidth;
    public int Height => OverlayHeight;
    public ReadOnlySpan<int> Pixels => _pixels;

    /// <summary>0 = off, 1 = two-colour text, 2 = 16-colour text, 3 = bitmap.</summary>
    public byte VideoMode
    {
        get => _videoMode;
        set => SetVideoMode(value);
    }

    /// <summary>The number of lines the card draws ($A9). The rest of the picture stays transparent.</summary>
    public int ScreenHeight => _screenHeight;

    /// <summary>Fast-RAM byte address of the currently displayed bitmap ($A4 base), for the $C0 drawing ops.</summary>
    public int DisplayBitmapBaseAddress => _bitmapBase * 0x8000;

    /// <summary>Fast-RAM byte address of the text screen RAM ($A1 base), for the $C0 text functions.</summary>
    public int ScreenRamBaseAddress => _screenBase * 0x400;

    /// <summary>Fast-RAM byte address of the text colour RAM ($A2 base), for the $C0 text functions.</summary>
    public int ColorRamBaseAddress => _colorBase * 0x400;

    /// <summary>Connects the collision IRQ to the Core interrupt line (called on Install).</summary>
    public void AttachInterrupt(Action<bool> setInterrupt) => _setInterrupt = setInterrupt;

    /// <summary>Disconnects the collision IRQ and drops the line (called on Remove).</summary>
    public void DetachInterrupt()
    {
        _setInterrupt?.Invoke(false);
        _setInterrupt = null;
    }

    public void RegisterInto(Tvc256kRegisterFile registers)
    {
        for (int i = 0; i < SpriteCount; i++)
        {
            int sprite = i;
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_X + (2 * i)),
                _ => (byte)(_spriteX[sprite] & 0xFF),
                (_, value) => _spriteX[sprite] = (_spriteX[sprite] & 0xFF00) | value);
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_X + (2 * i) + 1),
                _ => (byte)((_spriteX[sprite] >> 8) & 0xFF),
                (_, value) => _spriteX[sprite] = (_spriteX[sprite] & 0x00FF) | (value << 8));
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_Y + (2 * i)),
                _ => (byte)(_spriteY[sprite] & 0xFF),
                (_, value) => _spriteY[sprite] = (_spriteY[sprite] & 0xFF00) | value);
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_Y + (2 * i) + 1),
                _ => (byte)((_spriteY[sprite] >> 8) & 0xFF),
                (_, value) => _spriteY[sprite] = (_spriteY[sprite] & 0x00FF) | (value << 8));

            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_COLOR + i),
                _ => _spriteColor[sprite], (_, value) => _spriteColor[sprite] = value);
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_PHASE + i),
                _ => _spritePhase[sprite], (_, value) => _spritePhase[sprite] = value);

            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_FOREGROUND + i),
                _ => ReadSpriteBit(_foregroundMask, sprite), (_, value) => SetForegroundMask(WithSpriteBit(_foregroundMask, sprite, value)));
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_ENABLE + i),
                _ => ReadSpriteBit(_enableMask, sprite), (_, value) => SetEnableMask(WithSpriteBit(_enableMask, sprite, value)));
            registers.Map((byte)(Tvc256kRegisters.REG_SPRITE_COLORMODE + i),
                _ => ReadSpriteBit(_colormodeMask, sprite), (_, value) => _colormodeMask = WithSpriteBit(_colormodeMask, sprite, value));
        }

        registers.Map(Tvc256kRegisters.REG_SPRITE_ENABLE_LOW, _ => (byte)(_enableMask & 0xFF), (_, v) => SetEnableMask((_enableMask & 0xFF00) | v));
        registers.Map(Tvc256kRegisters.REG_SPRITE_ENABLE_HIGH, _ => (byte)((_enableMask >> 8) & 0xFF), (_, v) => SetEnableMask((_enableMask & 0x00FF) | (v << 8)));
        registers.Map(Tvc256kRegisters.REG_SPRITE_FOREGROUND_LOW, _ => (byte)(_foregroundMask & 0xFF), (_, v) => SetForegroundMask((_foregroundMask & 0xFF00) | v));
        registers.Map(Tvc256kRegisters.REG_SPRITE_FOREGROUND_HIGH, _ => (byte)((_foregroundMask >> 8) & 0xFF), (_, v) => SetForegroundMask((_foregroundMask & 0x00FF) | (v << 8)));
        registers.Map(Tvc256kRegisters.REG_SPRITE_COLORMODE_LOW, _ => (byte)(_colormodeMask & 0xFF), (_, v) => _colormodeMask = (_colormodeMask & 0xFF00) | v);
        registers.Map(Tvc256kRegisters.REG_SPRITE_COLORMODE_HIGH, _ => (byte)((_colormodeMask >> 8) & 0xFF), (_, v) => _colormodeMask = (_colormodeMask & 0x00FF) | (v << 8));

        // Collision registers are read-only. Reading the low byte returns the low 8 bits, clears the
        // whole 16-bit register, and acknowledges the IRQ; reading the high byte has no side effects.
        registers.MapReadOnly(Tvc256kRegisters.REG_SPRITE_SP_COLLISION_LOW, _ => ReadCollisionLow(ref _spCollision));
        registers.MapReadOnly(Tvc256kRegisters.REG_SPRITE_SP_COLLISION_HIGH, _ => (byte)((_spCollision >> 8) & 0xFF));
        registers.MapReadOnly(Tvc256kRegisters.REG_SPRITE_BG_COLLISION_LOW, _ => ReadCollisionLow(ref _bgCollision));
        registers.MapReadOnly(Tvc256kRegisters.REG_SPRITE_BG_COLLISION_HIGH, _ => (byte)((_bgCollision >> 8) & 0xFF));
        registers.Map(Tvc256kRegisters.REG_SPRITE_SP_IRQMASK_LOW, _ => (byte)(_spIrqMask & 0xFF), (_, v) => _spIrqMask = (_spIrqMask & 0xFF00) | v);
        registers.Map(Tvc256kRegisters.REG_SPRITE_SP_IRQMASK_HIGH, _ => (byte)((_spIrqMask >> 8) & 0xFF), (_, v) => _spIrqMask = (_spIrqMask & 0x00FF) | (v << 8));
        registers.Map(Tvc256kRegisters.REG_SPRITE_BG_IRQMASK_LOW, _ => (byte)(_bgIrqMask & 0xFF), (_, v) => _bgIrqMask = (_bgIrqMask & 0xFF00) | v);
        registers.Map(Tvc256kRegisters.REG_SPRITE_BG_IRQMASK_HIGH, _ => (byte)((_bgIrqMask >> 8) & 0xFF), (_, v) => _bgIrqMask = (_bgIrqMask & 0x00FF) | (v << 8));

        registers.Map(Tvc256kRegisters.REG_SPRITE_BASE_ADDR, _ => _spriteBase, (_, value) => _spriteBase = (byte)(value & 0x07));

        registers.Map(Tvc256kRegisters.REG_SCREEN_VIDEOMODE, _ => _videoMode, (_, value) => SetVideoMode((byte)(value & 0x03)));
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCREEN_BASE_ADDR, _ => _screenBase, (_, value) => _screenBase = (byte)(value & 0x7F));
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCREEN_COLOR_BASE_ADDR, _ => _colorBase, (_, value) => _colorBase = (byte)(value & 0x7F));
        registers.Map(Tvc256kRegisters.REG_SCREEN_FONT_BASE_ADDR, _ => _fontBase, (_, value) => _fontBase = (byte)(value & 0x3F));
        registers.Map(Tvc256kRegisters.REG_SCREEN_BITMAP_BASE_ADDR, _ => _bitmapBase, (_, value) => _bitmapBase = (byte)(value & 0x03));
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCROLL_X, _ => _scrollX, (_, value) => _scrollX = (byte)(value & 0x87));
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCROLL_Y, _ => _scrollY, (_, value) => _scrollY = (byte)(value & 0x87));
        registers.Map(Tvc256kRegisters.REG_SCREEN_BORDER_COLOR, _ => _borderColor, (_, value) => SetBorderColor(value, isFromTvc: false));
        registers.MapReadOnly(Tvc256kRegisters.REG_SCREEN_Y, _ => ReadRasterLine());
        registers.Map(Tvc256kRegisters.REG_SCREEN_MAX_Y, _ => _screenHeight, (_, value) =>
        {
            if (value is > 1 and < OverlayHeight)
            {
                _screenHeight = value;
            }
        });
    }

    /// <summary>Connects REG_Y ($A8) to the Core's live raster-line counter (called on Install).</summary>
    public void AttachRasterLine(Func<int> rasterLine) => _rasterLine = rasterLine;

    /// <summary>
    /// Feeds a TVC port $00 (border colour) write to the card, which puts it into its own border register.
    /// The port packs the colour in the TVC's border bits (I=bit7, G=bit5, R=bit3, B=bit1); we map it
    /// straight onto the card's IRGB palette so the wide border matches the TVC border on screen.
    /// </summary>
    public void SetTvcBorderColorPort(byte port00)
    {
        int index = 0;
        if ((port00 & 0x80) != 0) index |= 0x08; // I
        if ((port00 & 0x08) != 0) index |= 0x04; // R (card palette bit 2)
        if ((port00 & 0x20) != 0) index |= 0x02; // G (card palette bit 1)
        if ((port00 & 0x02) != 0) index |= 0x01; // B
        SetBorderColor((byte)index, isFromTvc: true);
    }

    private void SetBorderColor(byte value, bool isFromTvc)
    {
        _borderColor = (byte)(value & 0x0F);
        _isBorderColorFromTvc = isFromTvc;
    }

    /// <summary>The counter stops after the last line that the card draws.</summary>
    private byte ReadRasterLine()
    {
        int line = _rasterLine?.Invoke() ?? SpriteOriginY;
        if (line < SpriteOriginY)
        {
            line += 256;
        }

        return (byte)Math.Min(line, SpriteOriginY + _screenHeight);
    }

    /// <summary>
    /// Snapshots all 16 sprites for the status pane, rendering each one's current phase image to a
    /// 24x21 Bgra32 buffer (0 = transparent), exactly as the sprite would be drawn.
    /// </summary>
    public Tvc256kSpriteSnapshot[] CreateSpriteSnapshots()
    {
        var result = new Tvc256kSpriteSnapshot[SpriteCount];
        for (int sprite = 0; sprite < SpriteCount; sprite++)
        {
            bool sixteenColor = (_colormodeMask & (1 << sprite)) != 0;
            int imageAddress = (_spriteBase * SpriteBaseUnit) + (_spritePhase[sprite] * (sixteenColor ? Sprite16ColorBytes : Sprite2ColorBytes));
            int[] image = new int[SpritePixelWidth * SpritePixelHeight];
            for (int i = 0; i < image.Length; i++)
            {
                int rowAddress = imageAddress + (i / SpritePixelWidth * (sixteenColor ? 12 : 3));
                image[i] = GetSpritePixel(sprite, rowAddress, i % SpritePixelWidth);
            }

            result[sprite] = new Tvc256kSpriteSnapshot(
                sprite,
                (_enableMask & (1 << sprite)) != 0,
                _spriteX[sprite],
                _spriteY[sprite],
                _spritePhase[sprite],
                sixteenColor,
                _spriteColor[sprite] & 0x0F,
                (_foregroundMask & (1 << sprite)) != 0,
                image);
        }

        return result;
    }

    /// <summary>A reset only clears the screen: the pictures and most of the registers stay.</summary>
    public void Reset()
    {
        _videoMode = 0;
        _enableMask = 0;
        _scrollX = 0;
        _scrollY = 0;
        _setInterrupt?.Invoke(false);
    }

    public void PowerOn()
    {
        Reset();
        for (int i = 0; i < SpriteCount; i++)
        {
            _spriteX[i] = SpriteOriginX + (12 * i);
            _spriteY[i] = SpriteOriginY;
            _spriteColor[i] = 0x0F;
            _spritePhase[i] = DefaultPhase;
        }

        _foregroundMask = 0xFFFF;
        _colormodeMask = 0xFFFF;
        _spriteBase = 0;

        _spCollision = 0;
        _bgCollision = 0;
        _spIrqMask = 0;
        _bgIrqMask = 0;
        _isInterruptDecided = false;

        _bitmapBase = 0x01; // $8000
        _screenBase = 0x01; // $0400
        _colorBase = 0x02;  // $0800
        _fontBase = 0x02;   // $1000
        _screenHeight = OverlayHeight;

        _frameCount = 0;
        _runtimeSnapshotsRemaining = 0;

        Array.Clear(_pixels);
        Array.Clear(_scratch);
        Array.Clear(_borders);
    }

    /// <summary>
    /// The state has the picture being drawn: under the raster it still has the lines of the last one. The interrupt line is
    /// saved with the machine.
    /// </summary>
    public void SyncState(StateArchive archive)
    {
        archive.Sync(_spriteX);
        archive.Sync(_spriteY);
        archive.Sync(_spriteColor);
        archive.Sync(_spritePhase);
        archive.Sync(ref _enableMask);
        archive.Sync(ref _foregroundMask);
        archive.Sync(ref _colormodeMask);
        archive.Sync(ref _spriteBase);
        archive.Sync(ref _spCollision);
        archive.Sync(ref _bgCollision);
        archive.Sync(ref _spIrqMask);
        archive.Sync(ref _bgIrqMask);
        archive.Sync(ref _isInterruptDecided);
        archive.Sync(ref _isBorderColorFromTvc);
        archive.Sync(ref _videoMode);
        archive.Sync(ref _bitmapBase);
        archive.Sync(ref _screenBase);
        archive.Sync(ref _colorBase);
        archive.Sync(ref _fontBase);
        archive.Sync(ref _scrollX);
        archive.Sync(ref _scrollY);
        archive.Sync(ref _borderColor);
        archive.Sync(ref _screenHeight);
        archive.Sync(_scratch);
        archive.Sync(_borders);
        if (archive.IsLoading)
        {
            _screenHeight = Math.Min(_screenHeight, (byte)OverlayHeight);
            Array.Copy(_scratch, _pixels, _pixels.Length);
        }
    }

    public bool Refresh()
    {
        if (_runtimeSnapshotsRemaining > 0 && _enableMask != 0 && (++_frameCount % 30) == 0)
        {
            LogSpriteState("render");
            _runtimeSnapshotsRemaining--;
        }

        if (_scratch.AsSpan().SequenceEqual(_pixels))
        {
            return false;
        }

        Array.Copy(_scratch, _pixels, _pixels.Length);
        return true;
    }

    /// <summary>
    /// Draws one overlay line using the card's current registers. Called by the Core as the raster passes each line, so
    /// changes in the middle of the picture land on the correct lines.
    /// </summary>
    public void RenderScanline(int overlayLine)
    {
        if ((uint)overlayLine >= OverlayHeight)
        {
            return;
        }

        if (overlayLine == 0)
        {
            _isInterruptDecided = false;
        }

        Span<int> pixels = _scratch.AsSpan(overlayLine * OverlayWidth, OverlayWidth);
        pixels.Clear();
        _borders[overlayLine] = BorderKind.None;
        if (overlayLine < _screenHeight)
        {
            if ((_scrollY & 0x80) != 0 && (overlayLine < CharSize || overlayLine > _screenHeight - CharSize))
            {
                _borders[overlayLine] = BorderKind.Full; // there are no collisions here
            }
            else
            {
                RenderPicture(pixels, overlayLine);
                if ((_scrollX & 0x80) != 0)
                {
                    _borders[overlayLine] = BorderKind.Sides;
                }
            }

            DrawBorder(overlayLine);
        }

        // The card sees a write to the TVC port $00 one line ahead of a write to its own registers. The previous line gets
        // the colour as well, so that the wide border lines up with the TVC's own border.
        if (_isBorderColorFromTvc && overlayLine > 0)
        {
            DrawBorder(overlayLine - 1);
        }

        if (overlayLine >= _screenHeight - 1 && !_isInterruptDecided)
        {
            _isInterruptDecided = true;
            if (((_spCollision & _spIrqMask) | (_bgCollision & _bgIrqMask)) != 0)
            {
                _setInterrupt?.Invoke(true);
            }
        }
    }

    private void RenderPicture(Span<int> pixels, int overlayLine)
    {
        Array.Clear(_spriteCover);
        Array.Clear(_background);
        int spriteCollisions = DrawSprites(pixels, overlayLine, foreground: false);

        // Scrolling moves the picture right and down. What comes in is empty, and there are no collisions in the lines above.
        int sourceLine = overlayLine - (_scrollY & 0x07);
        if (_videoMode == 0 || sourceLine < 0)
        {
            _bgCollision = 0;
        }
        else if (_videoMode == 1)
        {
            RenderText2ColorLine(pixels, sourceLine);
        }
        else if (_videoMode == 2)
        {
            RenderText16ColorLine(pixels, sourceLine);
        }
        else
        {
            RenderBitmapLine(pixels, sourceLine);
        }

        spriteCollisions |= DrawSprites(pixels, overlayLine, foreground: true);
        _spCollision |= spriteCollisions;
        if ((_scrollX & 0x80) != 0)
        {
            Array.Clear(_background, SpriteOriginX, CharSize);
            Array.Clear(_background, SpriteOriginX + OverlayWidth - CharSize, CharSize);
        }

        _bgCollision |= FindBackgroundCollisions(overlayLine);
    }

    private void DrawBorder(int overlayLine)
    {
        if (_borders[overlayLine] == BorderKind.None)
        {
            return;
        }

        Span<int> pixels = _scratch.AsSpan(overlayLine * OverlayWidth, OverlayWidth);
        int color = _palette[_borderColor];
        if (_borders[overlayLine] == BorderKind.Full)
        {
            pixels.Fill(color);
        }
        else
        {
            pixels[..CharSize].Fill(color);
            pixels[^CharSize..].Fill(color);
        }
    }

    private byte ReadCollisionLow(ref int collision)
    {
        byte value = (byte)(collision & 0xFF);
        collision = 0; // reading the low byte clears the whole 16-bit register
        _setInterrupt?.Invoke(false);
        return value;
    }

    /// <param name="x">The position in the picture before it is scrolled.</param>
    /// <param name="isBackground">Whether a sprite collides with the pixel.</param>
    private void DrawGraphicsPixel(Span<int> pixels, int x, int color, bool isBackground)
    {
        x += _scrollX & 0x07;
        _background[SpriteOriginX + x] = isBackground;
        if (color != 0 && x < OverlayWidth)
        {
            pixels[x] = color;
        }
    }

    /// <summary>Renders one 16-colour bitmap row.</summary>
    private void RenderBitmapLine(Span<int> pixels, int sourceLine)
    {
        int rowAddress = DisplayBitmapBaseAddress + (sourceLine * BitmapRowBytes);
        for (int x = 0; x < OverlayWidth; x++)
        {
            int nibble = ReadNibble(_memory.Ram, rowAddress, x);

            // The firmware takes the colour itself for "drawn": black is not a collision, but transparent is.
            DrawGraphicsPixel(pixels, x, nibble == TransparentColor ? 0 : _palette[nibble], isBackground: nibble != 0);
        }
    }

    /// <summary>Renders one 2-colour text row.</summary>
    private void RenderText2ColorLine(Span<int> pixels, int sourceLine)
    {
        byte[] ram = _memory.Ram;
        int fontBase = (_fontBase * 0x800) + (sourceLine % CharSize);
        int firstCell = sourceLine / CharSize * TextColumns;
        for (int x = 0; x < OverlayWidth; x++)
        {
            int cell = firstCell + (x / CharSize);
            int code = ReadByte(ram, ScreenRamBaseAddress + cell);
            int bits = ReadByte(ram, fontBase + (code * CharSize));
            int column = x % CharSize;
            bool isDrawn = (bits & (0x80 >> column)) != 0;

            // The firmware mixes up the left and right half of a character when it looks for collisions.
            bool isBackground = (bits & (0x80 >> (column ^ 4))) != 0;
            DrawGraphicsPixel(pixels, x, isDrawn ? _palette[ReadByte(ram, ColorRamBaseAddress + cell) & 0x0F] : 0, isBackground);
        }
    }

    /// <summary>Renders one 16-colour text row.</summary>
    private void RenderText16ColorLine(Span<int> pixels, int sourceLine)
    {
        byte[] ram = _memory.Ram;
        int fontBase = ((_fontBase * 0x800) & 0x1E000) + (sourceLine % CharSize * 4); // 4 bytes per row, 8 rows
        int firstCell = sourceLine / CharSize * TextColumns;
        for (int x = 0; x < OverlayWidth; x++)
        {
            int code = ReadByte(ram, ScreenRamBaseAddress + firstCell + (x / CharSize));
            int nibble = ReadNibble(ram, fontBase + (code * 32), x % CharSize);
            bool isDrawn = nibble != TransparentColor;
            DrawGraphicsPixel(pixels, x, isDrawn ? _palette[nibble] : 0, isDrawn);
        }
    }

    private static int ReadByte(byte[] fastRam, int address)
    {
        return (uint)address < (uint)fastRam.Length ? fastRam[address] : 0;
    }

    private static int ReadNibble(byte[] fastRam, int rowAddress, int x)
    {
        int data = ReadByte(fastRam, rowAddress + (x >> 1));
        // High nibble = left (even) pixel, low nibble = right (odd) pixel.
        return (x & 1) == 0 ? (data >> 4) : (data & 0x0F);
    }

    /// <summary>Draws the sprites of one layer. Higher-numbered sprites are on top.</summary>
    /// <returns>The sprites that touch another one, on the screen or beside it.</returns>
    private int DrawSprites(Span<int> pixels, int overlayLine, bool foreground)
    {
        int collisions = 0;
        for (int sprite = 0; sprite < SpriteCount; sprite++)
        {
            int bit = 1 << sprite;
            if (((_foregroundMask & bit) != 0) != foreground || !TryGetSpriteRow(sprite, overlayLine, out int rowAddress))
            {
                continue;
            }

            for (int px = 0; px < SpritePixelWidth; px++)
            {
                int color = GetSpritePixel(sprite, rowAddress, px);
                if (color == 0)
                {
                    continue;
                }

                int x = _spriteX[sprite] + px;
                if (_spriteCover[x] != 0)
                {
                    collisions |= _spriteCover[x] | bit;
                }

                _spriteCover[x] |= (ushort)bit;
                x -= SpriteOriginX;
                if ((uint)x < OverlayWidth)
                {
                    pixels[x] = color;
                }
            }
        }

        return collisions;
    }

    private int FindBackgroundCollisions(int overlayLine)
    {
        int collisions = 0;
        for (int sprite = 0; sprite < SpriteCount; sprite++)
        {
            if (!TryGetSpriteRow(sprite, overlayLine, out int rowAddress))
            {
                continue;
            }

            for (int px = 0; px < SpritePixelWidth; px++)
            {
                if (_background[_spriteX[sprite] + px] && GetSpritePixel(sprite, rowAddress, px) != 0)
                {
                    collisions |= 1 << sprite;
                    break;
                }
            }
        }

        return collisions;
    }

    /// <summary>Finds the image data of a sprite for a line. There is none if the sprite is off or elsewhere.</summary>
    private bool TryGetSpriteRow(int sprite, int overlayLine, out int address)
    {
        int row = overlayLine + SpriteOriginY - _spriteY[sprite];
        bool isSixteenColor = (_colormodeMask & (1 << sprite)) != 0;
        address = (_spriteBase * SpriteBaseUnit) +
            (_spritePhase[sprite] * (isSixteenColor ? Sprite16ColorBytes : Sprite2ColorBytes)) + (row * (isSixteenColor ? 12 : 3));

        return (_enableMask & (1 << sprite)) != 0 && row is >= 0 and < SpritePixelHeight && _spriteX[sprite] < SpriteOriginX + OverlayWidth;
    }

    /// <returns>The colour, or 0 for a transparent pixel.</returns>
    private int GetSpritePixel(int sprite, int rowAddress, int px)
    {
        if ((_colormodeMask & (1 << sprite)) != 0)
        {
            int nibble = ReadNibble(_memory.Ram, rowAddress, px);

            return nibble == TransparentColor ? 0 : _palette[nibble];
        }

        int data = ReadByte(_memory.Ram, rowAddress + (px >> 3));

        return (data & (0x80 >> (px & 7))) != 0 ? _palette[_spriteColor[sprite] & 0x0F] : 0; // MSBit = leftmost pixel
    }

    private static byte ReadSpriteBit(int mask, int sprite) => (byte)((mask >> sprite) & 1);

    private static int WithSpriteBit(int mask, int sprite, byte value)
    {
        return value != 0 ? mask | (1 << sprite) : mask & ~(1 << sprite);
    }

    private void SetEnableMask(int newMask)
    {
        if (_enableMask == newMask)
        {
            return;
        }

        _enableMask = newMask;
        _runtimeSnapshotsRemaining = 6; // sample a few runtime frames so the actual positions get logged
        LogSpriteState("enable");
    }

    private void SetForegroundMask(int newMask)
    {
        if (_foregroundMask == newMask)
        {
            return;
        }

        _foregroundMask = newMask;
        LogSpriteState("foreground");
    }

    private void SetVideoMode(byte value)
    {
        if (_videoMode == value)
        {
            return;
        }

        _videoMode = value;
        // Only a one-liner: raster-split demos toggle this many times per frame, so a full sprite
        // snapshot here would flood the log. REG_Y = the raster line where the split happens.
        _logger.Log($"[gfx videomode={value & 0x03} @regY={_rasterLine?.Invoke() ?? -1}]");
    }

    /// <summary>
    /// Logs a snapshot of the video mode and every enabled sprite's configuration whenever sprites are
    /// turned on/off or the video mode changes - the important setup moments, without the noise of the
    /// per-frame X/Y position updates.
    /// </summary>
    private void LogSpriteState(string trigger)
    {
        _logger.Log($"[gfx {trigger}] videomode={_videoMode & 0x03} sprite-enable={_enableMask:X4} sprite-base=${_spriteBase * SpriteBaseUnit:X6}");
        for (int i = 0; i < SpriteCount; i++)
        {
            if ((_enableMask & (1 << i)) == 0)
            {
                continue;
            }

            bool sixteenColor = (_colormodeMask & (1 << i)) != 0;
            bool foreground = (_foregroundMask & (1 << i)) != 0;
            _logger.Log(
                $"  sprite {i}: x={_spriteX[i]} y={_spriteY[i]} phase={_spritePhase[i]} " +
                $"{(sixteenColor ? "16c" : "2c")} color={_spriteColor[i] & 0x0F} " +
                $"{(foreground ? "foreground" : "background")}");
        }
    }

    /// <summary>
    /// Builds the 16-entry IRGB palette in Bgr32 (0xAARRGGBB). Card IRGB order is bit3=I, bit2=R,
    /// bit1=G, bit0=B; a set channel is 0x80, or 0xFF when the intensity bit is set.
    /// </summary>
    private static int[] BuildPalette()
    {
        int[] palette = new int[16];
        for (int irgb = 0; irgb < 16; irgb++)
        {
            int intensity = (irgb & 0x08) != 0 ? 0xFF : 0x80;
            int r = (irgb & 0x04) != 0 ? intensity : 0;
            int g = (irgb & 0x02) != 0 ? intensity : 0;
            int b = (irgb & 0x01) != 0 ? intensity : 0;
            palette[irgb] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        }

        return palette;
    }
}
