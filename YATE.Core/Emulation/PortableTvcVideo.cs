using System.Runtime.CompilerServices;
using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public sealed class PortableTvcVideo : IPortableTvcState
{
    public const int MC6845_HTOTAL = 0;
    public const int MC6845_HDISPLAYED = 1;
    public const int MC6845_HSYNCPOS = 2;
    public const int MC6845_SYNCWIDTHS = 3;
    public const int MC6845_VTOTAL = 4;
    public const int MC6845_VTOTALADJ = 5;
    public const int MC6845_VDISPLAYED = 6;
    public const int MC6845_VSYNCPOS = 7;
    public const int MC6845_MAXSCANLINEADDR = 9;
    public const int MC6845_CURSORSTART = 10;
    public const int MC6845_STARTADDRHI = 12;
    public const int MC6845_STARTADDRLO = 13;
    public const int MC6845_CURSORHI = 14;
    public const int MC6845_CURSORLO = 15;

    public const int MC6845RegisterCount = 18;
    public const int PaletteColorCount = 4;
    public const int Width = 640;
    public const int Height = 576;
    public const byte DimScanlineColorMultiplier = 192;
    public const int ScanlineVSyncBackPorch = 24;
    public const int PixelHSyncBackPorch = 130;
    private const int VideoMemoryAddressCount = 0x4000;
    private const int CrtcRasterAddressCount = 4;
    private const int MaxInterruptMarkerCount = 16;
    private const int MaxScanlines = 320;
    private const int InterruptMarkerColor = unchecked((int)0xffffffff);
    private const int InterruptMarkerLineColor = unchecked((int)0x80ffffff);

    private static readonly int[] s_videoMemoryAddressLookup = BuildVideoMemoryAddressLookup();

    private readonly int[] _tvcColors =
    {
        unchecked((int)0xff000000), unchecked((int)0xff000080), unchecked((int)0xff800000), unchecked((int)0xff800080),
        unchecked((int)0xff008000), unchecked((int)0xff008080), unchecked((int)0xff808000), unchecked((int)0xff808080),
        unchecked((int)0xff000000), unchecked((int)0xff0000ff), unchecked((int)0xffff0000), unchecked((int)0xffff00ff),
        unchecked((int)0xff00ff00), unchecked((int)0xff00ffff), unchecked((int)0xffffff00), unchecked((int)0xffffffff)
    };

    private readonly PortableTvcMemory _memory;
    private int[] _framePixels = new int[Width * Height];
    private readonly int[] _completedFramePixels = new int[Width * Height];
    private readonly HostVideoFrame _completedFrame;
    private readonly int[] _stillPixels = new int[Width * Height];
    private readonly HostVideoFrame _stillFrame;
    private bool _renderingStill;
    private bool _renderingEnabled = true;

    // Expansion graphics overlay (e.g. TVC256k++). When present, the TVC image in _framePixels is the
    // background; _finalPixels holds the background composited with the overlay and is what the host
    // sees. Recomposited only when the background or the overlay changed.
    private readonly int[] _finalPixels = new int[Width * Height];
    private readonly HostVideoFrame _finalFrame;
    private IPortableTvcVideoOverlay? _overlaySource;
    private bool _finalValid;
    private readonly byte[] _registers = new byte[MC6845RegisterCount];
    private readonly byte[] _palettePorts = new byte[PaletteColorCount];
    private int _borderColor;
    private int _dimBorderColor;
    private int _graphics2Color0;
    private int _graphics2Color1;
    private int _graphics2DimColor0;
    private int _graphics2DimColor1;
    private readonly int[] _graphics4Colors = new int[32];
    private readonly int[] _graphics4DimColors = new int[32];
    private readonly int[] _graphics16Colors = new int[128];
    private readonly int[] _graphics16DimColors = new int[128];
    private readonly int[,] _graphics2BytePixels = new int[256, 8];
    private readonly int[,] _graphics2DimBytePixels = new int[256, 8];
    private readonly int[,] _graphics4BytePixels = new int[256, 8];
    private readonly int[,] _graphics4DimBytePixels = new int[256, 8];
    private readonly int[,] _graphics16BytePixels = new int[256, 8];
    private readonly int[,] _graphics16DimBytePixels = new int[256, 8];
    private readonly int[] _interruptMarkerScanlines = new int[MaxInterruptMarkerCount];
    private readonly PortableTvcInterrupt _interrupt;

    private byte _registerAddress;
    private byte _borderColorPort;
    private byte _graphicsModePort;
    private int _cachedCharacterLineCount;
    private int _cachedTotalVerticalLines;
    private int _cachedVsyncLinePosition;
    private int _cachedVisibleLineCount;
    private int _cachedFirstVisiblePixel;
    private int _cachedDisplayedCharacters;
    private int _cachedRightBorderStartPixel;
    private int _scanlineIndex;
    private int _overlayScanlineCursor; // next overlay line the raster hook still owes RenderScanline
    private const int OverlayRegisterLatency = 2; // scanlines a card register write lags the overlay raster
    private int _ra;
    private int _ma;
    private uint _frameCounter;
    private bool _videoRegistersDirty = true;
    private bool _videoMemoryDirty = true;
    private bool _videoMemoryDirtyNextFrame;
    private bool _renderThisFrame = true;
    private bool _renderNextFrame;
    private bool _frameRenderStarted;
    private bool _completedFrameRendered = true;
    private int _interruptMarkerCount;
    private TvcInterruptMarkerMode _interruptMarkerMode = TvcInterruptMarkerMode.LeftArrow;

    public PortableTvcVideo(PortableTvcMemory memory, PortableTvcPorts ports, PortableTvcInterrupt interrupt)
    {
        _memory = memory;
        _interrupt = interrupt;
        _completedFrame = new HostVideoFrame(_framePixels, Width, Height, Width * sizeof(uint), HostVideoPixelFormat.Bgr32);
        _stillFrame = new HostVideoFrame(_stillPixels, Width, Height, Width * sizeof(uint), HostVideoPixelFormat.Bgr32);
        _finalFrame = new HostVideoFrame(_finalPixels, Width, Height, Width * sizeof(uint), HostVideoPixelFormat.Bgr32);
        _memory.VideoMemoryChanged += MarkVideoMemoryDirty;
        _memory.VideoMemoryConfigurationChanged += MarkVideoRegistersDirty;

        FillColorCache();
        RegisterPorts(ports);
        InitializeDefaultRegisters();
        InitializeDefaultPalette();
        RebuildRendererCache();
    }

    public uint FrameCounter => _frameCounter;

    /// <summary>The value of port 06h; bits 0 and 1 select 2, 4, 16 and 16 colours.</summary>
    public byte GraphicsModePort => _graphicsModePort;

    /// <summary>The value of port 00h.</summary>
    public byte BorderColorPort => _borderColorPort;

    /// <summary>The values of ports 60h to 63h.</summary>
    public ReadOnlySpan<byte> PalettePorts => _palettePorts;
    public byte[] M6845Registers => _registers;
    public byte M6845RegisterAddress => _registerAddress;
    public TvcInterruptMarkerMode InterruptMarkerMode
    {
        get => _interruptMarkerMode;
        set
        {
            if (_interruptMarkerMode != value)
            {
                _interruptMarkerMode = value;
                MarkVideoRegistersDirty();
            }
        }
    }

    public void Reset()
    {
        _scanlineIndex = 0;
        _ra = 0;
        _ma = 0;
        _videoRegistersDirty = true;
        _videoMemoryDirty = true;
        _videoMemoryDirtyNextFrame = false;
        _renderThisFrame = true;
        _renderNextFrame = false;
        _frameRenderStarted = false;
        _completedFrameRendered = true;
        _finalValid = false;
    }

    /// <summary>
    /// The raster line being drawn: 0 is the first line of the picture, about 240 lines have picture, then come the
    /// lower border, the retrace and the upper border. There are usually 312 lines.
    /// </summary>
    public int RasterLine
    {
        get
        {
            int firstVisibleScanline = _cachedTotalVerticalLines - _cachedVsyncLinePosition;
            int line = _scanlineIndex - 1 - firstVisibleScanline;

            return line < 0 ? line + _cachedTotalVerticalLines : line;
        }
    }

    /// <summary>
    /// When false the raster and its interrupts still run, but no pixels are drawn. Used to run fast.
    /// </summary>
    public bool RenderingEnabled
    {
        get => _renderingEnabled;
        set
        {
            if (_renderingEnabled != value)
            {
                _renderingEnabled = value;
                MarkVideoRegistersDirty();
            }
        }
    }

    /// <summary>
    /// Draws the whole screen from the current video memory and registers into a separate buffer. The raster
    /// position, the interrupts and the frame being drawn are not touched.
    /// </summary>
    public HostVideoFrame RenderStill()
    {
        int[] framePixels = _framePixels;
        var state = (_scanlineIndex, _ra, _ma, _renderThisFrame, _renderingEnabled, _interruptMarkerCount);
        int[] markers = (int[])_interruptMarkerScanlines.Clone();
        if (_videoRegistersDirty)
        {
            RebuildRendererCache();
        }

        Array.Clear(_stillPixels);
        _framePixels = _stillPixels;
        _renderingStill = true;
        _renderThisFrame = true;
        _renderingEnabled = true;
        _interruptMarkerCount = 0;
        for (_scanlineIndex = ScanlineVSyncBackPorch; _scanlineIndex < _cachedTotalVerticalLines; _scanlineIndex++)
        {
            RenderCurrentLine();
        }

        RenderInterruptMarkers();
        if (_overlaySource is not null)
        {
            BlitOverlay(_overlaySource, _stillPixels);
        }

        _framePixels = framePixels;
        _renderingStill = false;
        (_scanlineIndex, _ra, _ma, _renderThisFrame, _renderingEnabled, _interruptMarkerCount) = state;
        markers.CopyTo(_interruptMarkerScanlines, 0);

        return _stillFrame;
    }

    /// <summary>
    /// The pixels are not part of the state. After loading, <see cref="RedrawAll"/> draws the picture from the
    /// video memory as it is then; a program that changes colours or modes within a frame gets its exact picture back with
    /// the next frame.
    /// </summary>
    public void SyncState(StateArchive archive)
    {
        archive.Sync(_registers);
        archive.Sync(ref _registerAddress);
        archive.Sync(_palettePorts);
        archive.Sync(ref _borderColorPort);
        archive.Sync(ref _graphicsModePort);
        archive.Sync(ref _scanlineIndex);
        archive.Sync(ref _overlayScanlineCursor);
        archive.Sync(ref _ra);
        archive.Sync(ref _ma);
        archive.Sync(ref _frameCounter);
        archive.Sync(ref _interruptMarkerCount);
        archive.Sync(_interruptMarkerScanlines);
        if (archive.IsLoading)
        {
            if ((uint)_scanlineIndex > MaxScanlines || (uint)_interruptMarkerCount > MaxInterruptMarkerCount ||
                (uint)_ra >= CrtcRasterAddressCount || (uint)_ma >= VideoMemoryAddressCount)
            {
                (_scanlineIndex, _interruptMarkerCount, _ra, _ma) = (0, 0, 0, 0);
                throw new InvalidDataException("The saved state has an impossible raster position.");
            }

            RebuildRendererCache();
        }
    }

    /// <summary>Forgets every pixel and draws the screen again, without moving the raster.</summary>
    internal void RedrawAll()
    {
        RebuildRendererCache();
        RenderStill();
        _stillPixels.CopyTo(_framePixels, 0);
        _stillPixels.CopyTo(_completedFramePixels, 0);
        _stillPixels.CopyTo(_finalPixels, 0);
        _finalValid = false;
        _videoRegistersDirty = true;
        _videoMemoryDirty = true;
        _videoMemoryDirtyNextFrame = true;
        _renderThisFrame = true;
        _renderNextFrame = true;
        _frameRenderStarted = _scanlineIndex > 0;
        _completedFrameRendered = !_frameRenderStarted;
    }

    public void MarkVideoMemoryDirty()
    {
        if (_frameRenderStarted)
        {
            _videoMemoryDirtyNextFrame = true;
        }
        else
        {
            _videoMemoryDirty = true;
            _renderThisFrame = true;
        }
    }

    public void MarkVideoRegistersDirty()
    {
        _videoRegistersDirty = true;
        if (_frameRenderStarted && !_renderThisFrame)
        {
            Array.Copy(_completedFramePixels, _framePixels, _framePixels.Length);
        }

        _renderThisFrame = true;
        if (_frameRenderStarted)
        {
            _renderNextFrame = true;
        }
    }

    private void RegisterPorts(PortableTvcPorts ports)
    {
        ports.AddPortWriter(0x00, PortWrite00H);
        ports.AddPortWriter(0x06, PortWrite06H);
        ports.AddPortWriter(0x60, (_, data) => SetPalettePort(0, data));
        ports.AddPortWriter(0x61, (_, data) => SetPalettePort(1, data));
        ports.AddPortWriter(0x62, (_, data) => SetPalettePort(2, data));
        ports.AddPortWriter(0x63, (_, data) => SetPalettePort(3, data));
        ports.AddPortWriter(0x70, (_, data) =>
        {
            byte registerAddress = (byte)(data & 0x1f);
            if (_registerAddress != registerAddress)
            {
                _registerAddress = registerAddress;
                MarkVideoRegistersDirty();
            }
        });
        ports.AddPortWriter(0x71, (_, data) =>
        {
            if (_registerAddress < _registers.Length && _registers[_registerAddress] != data)
            {
                _registers[_registerAddress] = data;
                MarkVideoRegistersDirty();
            }
        });
    }

    private void PortWrite00H(ushort address, byte data)
    {
        if (_borderColorPort != data)
        {
            _borderColorPort = data;
            UpdateBorderColor();
            MarkVideoRegistersDirty();
        }
    }

    private void PortWrite06H(ushort address, byte data)
    {
        byte mode = (byte)(data & 0x03);
        if (_graphicsModePort != mode)
        {
            _graphicsModePort = mode;
            MarkVideoRegistersDirty();
        }
    }

    private void InitializeDefaultRegisters()
    {
        _registers[MC6845_HTOTAL] = 99;
        _registers[MC6845_HDISPLAYED] = 64;
        _registers[MC6845_HSYNCPOS] = 82;
        _registers[MC6845_SYNCWIDTHS] = 0x28;
        _registers[MC6845_VTOTAL] = 77;
        _registers[MC6845_VTOTALADJ] = 0;
        _registers[MC6845_VDISPLAYED] = 64;
        _registers[MC6845_VSYNCPOS] = 70;
        _registers[MC6845_MAXSCANLINEADDR] = 3;
        _registers[MC6845_CURSORSTART] = 0x20;
        _registers[MC6845_STARTADDRHI] = 0;
        _registers[MC6845_STARTADDRLO] = 0;
    }

    private void InitializeDefaultPalette()
    {
        _borderColorPort = 0x00;
        _graphicsModePort = 0x00;
        _palettePorts[0] = 0x00;
        _palettePorts[1] = 0x55;
        _palettePorts[2] = 0x15;
        _palettePorts[3] = 0x51;
    }

    private void SetPalettePort(int index, byte data)
    {
        if (_palettePorts[index] != data)
        {
            _palettePorts[index] = data;
            MarkVideoRegistersDirty();
        }
    }

    public bool RenderScanline()
    {
        if (_scanlineIndex == 0)
        {
            _renderThisFrame = _renderThisFrame || _renderNextFrame || _videoRegistersDirty || _videoMemoryDirty;
            _renderNextFrame = false;
            _videoMemoryDirtyNextFrame = false;
            _frameRenderStarted = true;
            _completedFrameRendered = false;
            _interruptMarkerCount = 0;
            _overlayScanlineCursor = 0;
        }

        if (_videoRegistersDirty)
        {
            RebuildRendererCache();
            _videoRegistersDirty = false;
        }

        // Drive the expansion overlay line-by-line as the raster passes each line, so mid-frame
        // register changes (raster mode splits, per-line scroll) render at the right line.
        AdvanceOverlayScanlines();

        if (_scanlineIndex < ScanlineVSyncBackPorch)
        {
            _scanlineIndex++;
            return false;
        }

        RenderCurrentLine();

        _scanlineIndex++;

        if (_scanlineIndex < _cachedTotalVerticalLines)
        {
            return false;
        }

        _scanlineIndex = 0;
        _frameCounter++;
        if (_renderThisFrame)
        {
            RenderInterruptMarkers();
        }

        _videoMemoryDirty = _videoMemoryDirtyNextFrame;
        _videoMemoryDirtyNextFrame = false;
        _completedFrameRendered = _renderThisFrame;
        if (_renderThisFrame)
        {
            Array.Copy(_framePixels, _completedFramePixels, _framePixels.Length);
        }

        // Render any overlay lines the raster mapping did not reach (e.g. the very last line) so the
        // whole overlay is up to date before it is composited.
        FlushOverlayScanlines();
        ComposeFinalFrame();

        _renderThisFrame = false;
        _frameRenderStarted = false;
        return true;
    }

    private void RenderCurrentLine()
    {
        int frameLine = _scanlineIndex - ScanlineVSyncBackPorch;
        int frameLineLength = Width;

        if (_scanlineIndex == ScanlineVSyncBackPorch)
        {
            _ra = 0;
            _ma = ((_registers[MC6845_STARTADDRHI] & 0x3f) << 8) + _registers[MC6845_STARTADDRLO];
        }

        if (frameLine < Height / 2)
        {
            RenderVisibleLine(frameLine, frameLineLength);
        }
    }

    public HostVideoFrame GetCompletedFrame()
    {
        return _overlaySource is not null ? _finalFrame : _completedFrame;
    }

    /// <summary>
    /// The expansion overlay's raster-line counter (the TVC256k++ REG_Y): 21 during vertical retrace /
    /// top border, then +1 for each visible line, wrapping past 255, held at the last value through the
    /// bottom border. Read live during CPU execution, when <see cref="_scanlineIndex"/> tracks the line
    /// currently being drawn.
    /// </summary>
    public int OverlayRasterLine
    {
        get
        {
            int firstVisibleScanline = _cachedTotalVerticalLines - _cachedVsyncLinePosition;
            int line = _scanlineIndex - firstVisibleScanline;
            if (line < 0)
            {
                return 21; // vertical retrace / top border
            }

            int lastVisible = _cachedVisibleLineCount - 1;
            if (line > lastVisible)
            {
                line = lastVisible; // bottom border: hold the last value
            }

            return (21 + line) & 0xFF;
        }
    }

    /// <summary>
    /// Renders every overlay line the raster has reached but not yet handed to the overlay. Called each
    /// scanline: as the raster advances into the visible region, overlay line <c>N</c> is rendered when
    /// the raster passes it, capturing the card's register state at that vertical position.
    /// </summary>
    private void AdvanceOverlayScanlines()
    {
        if (_overlaySource is null || _cachedVisibleLineCount <= 0)
        {
            return;
        }

        int firstVisibleScanline = _cachedTotalVerticalLines - _cachedVsyncLinePosition;
        int rasterLine = _scanlineIndex - firstVisibleScanline;
        if (rasterLine < 0)
        {
            return; // still in vertical retrace / top border
        }

        if (rasterLine > _cachedVisibleLineCount)
        {
            rasterLine = _cachedVisibleLineCount; // past the visible region: everything is due
        }

        int overlayHeight = _overlaySource.Height;
        // A video-mode / scroll change written at REG_Y=R takes effect one line later on the real card,
        // and our raster counter is one line ahead of the CPU (it is bumped before the line's
        // instructions run), so an overlay line reflects register writes up to OverlayRegisterLatency
        // scanlines behind the raster. Demos rely on this (e.g. STARTLINE = 21 + row*8 - 1).
        int dueLine = (int)((long)(rasterLine + OverlayRegisterLatency) * overlayHeight / _cachedVisibleLineCount);
        if (dueLine > overlayHeight)
        {
            dueLine = overlayHeight;
        }

        while (_overlayScanlineCursor < dueLine)
        {
            _overlaySource.RenderScanline(_overlayScanlineCursor);
            _overlayScanlineCursor++;
        }
    }

    /// <summary>Renders any overlay lines still outstanding at frame end (top-to-bottom).</summary>
    private void FlushOverlayScanlines()
    {
        if (_overlaySource is null)
        {
            return;
        }

        int overlayHeight = _overlaySource.Height;
        while (_overlayScanlineCursor < overlayHeight)
        {
            _overlaySource.RenderScanline(_overlayScanlineCursor);
            _overlayScanlineCursor++;
        }
    }

    /// <summary>
    /// Installs (or clears, with <c>null</c>) an expansion graphics overlay composited over the TVC
    /// image. Only one overlay is supported at a time.
    /// </summary>
    public void SetOverlaySource(IPortableTvcVideoOverlay? overlaySource)
    {
        _overlaySource = overlaySource;
        _finalValid = false;
    }

    /// <summary>
    /// Recomposites <see cref="_finalPixels"/> from the TVC background and the overlay, but only when
    /// something changed. Called at the end of each frame.
    /// </summary>
    private void ComposeFinalFrame()
    {
        if (_overlaySource is null)
        {
            return;
        }

        bool overlayChanged = _overlaySource.Refresh();
        if (_finalValid && !_renderThisFrame && !overlayChanged)
        {
            return;
        }

        Array.Copy(_framePixels, _finalPixels, _finalPixels.Length);
        BlitOverlay(_overlaySource, _finalPixels);
        _finalValid = true;
    }

    /// <summary>
    /// Scales the overlay to the current visible screen rectangle (nearest-neighbour) and blends its
    /// opaque pixels over the background already copied into <paramref name="target"/>.
    /// </summary>
    private void BlitOverlay(IPortableTvcVideoOverlay overlay, int[] target)
    {
        int overlayWidth = overlay.Width;
        int overlayHeight = overlay.Height;
        if (overlayWidth <= 0 || overlayHeight <= 0)
        {
            return;
        }

        ReadOnlySpan<int> pixels = overlay.Pixels;
        if (pixels.Length < overlayWidth * overlayHeight)
        {
            return;
        }

        int destX = _cachedFirstVisiblePixel;
        int destWidth = _cachedDisplayedCharacters * 8;
        int firstVisibleScanline = _cachedTotalVerticalLines - _cachedVsyncLinePosition;
        int destY = (firstVisibleScanline - ScanlineVSyncBackPorch) * 2;
        int destHeight = _cachedVisibleLineCount * 2;
        if (destWidth <= 0 || destHeight <= 0)
        {
            return;
        }

        for (int dy = 0; dy < destHeight; dy++)
        {
            int frameY = destY + dy;
            if ((uint)frameY >= (uint)Height)
            {
                continue;
            }

            int overlayRow = (dy * overlayHeight / destHeight) * overlayWidth;
            int frameRow = frameY * Width;
            for (int dx = 0; dx < destWidth; dx++)
            {
                int frameX = destX + dx;
                if ((uint)frameX >= (uint)Width)
                {
                    continue;
                }

                int color = pixels[overlayRow + (dx * overlayWidth / destWidth)];
                if ((color & unchecked((int)0xff000000)) != 0)
                {
                    target[frameRow + frameX] = color;
                }
            }
        }
    }

    public M6845RegisterSnapshot CreateM6845RegisterSnapshot()
    {
        byte[] registers = new byte[MC6845RegisterCount];
        Array.Copy(_registers, registers, MC6845RegisterCount);
        return new M6845RegisterSnapshot(registers, _registerAddress);
    }

    private void RenderVisibleLine(int frameLine, int frameLineLength)
    {
        bool render = _renderThisFrame && _renderingEnabled;
        int lineStartVideoMemoryAddress = _ma;
        int frameBufferPosition = frameLine * Width * 2;

        if (_scanlineIndex < _cachedTotalVerticalLines - _cachedVsyncLinePosition || _scanlineIndex >= _cachedTotalVerticalLines - _cachedVsyncLinePosition + _cachedVisibleLineCount)
        {
            if (render)
            {
                FillScanlinePair(frameBufferPosition, frameLineLength, Width, _borderColor, _dimBorderColor);
            }

            return;
        }

        int pixelIndex = 0;
        if (render)
        {
            FillScanlinePair(frameBufferPosition, frameLineLength, _cachedFirstVisiblePixel, _borderColor, _dimBorderColor);
            frameBufferPosition += _cachedFirstVisiblePixel;
            pixelIndex = _cachedFirstVisiblePixel;
        }
        else
        {
            frameBufferPosition += _cachedFirstVisiblePixel;
        }

        if (render)
        {
            RenderDisplayBytes(ref frameBufferPosition, frameLineLength);
        }
        else
        {
            SkipDisplayBytes(_cachedDisplayedCharacters);
            frameBufferPosition += _cachedDisplayedCharacters * 8;
        }

        pixelIndex = _cachedRightBorderStartPixel;
        if (render)
        {
            FillScanlinePair(frameBufferPosition, frameLineLength, Width - pixelIndex, _borderColor, _dimBorderColor);
        }

        HandleCursorInterrupt(frameLine, lineStartVideoMemoryAddress);

        _ra++;
        if (_ra >= 4)
        {
            _ra = 0;
        }
        else
        {
            _ma = lineStartVideoMemoryAddress;
        }
    }

    private void RenderDisplayBytes(ref int frameBufferPosition, int frameLineLength)
    {
        byte[] videoMemory = _memory.VisibleVideoMemory;

        for (int characterIndex = 0; characterIndex < _cachedDisplayedCharacters; characterIndex++)
        {
            int videoMemoryAddress = GenerateAndIncrementVideoMemoryAddress();
            byte data = videoMemory[videoMemoryAddress & 0x3fff];

            switch (_graphicsModePort)
            {
                case 0:
                    RenderBytePixels(_graphics2BytePixels, _graphics2DimBytePixels, data, ref frameBufferPosition, frameLineLength);
                    break;
                case 1:
                    RenderBytePixels(_graphics4BytePixels, _graphics4DimBytePixels, data, ref frameBufferPosition, frameLineLength);
                    break;
                default:
                    RenderBytePixels(_graphics16BytePixels, _graphics16DimBytePixels, data, ref frameBufferPosition, frameLineLength);
                    break;
            }
        }
    }

    private void SkipDisplayBytes(int displayedCharacters)
    {
        _ma = (_ma + displayedCharacters) & (VideoMemoryAddressCount - 1);
    }

    private void HandleCursorInterrupt(int frameLine, int lineStartVideoMemoryAddress)
    {
        if ((_registers[MC6845_CURSORSTART] & 0x60) == 0x20)
        {
            return;
        }

        int cursorAddress = ((_registers[MC6845_CURSORHI] << 8) + _registers[MC6845_CURSORLO]) & 0x3fff;
        int cursorStartAddress = _registers[MC6845_CURSORSTART] & 0x1f;
        if (cursorStartAddress != _ra)
        {
            return;
        }

        if (!IsAddressInRenderedSpan(lineStartVideoMemoryAddress, _ma, cursorAddress))
        {
            return;
        }

        if (!_renderingStill)
        {
            _interrupt.GenerateCursorSoundInterrupt();
        }

        CollectInterruptMarker(frameLine);
    }

    private void CollectInterruptMarker(int frameLine)
    {
        if (_interruptMarkerMode == TvcInterruptMarkerMode.Off || _interruptMarkerCount >= MaxInterruptMarkerCount)
        {
            return;
        }

        _interruptMarkerScanlines[_interruptMarkerCount++] = frameLine * 2;
    }

    private static bool IsAddressInRenderedSpan(int startAddress, int endAddress, int address)
    {
        return startAddress <= endAddress
            ? address >= startAddress && address < endAddress
            : address >= startAddress || address < endAddress;
    }

    private void RenderInterruptMarkers()
    {
        if (_interruptMarkerMode == TvcInterruptMarkerMode.Off)
        {
            return;
        }

        for (int i = 0; i < _interruptMarkerCount; i++)
        {
            int scanline = _interruptMarkerScanlines[i];
            switch (_interruptMarkerMode)
            {
                case TvcInterruptMarkerMode.LeftArrow:
                    RenderLeftInterruptArrow(scanline);
                    break;
                case TvcInterruptMarkerMode.RightArrow:
                    RenderRightInterruptArrow(scanline);
                    break;
                case TvcInterruptMarkerMode.HorizontalLine:
                    RenderInterruptHorizontalLine(scanline);
                    break;
            }
        }
    }

    private void RenderLeftInterruptArrow(int scanline)
    {
        for (int dy = -4; dy <= 4; dy++)
        {
            int y = scanline + dy;
            if ((uint)y >= Height)
            {
                continue;
            }

            int width = 5 - Math.Abs(dy);
            int rowOffset = y * Width;
            for (int x = 0; x < width; x++)
            {
                _framePixels[rowOffset + x] = InterruptMarkerColor;
            }
        }
    }

    private void RenderRightInterruptArrow(int scanline)
    {
        for (int dy = -4; dy <= 4; dy++)
        {
            int y = scanline + dy;
            if ((uint)y >= Height)
            {
                continue;
            }

            int width = 5 - Math.Abs(dy);
            int rowOffset = y * Width;
            for (int x = 0; x < width; x++)
            {
                _framePixels[rowOffset + Width - 1 - x] = InterruptMarkerColor;
            }
        }
    }

    private void RenderInterruptHorizontalLine(int scanline)
    {
        if ((uint)scanline >= Height)
        {
            return;
        }

        int rowOffset = scanline * Width;
        for (int x = 0; x < Width; x++)
        {
            _framePixels[rowOffset + x] = BlendOver(_framePixels[rowOffset + x], InterruptMarkerLineColor);
        }
    }

    private void UpdateGraphics4Palette()
    {
        _graphics4Colors[0] = ColorRegisterToColor(_palettePorts[0]);
        _graphics4Colors[1] = ColorRegisterToColor(_palettePorts[2]);
        _graphics4Colors[16] = ColorRegisterToColor(_palettePorts[1]);
        _graphics4Colors[17] = ColorRegisterToColor(_palettePorts[3]);
        _graphics4DimColors[0] = ConvertDimScanlineColor(_graphics4Colors[0]);
        _graphics4DimColors[1] = ConvertDimScanlineColor(_graphics4Colors[1]);
        _graphics4DimColors[16] = ConvertDimScanlineColor(_graphics4Colors[16]);
        _graphics4DimColors[17] = ConvertDimScanlineColor(_graphics4Colors[17]);
    }

    private void RebuildRendererCache()
    {
        UpdateCrtcGeometryCache();
        UpdateBorderColor();
        UpdateGraphics2Palette();
        UpdateGraphics4Palette();
        UpdateBytePixelTables();
    }

    private void UpdateCrtcGeometryCache()
    {
        _cachedCharacterLineCount = (_registers[MC6845_MAXSCANLINEADDR] & 0x1f) + 1;
        _cachedTotalVerticalLines = ((_registers[MC6845_VTOTAL] & 0x7f) + 1) * _cachedCharacterLineCount + (_registers[MC6845_VTOTALADJ] & 0x1f);
        if (_cachedTotalVerticalLines < 310 || _cachedTotalVerticalLines > 320)
        {
            _cachedTotalVerticalLines = 312;
        }

        _cachedVsyncLinePosition = ((_registers[MC6845_VSYNCPOS] & 0x7f) + 1) * _cachedCharacterLineCount;
        _cachedVisibleLineCount = (_registers[MC6845_VDISPLAYED] & 0x7f) * _cachedCharacterLineCount;
        _cachedFirstVisiblePixel = ((_registers[MC6845_HTOTAL] + 1) - (_registers[MC6845_HSYNCPOS] + 1)) * 8 - PixelHSyncBackPorch;
        if (_cachedFirstVisiblePixel < 0)
        {
            _cachedFirstVisiblePixel = 0;
        }

        _cachedDisplayedCharacters = _registers[MC6845_HDISPLAYED];
        _cachedRightBorderStartPixel = _cachedFirstVisiblePixel + _cachedDisplayedCharacters * 8;
    }

    private void UpdateBorderColor()
    {
        _borderColor = BorderColorRegisterToColor(_borderColorPort);
        _dimBorderColor = ConvertDimScanlineColor(_borderColor);
    }

    private void UpdateGraphics2Palette()
    {
        _graphics2Color0 = ColorRegisterToColor(_palettePorts[0]);
        _graphics2Color1 = ColorRegisterToColor(_palettePorts[1]);
        _graphics2DimColor0 = ConvertDimScanlineColor(_graphics2Color0);
        _graphics2DimColor1 = ConvertDimScanlineColor(_graphics2Color1);
    }

    private void UpdateBytePixelTables()
    {
        for (int data = 0; data < 256; data++)
        {
            UpdateGraphics2BytePixelTable(data);
            UpdateGraphics4BytePixelTable(data);
            UpdateGraphics16BytePixelTable(data);
        }
    }

    private void UpdateGraphics2BytePixelTable(int data)
    {
        int pixelIndex = 0;
        for (int bit = 7; bit >= 0; bit--)
        {
            bool set = (data & (1 << bit)) != 0;
            _graphics2BytePixels[data, pixelIndex] = set ? _graphics2Color1 : _graphics2Color0;
            _graphics2DimBytePixels[data, pixelIndex] = set ? _graphics2DimColor1 : _graphics2DimColor0;
            pixelIndex++;
        }
    }

    private void UpdateGraphics4BytePixelTable(int data)
    {
        SetRepeatedBytePixels(_graphics4BytePixels, _graphics4DimBytePixels, data, 0, 2, (data >> 3) & 0x11, _graphics4Colors, _graphics4DimColors);
        SetRepeatedBytePixels(_graphics4BytePixels, _graphics4DimBytePixels, data, 2, 2, (data >> 2) & 0x11, _graphics4Colors, _graphics4DimColors);
        SetRepeatedBytePixels(_graphics4BytePixels, _graphics4DimBytePixels, data, 4, 2, (data >> 1) & 0x11, _graphics4Colors, _graphics4DimColors);
        SetRepeatedBytePixels(_graphics4BytePixels, _graphics4DimBytePixels, data, 6, 2, data & 0x11, _graphics4Colors, _graphics4DimColors);
    }

    private void UpdateGraphics16BytePixelTable(int data)
    {
        SetRepeatedBytePixels(_graphics16BytePixels, _graphics16DimBytePixels, data, 0, 4, (data >> 1) & 0x55, _graphics16Colors, _graphics16DimColors);
        SetRepeatedBytePixels(_graphics16BytePixels, _graphics16DimBytePixels, data, 4, 4, data & 0x55, _graphics16Colors, _graphics16DimColors);
    }

    private static void SetRepeatedBytePixels(int[,] pixels, int[,] dimPixels, int data, int startPixel, int repeatCount, int colorIndex, int[] colors, int[] dimColors)
    {
        int color = colors[colorIndex];
        int dimColor = dimColors[colorIndex];
        for (int i = 0; i < repeatCount; i++)
        {
            pixels[data, startPixel + i] = color;
            dimPixels[data, startPixel + i] = dimColor;
        }
    }

    private void RenderBytePixels(int[,] pixels, int[,] dimPixels, byte data, ref int position, int lineLength)
    {
        int dimPosition = position + lineLength;
        for (int i = 0; i < 8; i++)
        {
            _framePixels[position + i] = pixels[data, i];
        }

        for (int i = 0; i < 8; i++)
        {
            _framePixels[dimPosition + i] = dimPixels[data, i];
        }

        position += 8;
    }

    private void FillScanlinePair(int position, int lineLength, int pixelCount, int color, int dimColor)
    {
        int normalScanlinePosition = position;
        int dimScanlinePosition = position + lineLength;

        for (int i = 0; i < pixelCount; i++)
        {
            _framePixels[normalScanlinePosition + i] = color;
        }

        for (int i = 0; i < pixelCount; i++)
        {
            _framePixels[dimScanlinePosition + i] = dimColor;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GenerateAndIncrementVideoMemoryAddress()
    {
        int address = s_videoMemoryAddressLookup[((_ra & 0x03) << 14) | _ma];
        _ma = (_ma + 1) & (VideoMemoryAddressCount - 1);
        return address;
    }

    private static int[] BuildVideoMemoryAddressLookup()
    {
        int[] lookup = new int[CrtcRasterAddressCount * VideoMemoryAddressCount];

        for (int ra = 0; ra < CrtcRasterAddressCount; ra++)
        {
            int lookupOffset = ra << 14;
            for (int ma = 0; ma < VideoMemoryAddressCount; ma++)
            {
                lookup[lookupOffset | ma] = (ma & 0x3f) + (ra << 6) + ((ma << 2) & 0x3f00);
            }
        }

        return lookup;
    }

    private void FillColorCache()
    {
        for (int i = 0; i < _tvcColors.Length; i++)
        {
            int graphics16ColorIndex = 0;
            int index = i;

            for (int j = 0; j < 4; j++)
            {
                graphics16ColorIndex <<= 2;
                if ((index & 0x08) != 0)
                {
                    graphics16ColorIndex |= 0x01;
                }

                index <<= 1;
            }

            _graphics16Colors[graphics16ColorIndex] = _tvcColors[i];
            _graphics16DimColors[graphics16ColorIndex] = ConvertDimScanlineColor(_tvcColors[i]);
        }
    }

    private int ColorRegisterToColor(byte register)
    {
        byte colorIndex = 0;

        if ((register & 0x40) != 0) colorIndex |= 0x08;
        if ((register & 0x10) != 0) colorIndex |= 0x04;
        if ((register & 0x04) != 0) colorIndex |= 0x02;
        if ((register & 0x01) != 0) colorIndex |= 0x01;

        return _tvcColors[colorIndex];
    }

    private int BorderColorRegisterToColor(byte register)
    {
        byte colorIndex = 0;

        if ((register & 0x80) != 0) colorIndex |= 0x08;
        if ((register & 0x20) != 0) colorIndex |= 0x04;
        if ((register & 0x08) != 0) colorIndex |= 0x02;
        if ((register & 0x02) != 0) colorIndex |= 0x01;

        return _tvcColors[colorIndex];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ConvertDimScanlineColor(int color)
    {
        int retColor = color & unchecked((int)0xff000000);
        retColor |= DimScanlineColorMultiplier * (color & 0x000000ff) / 256;
        retColor |= (DimScanlineColorMultiplier * ((color >> 8) & 0x000000ff) / 256) << 8;
        retColor |= (DimScanlineColorMultiplier * ((color >> 16) & 0x000000ff) / 256) << 16;
        return retColor;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int BlendOver(int background, int foreground)
    {
        int alpha = (foreground >> 24) & 0xff;
        int inverseAlpha = 255 - alpha;
        int blue = (((foreground & 0x000000ff) * alpha) + ((background & 0x000000ff) * inverseAlpha)) / 255;
        int green = ((((foreground >> 8) & 0x000000ff) * alpha) + (((background >> 8) & 0x000000ff) * inverseAlpha)) / 255;
        int red = ((((foreground >> 16) & 0x000000ff) * alpha) + (((background >> 16) & 0x000000ff) * inverseAlpha)) / 255;
        return unchecked((int)0xff000000) | blue | (green << 8) | (red << 16);
    }
}

public enum TvcInterruptMarkerMode
{
    Off,
    LeftArrow,
    RightArrow,
    HorizontalLine
}
