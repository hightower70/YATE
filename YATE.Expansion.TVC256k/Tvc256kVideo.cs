using System;
using YATE.Core.Emulation;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// The card's 256x240 graphics overlay, composited over the TVC image by the Core renderer. This is
/// the functional emulation of the MCU's overlay generator.
/// <para>
/// M5a implemented the 16-colour bitmap graphics layer ($A0 = 3). M5b adds the 16 sprites (24x21,
/// 2- or 16-colour, per-sprite phase/enable/foreground/colourmode, 16-bit X/Y), then text modes and
/// collision/IRQ.
/// </para>
/// <para>
/// The graphics layer is rendered <em>raster-accurately</em>: the Core calls <see cref="RenderScanline"/>
/// as its raster passes each overlay line, and that line is drawn with the card's current video mode /
/// scroll. This reproduces mid-frame register changes (raster mode splits - e.g. a bitmap on top and a
/// text scroller at the bottom) that a whole-frame render would collapse. Sprites, the border and
/// collisions are composited once per frame in <see cref="Refresh"/> over the accumulated layer, and the
/// overlay reports changed only when the pixels differ so a static screen skips recompositing.
/// </para>
/// The per-line layering matches the hardware: transparent, then background sprites (foreground bit
/// clear), then the graphics layer, then foreground sprites; within a layer the higher-numbered
/// sprite draws on top.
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
    private const int TextRows = 30;
    private const int CharSize = 8;

    private readonly Tvc256kMemory _memory;
    private readonly Tvc256kLogger _logger;
    private readonly int[] _palette = BuildPalette();
    private readonly int[] _pixels = new int[OverlayWidth * OverlayHeight];
    private readonly int[] _scratch = new int[OverlayWidth * OverlayHeight];
    private readonly int[] _graphics = new int[OverlayWidth * OverlayHeight];
    private readonly int[] _lineBuffer = new int[OverlayWidth]; // one unscrolled graphics line

    // Per-line wide side-border state (scroll-X bit 7), captured as the raster passes each line so a
    // demo that enables the border only on some lines (e.g. the scroller row) is reproduced.
    private readonly bool[] _borderSideLine = new bool[OverlayHeight];
    private readonly int[] _borderColorLine = new int[OverlayHeight];

    private readonly int[] _spriteX = new int[SpriteCount];
    private readonly int[] _spriteY = new int[SpriteCount];
    private readonly byte[] _spriteColor = new byte[SpriteCount];
    private readonly byte[] _spritePhase = new byte[SpriteCount];

    private int _enableMask;
    private int _foregroundMask;
    private int _colormodeMask;
    private byte _spriteBase;

    // Sprite collision + IRQ (M5d). Collision registers accumulate detected overlaps until read
    // (reading the low byte clears the whole 16-bit register and acknowledges the IRQ).
    private readonly byte[] _spriteCover = new byte[OverlayWidth * OverlayHeight];
    private int _spCollision;
    private int _bgCollision;
    private int _spIrqMask;
    private int _bgIrqMask;
    private Action<bool>? _setInterrupt;
    private Func<int>? _rasterLine;
    private int _tvcBorderColor;          // colour last written to TVC port $00 (card palette, Bgr32)
    private bool _borderColorExplicit;    // true once the guest writes REG_SCREEN_BORDER_COLOR ($A7)

    // Runtime sprite-position sampling: after a sprite is enabled, log a few frames so the actual
    // (post-enable) positions are captured without logging every per-frame move.
    private int _frameCount;
    private int _runtimeSnapshotsRemaining;

    private byte _videoMode;
    private byte _bitmapBase = 0x01;  // default $8000
    private byte _screenBase = 0x01;  // $A1 default 1 => $000400
    private byte _colorBase = 0x02;   // $A2 default 2 => $000800
    private byte _fontBase = 0x02;    // $A3 default 2 => $001000 (preloaded font)
    private byte _scrollX;
    private byte _scrollY;
    private byte _borderColor;

    public Tvc256kVideo(Tvc256kMemory memory, Tvc256kLogger logger)
    {
        _memory = memory;
        _logger = logger;
    }

    public int Width => OverlayWidth;
    public int Height => OverlayHeight;
    public ReadOnlySpan<int> Pixels => _pixels;

    /// <summary>Fast-RAM byte address of the currently displayed bitmap ($A4 base), for the $C0 drawing ops.</summary>
    public int DisplayBitmapBaseAddress => (_bitmapBase & 0x03) * 0x8000;

    /// <summary>Fast-RAM byte address of the text screen RAM ($A1 base), for the $C0 text functions.</summary>
    public int ScreenRamBaseAddress => (_screenBase & 0x7F) * 0x400;

    /// <summary>Fast-RAM byte address of the text colour RAM ($A2 base), for the $C0 text functions.</summary>
    public int ColorRamBaseAddress => (_colorBase & 0x7F) * 0x400;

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
                _ => ReadSpriteBit(_colormodeMask, sprite), (_, value) => WriteSpriteBit(ref _colormodeMask, sprite, value));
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
        registers.Map(Tvc256kRegisters.REG_SPRITE_SP_IRQMASK_LOW, _ => (byte)(_spIrqMask & 0xFF), (_, v) => { _spIrqMask = (_spIrqMask & 0xFF00) | v; UpdateInterruptLine(); });
        registers.Map(Tvc256kRegisters.REG_SPRITE_SP_IRQMASK_HIGH, _ => (byte)((_spIrqMask >> 8) & 0xFF), (_, v) => { _spIrqMask = (_spIrqMask & 0x00FF) | (v << 8); UpdateInterruptLine(); });
        registers.Map(Tvc256kRegisters.REG_SPRITE_BG_IRQMASK_LOW, _ => (byte)(_bgIrqMask & 0xFF), (_, v) => { _bgIrqMask = (_bgIrqMask & 0xFF00) | v; UpdateInterruptLine(); });
        registers.Map(Tvc256kRegisters.REG_SPRITE_BG_IRQMASK_HIGH, _ => (byte)((_bgIrqMask >> 8) & 0xFF), (_, v) => { _bgIrqMask = (_bgIrqMask & 0x00FF) | (v << 8); UpdateInterruptLine(); });

        registers.Map(Tvc256kRegisters.REG_SPRITE_BASE_ADDR, _ => _spriteBase, (_, value) => _spriteBase = (byte)(value & 0x0F));

        registers.Map(Tvc256kRegisters.REG_SCREEN_VIDEOMODE, _ => _videoMode, (_, value) => SetVideoMode(value));
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCREEN_BASE_ADDR, _ => _screenBase, (_, value) => _screenBase = value);
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCREEN_COLOR_BASE_ADDR, _ => _colorBase, (_, value) => _colorBase = value);
        registers.Map(Tvc256kRegisters.REG_SCREEN_FONT_BASE_ADDR, _ => _fontBase, (_, value) => _fontBase = value);
        registers.Map(Tvc256kRegisters.REG_SCREEN_BITMAP_BASE_ADDR, _ => _bitmapBase, (_, value) => _bitmapBase = value);
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCROLL_X, _ => _scrollX, (_, value) => _scrollX = value);
        registers.Map(Tvc256kRegisters.REG_SCREEN_SCROLL_Y, _ => _scrollY, (_, value) => _scrollY = value);
        registers.Map(Tvc256kRegisters.REG_SCREEN_BORDER_COLOR, _ => _borderColor, (_, value) => { _borderColor = value; _borderColorExplicit = true; });
        registers.MapReadOnly(Tvc256kRegisters.REG_SCREEN_Y, _ => (byte)(_rasterLine?.Invoke() ?? 21));
    }

    /// <summary>Connects REG_Y ($A8) to the Core's live raster-line counter (called on Install).</summary>
    public void AttachRasterLine(Func<int> rasterLine) => _rasterLine = rasterLine;

    /// <summary>
    /// Feeds a TVC port $00 (border colour) write to the card, which the wide border mirrors by default.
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
        _tvcBorderColor = _palette[index];
    }

    /// <summary>
    /// Snapshots all 16 sprites for the status pane, rendering each one's current phase image to a
    /// 24x21 Bgra32 buffer (0 = transparent), exactly as the sprite would be drawn.
    /// </summary>
    public Tvc256kSpriteSnapshot[] CreateSpriteSnapshots()
    {
        byte[] fastRam = _memory.FastRam;
        var result = new Tvc256kSpriteSnapshot[SpriteCount];
        for (int sprite = 0; sprite < SpriteCount; sprite++)
        {
            bool sixteenColor = (_colormodeMask & (1 << sprite)) != 0;
            int imageAddress = (_spriteBase * SpriteBaseUnit) + (_spritePhase[sprite] * (sixteenColor ? Sprite16ColorBytes : Sprite2ColorBytes));
            int twoColor = _palette[_spriteColor[sprite] & 0x0F];

            int[] image = new int[SpritePixelWidth * SpritePixelHeight];
            for (int py = 0; py < SpritePixelHeight; py++)
            {
                for (int px = 0; px < SpritePixelWidth; px++)
                {
                    int color;
                    if (sixteenColor)
                    {
                        int nibble = ReadNibble(fastRam, imageAddress + (py * 12), px);
                        color = nibble == TransparentColor ? 0 : _palette[nibble];
                    }
                    else
                    {
                        int data = ReadByte(fastRam, imageAddress + (py * 3) + (px >> 3));
                        color = ((data >> (7 - (px & 7))) & 1) != 0 ? twoColor : 0;
                    }

                    image[(py * SpritePixelWidth) + px] = color;
                }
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

    /// <summary>
    /// Restores the whole video subsystem to its power-on state: all sprites disabled and cleared,
    /// video mode / bases / scroll / border back to defaults, collisions and the IRQ line dropped.
    /// </summary>
    public void Reset()
    {
        Array.Clear(_spriteX, 0, _spriteX.Length);
        Array.Clear(_spriteY, 0, _spriteY.Length);
        Array.Clear(_spriteColor, 0, _spriteColor.Length);
        Array.Clear(_spritePhase, 0, _spritePhase.Length);

        _enableMask = 0;
        _foregroundMask = 0;
        _colormodeMask = 0;
        _spriteBase = 0;

        _spCollision = 0;
        _bgCollision = 0;
        _spIrqMask = 0;
        _bgIrqMask = 0;
        _setInterrupt?.Invoke(false); // drop the collision IRQ line

        _videoMode = 0;
        _bitmapBase = 0x01;
        _screenBase = 0x01;
        _colorBase = 0x02;
        _fontBase = 0x02;
        _scrollX = 0;
        _scrollY = 0;
        _borderColor = 0;
        _borderColorExplicit = false;

        _frameCount = 0;
        _runtimeSnapshotsRemaining = 0;

        Array.Clear(_graphics, 0, _graphics.Length);
        Array.Clear(_pixels, 0, _pixels.Length);
        Array.Clear(_scratch, 0, _scratch.Length);
        Array.Clear(_borderSideLine, 0, _borderSideLine.Length);
    }

    /// <summary>
    /// The lines of the graphics layer drawn so far count: the next collisions are found on them. The finished picture is
    /// drawn again after loading. The interrupt line is saved with the machine.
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
        archive.Sync(ref _tvcBorderColor);
        archive.Sync(ref _borderColorExplicit);
        archive.Sync(ref _videoMode);
        archive.Sync(ref _bitmapBase);
        archive.Sync(ref _screenBase);
        archive.Sync(ref _colorBase);
        archive.Sync(ref _fontBase);
        archive.Sync(ref _scrollX);
        archive.Sync(ref _scrollY);
        archive.Sync(ref _borderColor);
        archive.Sync(_graphics);
        archive.Sync(_borderSideLine);
        archive.Sync(_borderColorLine);
        if (archive.IsLoading)
        {
            RenderInto(_pixels);
        }
    }

    public bool Refresh()
    {
        if (_runtimeSnapshotsRemaining > 0 && _enableMask != 0 && (++_frameCount % 30) == 0)
        {
            LogSpriteState("render");
            _runtimeSnapshotsRemaining--;
        }

        RenderInto(_scratch);

        // Detect sprite-sprite and sprite-background collisions for this frame and update the IRQ.
        ComputeCollisions();

        if (_scratch.AsSpan().SequenceEqual(_pixels))
        {
            return false;
        }

        Array.Copy(_scratch, _pixels, _pixels.Length);
        return true;
    }

    private void RenderInto(int[] target)
    {
        Array.Clear(target, 0, target.Length);

        // 1. Background sprites (foreground bit clear) onto the transparent line.
        DrawSprites(target, foreground: false);

        // 2. The graphics layer covers background sprites where it is opaque. It was built up
        //    line-by-line during the frame (per-line video mode + scroll already applied) by
        //    RenderScanline, so here we only blend the finished buffer.
        BlitGraphics(target);

        // 3. Foreground sprites draw over everything.
        DrawSprites(target, foreground: true);

        // 4. The wide scroll border (if enabled) covers the screen edges, hiding graphics and sprites.
        DrawWideBorder(target);
    }

    /// <summary>Blends the accumulated graphics layer onto the target where it is opaque.</summary>
    private void BlitGraphics(int[] target)
    {
        for (int i = 0; i < _graphics.Length; i++)
        {
            int color = _graphics[i];
            if ((color & unchecked((int)0xff000000)) != 0)
            {
                target[i] = color;
            }
        }
    }

    /// <summary>
    /// Renders one overlay line into <see cref="_graphics"/> using the card's current registers. Called
    /// by the Core as the raster passes each line, so mid-frame video-mode / scroll changes (raster
    /// splits) land on the correct lines. The 0-7 px scroll is baked in here.
    /// </summary>
    public void RenderScanline(int overlayLine)
    {
        if ((uint)overlayLine >= OverlayHeight)
        {
            return;
        }

        // Capture the wide side-border state for this line (scroll-X bit 7) before anything else, so it
        // is recorded even for transparent (mode 0) lines. The border colour defaults to the TVC
        // border colour (port $00) per the card doc, unless the guest wrote $A7 explicitly.
        _borderSideLine[overlayLine] = (_scrollX & 0x80) != 0;

        // The border colour comes from TVC port $00, whose write the card sees one scanline ahead of
        // its own slot-register writes (which carry the overlay-render latency). Apply the colour one
        // overlay line earlier so the wide border lines up with the TVC's own border.
        int borderColor = _borderColorExplicit ? _palette[_borderColor & 0x0F] : _tvcBorderColor;
        _borderColorLine[overlayLine] = borderColor;
        if (overlayLine > 0)
        {
            _borderColorLine[overlayLine - 1] = borderColor;
        }

        int destRow = overlayLine * OverlayWidth;
        int mode = _videoMode & 0x03;
        if (mode == 0)
        {
            Array.Clear(_graphics, destRow, OverlayWidth); // mode 0 => fully transparent line
            return;
        }

        byte[] fastRam = _memory.FastRam;
        int scrollX = _scrollX & 0x07;
        int scrollY = _scrollY & 0x07;
        int srcY = (((overlayLine - scrollY) % OverlayHeight) + OverlayHeight) % OverlayHeight;

        Array.Clear(_lineBuffer, 0, OverlayWidth);
        switch (mode)
        {
            case 1:
                RenderText2ColorLine(fastRam, srcY);
                break;
            case 2:
                RenderText16ColorLine(fastRam, srcY);
                break;
            case 3:
                RenderBitmapLine(fastRam, srcY);
                break;
        }

        for (int ox = 0; ox < OverlayWidth; ox++)
        {
            // Increasing scroll shifts the picture right, matching a coarse (whole-character) shift of
            // screen RAM to the left, so fine + coarse scrolling stay continuous in the same direction.
            int srcX = (((ox - scrollX) % OverlayWidth) + OverlayWidth) % OverlayWidth;
            _graphics[destRow + ox] = _lineBuffer[srcX];
        }
    }

    /// <summary>
    /// Detects, for the current frame, which sprites overlap another sprite (sprite-sprite) and which
    /// overlap a non-transparent graphics pixel (sprite-background), independent of the sprite
    /// foreground/background flags. Detected bits accumulate into the collision registers until read.
    /// </summary>
    private void ComputeCollisions()
    {
        byte[] fastRam = _memory.FastRam;
        Array.Fill(_spriteCover, (byte)0xFF); // 0xFF = no sprite covers this pixel yet
        int spNow = 0;
        int bgNow = 0;

        for (int sprite = 0; sprite < SpriteCount; sprite++)
        {
            if ((_enableMask & (1 << sprite)) == 0)
            {
                continue;
            }

            int screenX = _spriteX[sprite] - SpriteOriginX;
            int screenY = _spriteY[sprite] - SpriteOriginY;
            bool sixteenColor = (_colormodeMask & (1 << sprite)) != 0;
            int imageAddress = (_spriteBase * SpriteBaseUnit) + (_spritePhase[sprite] * (sixteenColor ? Sprite16ColorBytes : Sprite2ColorBytes));

            for (int py = 0; py < SpritePixelHeight; py++)
            {
                int oy = screenY + py;
                if ((uint)oy >= OverlayHeight)
                {
                    continue;
                }

                for (int px = 0; px < SpritePixelWidth; px++)
                {
                    int ox = screenX + px;
                    if ((uint)ox >= OverlayWidth || !SpritePixelOpaque(fastRam, imageAddress, sixteenColor, px, py))
                    {
                        continue;
                    }

                    int p = (oy * OverlayWidth) + ox;
                    byte owner = _spriteCover[p];
                    if (owner != 0xFF)
                    {
                        spNow |= (1 << sprite) | (1 << owner);
                    }

                    _spriteCover[p] = (byte)sprite;

                    // Background collision tests the finished graphics layer (scroll already baked in;
                    // sprite fg/bg is ignored).
                    if ((_graphics[p] & unchecked((int)0xff000000)) != 0)
                    {
                        bgNow |= 1 << sprite;
                    }
                }
            }
        }

        _spCollision |= spNow;
        _bgCollision |= bgNow;
        UpdateInterruptLine();
    }

    private static bool SpritePixelOpaque(byte[] fastRam, int imageAddress, bool sixteenColor, int px, int py)
    {
        if (sixteenColor)
        {
            return ReadNibble(fastRam, imageAddress + (py * 12), px) != TransparentColor;
        }

        int data = ReadByte(fastRam, imageAddress + (py * 3) + (px >> 3));
        return ((data >> (7 - (px & 7))) & 1) != 0;
    }

    private byte ReadCollisionLow(ref int collision)
    {
        byte value = (byte)(collision & 0xFF);
        collision = 0; // reading the low byte clears the whole 16-bit register
        UpdateInterruptLine();
        return value;
    }

    private void UpdateInterruptLine()
    {
        bool active = ((_spCollision & _spIrqMask) | (_bgCollision & _bgIrqMask)) != 0;
        _setInterrupt?.Invoke(active);
    }

    /// <summary>Renders one 16-colour bitmap row (source line <paramref name="srcY"/>) into the line buffer.</summary>
    private void RenderBitmapLine(byte[] fastRam, int srcY)
    {
        int rowAddress = ((_bitmapBase & 0x03) * 0x8000) + (srcY * BitmapRowBytes);
        for (int x = 0; x < OverlayWidth; x++)
        {
            int nibble = ReadNibble(fastRam, rowAddress, x);
            if (nibble != TransparentColor)
            {
                _lineBuffer[x] = _palette[nibble];
            }
        }
    }

    /// <summary>Renders one 2-colour text row (source line <paramref name="srcY"/>) into the line buffer.</summary>
    private void RenderText2ColorLine(byte[] fastRam, int srcY)
    {
        int screenBase = (_screenBase & 0x7F) * 0x400;
        int colorBase = (_colorBase & 0x7F) * 0x400;
        int fontBase = (_fontBase & 0x3F) * 0x800;
        int cy = srcY / CharSize;
        int ry = srcY % CharSize;

        for (int cx = 0; cx < TextColumns; cx++)
        {
            int cell = (cy * TextColumns) + cx;
            int code = ReadByte(fastRam, screenBase + cell);
            int color = _palette[ReadByte(fastRam, colorBase + cell) & 0x0F];
            byte rowBits = (byte)ReadByte(fastRam, fontBase + (code * 8) + ry);
            int destX = cx * CharSize;
            for (int rx = 0; rx < CharSize; rx++)
            {
                if (((rowBits >> (7 - rx)) & 1) != 0) // MSBit = leftmost pixel
                {
                    _lineBuffer[destX + rx] = color;
                }
            }
        }
    }

    /// <summary>Renders one 16-colour text row (source line <paramref name="srcY"/>) into the line buffer.</summary>
    private void RenderText16ColorLine(byte[] fastRam, int srcY)
    {
        int screenBase = (_screenBase & 0x7F) * 0x400;
        int fontBase = (_fontBase & 0x3F) * 0x800;
        int cy = srcY / CharSize;
        int ry = srcY % CharSize;

        for (int cx = 0; cx < TextColumns; cx++)
        {
            int cell = (cy * TextColumns) + cx;
            int code = ReadByte(fastRam, screenBase + cell);
            int rowAddress = fontBase + (code * 32) + (ry * 4); // 4 bytes/row * 8 rows
            int destX = cx * CharSize;
            for (int rx = 0; rx < CharSize; rx++)
            {
                int nibble = ReadNibble(fastRam, rowAddress, rx);
                if (nibble != TransparentColor)
                {
                    _lineBuffer[destX + rx] = _palette[nibble];
                }
            }
        }
    }

    /// <summary>
    /// Draws the wide scroll border over everything at the screen edges. Enabled per axis by bit 7 of
    /// the scroll registers; the doc specifies one character (8 px) on each affected side.
    /// </summary>
    private void DrawWideBorder(int[] target)
    {
        // Side (left/right) border is per-line: a demo can enable it on just some lines (the scroller
        // enables it on its band to frame the row and hide the fine-scroll wrap at the edges).
        for (int oy = 0; oy < OverlayHeight; oy++)
        {
            if (!_borderSideLine[oy])
            {
                continue;
            }

            int row = oy * OverlayWidth;
            int border = _borderColorLine[oy];
            for (int i = 0; i < CharSize; i++)
            {
                target[row + i] = border;
                target[row + (OverlayWidth - 1 - i)] = border;
            }
        }

        // Top/bottom border is a whole-frame effect from the current scroll-Y bit 7.
        if ((_scrollY & 0x80) != 0)
        {
            int border = _palette[_borderColor & 0x0F];
            for (int i = 0; i < CharSize; i++)
            {
                int topRow = i * OverlayWidth;
                int bottomRow = (OverlayHeight - 1 - i) * OverlayWidth;
                for (int ox = 0; ox < OverlayWidth; ox++)
                {
                    target[topRow + ox] = border;
                    target[bottomRow + ox] = border;
                }
            }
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

    private void DrawSprites(int[] target, bool foreground)
    {
        byte[] fastRam = _memory.FastRam;

        // Lowest index first so higher-numbered sprites draw on top within this layer.
        for (int sprite = 0; sprite < SpriteCount; sprite++)
        {
            int bit = 1 << sprite;
            if ((_enableMask & bit) == 0)
            {
                continue;
            }

            if (((_foregroundMask & bit) != 0) != foreground)
            {
                continue;
            }

            DrawSprite(target, fastRam, sprite);
        }
    }

    private void DrawSprite(int[] target, byte[] fastRam, int sprite)
    {
        int screenX = _spriteX[sprite] - SpriteOriginX;
        int screenY = _spriteY[sprite] - SpriteOriginY;
        bool sixteenColor = (_colormodeMask & (1 << sprite)) != 0;
        int phase = _spritePhase[sprite];
        int baseAddress = _spriteBase * SpriteBaseUnit;
        int imageAddress = baseAddress + (phase * (sixteenColor ? Sprite16ColorBytes : Sprite2ColorBytes));
        int twoColor = _palette[_spriteColor[sprite] & 0x0F];

        for (int py = 0; py < SpritePixelHeight; py++)
        {
            int oy = screenY + py;
            if ((uint)oy >= OverlayHeight)
            {
                continue;
            }

            int destRow = oy * OverlayWidth;
            if (sixteenColor)
            {
                int rowAddress = imageAddress + (py * 12); // 12 bytes/row (24 px * 4 bits)
                for (int px = 0; px < SpritePixelWidth; px++)
                {
                    int ox = screenX + px;
                    if ((uint)ox >= OverlayWidth)
                    {
                        continue;
                    }

                    int byteAddress = rowAddress + (px >> 1);
                    byte data = (uint)byteAddress < (uint)fastRam.Length ? fastRam[byteAddress] : (byte)0;
                    int nibble = (px & 1) == 0 ? (data >> 4) : (data & 0x0F);
                    if (nibble != TransparentColor)
                    {
                        target[destRow + ox] = _palette[nibble];
                    }
                }
            }
            else
            {
                int rowAddress = imageAddress + (py * 3); // 3 bytes/row (24 px * 1 bit)
                for (int px = 0; px < SpritePixelWidth; px++)
                {
                    int ox = screenX + px;
                    if ((uint)ox >= OverlayWidth)
                    {
                        continue;
                    }

                    int byteAddress = rowAddress + (px >> 3);
                    byte data = (uint)byteAddress < (uint)fastRam.Length ? fastRam[byteAddress] : (byte)0;
                    // MSBit is the leftmost pixel.
                    if (((data >> (7 - (px & 7))) & 1) != 0)
                    {
                        target[destRow + ox] = twoColor;
                    }
                }
            }
        }
    }

    private static byte ReadSpriteBit(int mask, int sprite) => (byte)((mask >> sprite) & 1);

    private static void WriteSpriteBit(ref int mask, int sprite, byte value)
    {
        mask = WithSpriteBit(mask, sprite, value);
    }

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
