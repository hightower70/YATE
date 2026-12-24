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
    public const int Height = 288; // twice as high on the display
    public const int ScanlineVSyncBackPorch = 24;
    public const int PixelHSyncBackPorch = 130;
    private const int VideoMemoryAddressCount = 0x4000;
    private const int CrtcRasterAddressCount = 4;
    private const int CharacterPixels = 8;
    private const int LineCharacters = 100;
    private const int MaxInterruptMarkerCount = 16;
    private const int MaxScanlines = 320;
    private const int InterruptMarkerColor = unchecked((int)0xffffffff);
    private const int InterruptMarkerLineColor = unchecked((int)0x80ffffff);

    private static readonly int[] s_videoMemoryAddressLookup = BuildVideoMemoryAddressLookup();

    // The colour numbers of the eight pixels of every byte, four bits each, the leftmost pixel lowest. They index the
    // palette, or in 16 colours the machine's own colours, so a changed palette leaves them as they are.
    private static readonly uint[] s_graphics2Pixels = BuildPixelTable((data, pixel) => data >> (7 - pixel) & 1);
    private static readonly uint[] s_graphics4Pixels = BuildPixelTable((data, pixel) =>
        (data >> (3 - pixel / 2) & 1) << 1 | (data >> (7 - pixel / 2) & 1));
    private static readonly uint[] s_graphics16Pixels = BuildPixelTable((data, pixel) =>
    {
        int bits = pixel < 4 ? data >> 1 : data; // intensity, green, red and blue in bits 6, 4, 2 and 0
        return (bits >> 6 & 1) << 3 | (bits >> 4 & 1) << 2 | (bits >> 2 & 1) << 1 | (bits & 1);
    });

    private static readonly int[] s_twoGreys = [unchecked((int)0xff000000), unchecked((int)0xffffffff)];
    private static readonly int[] s_fourGreys =
        [unchecked((int)0xff000000), unchecked((int)0xff606060), unchecked((int)0xffa8a8a8), unchecked((int)0xffffffff)];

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
    private bool _renderingEnabled = true;

    // Expansion graphics overlay (e.g. TVC256k++). When present, the TVC image in _framePixels is the
    // background; _finalPixels holds the background composited with the overlay and is what the host
    // sees. Recomposited only when the background or the overlay changed.
    private readonly int[] _finalPixels = new int[Width * Height];
    private readonly HostVideoFrame _finalFrame;
    private IPortableTvcVideoOverlay? _overlaySource;
    private readonly List<IPortableTvcVideoOverlay> _overlaySources = new();
    private bool _finalValid;
    private readonly byte[] _registers = new byte[MC6845RegisterCount];
    private readonly byte[] _palettePorts = new byte[PaletteColorCount];
    private int _borderColor;
    private readonly int[] _paletteColors = new int[PaletteColorCount];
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
    private Line _line;
    private bool _isLineActive;
    private ulong _lineStart;
    private readonly Func<ulong> _getWriteTime;
    private int _scanlineIndex;
    private int _overlayScanlineCursor; // next overlay line the raster hook still owes RenderScanline
    private const int OverlayRegisterLatency = 2; // scanlines a card register write lags the overlay raster
    private int _ra;
    private int _ma;
    private uint _frameCounter;
    private bool _videoRegistersDirty = true;
    private bool _renderThisFrame = true;
    private bool _renderNextFrame;
    private bool _frameRenderStarted;
    private int _interruptMarkerCount;
    private TvcInterruptMarkerMode _interruptMarkerMode = TvcInterruptMarkerMode.LeftArrow;

    // Where in the frame the mode, the palette and the border changed, so a picture drawn in the middle of a frame
    // (RenderStill) has the colours of every line: this frame's changes above the beam, the last frame's below it.
    private const int MaxColourChanges = 256;
    private ColourChange[] _colourChanges = new ColourChange[MaxColourChanges];
    private ColourChange[] _lastFrameColourChanges = new ColourChange[MaxColourChanges];
    private int _colourChangeCount;
    private int _lastFrameColourChangeCount;
    private ColourChange _frameStartColours;
    private bool _frameStartColoursKnown;

    public PortableTvcVideo(PortableTvcMemory memory, PortableTvcPorts ports, PortableTvcInterrupt interrupt, Func<ulong> getWriteTime)
    {
        _memory = memory;
        _getWriteTime = getWriteTime;
        _interrupt = interrupt;
        _completedFrame = new HostVideoFrame(_framePixels, Width, Height, Width * sizeof(uint), HostVideoPixelFormat.Bgr32);
        _stillFrame = new HostVideoFrame(_stillPixels, Width, Height, Width * sizeof(uint), HostVideoPixelFormat.Bgr32);
        _finalFrame = new HostVideoFrame(_finalPixels, Width, Height, Width * sizeof(uint), HostVideoPixelFormat.Bgr32);
        _memory.PictureChanging += BeforeChange;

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

    /// <summary>The offset of the upper left byte of the screen in its video page.</summary>
    public int StartOffset =>
        s_videoMemoryAddressLookup[(_registers[MC6845_STARTADDRHI] & 0x3f) << 8 | _registers[MC6845_STARTADDRLO]] & (VideoMemoryAddressCount - 1);

    public byte[] M6845Registers => _registers;
    public byte M6845RegisterAddress => _registerAddress;
    public TvcInterruptMarkerMode InterruptMarkerMode
    {
        get => _interruptMarkerMode;
        set
        {
            if (_interruptMarkerMode != value)
            {
                BeforeChange();
                _interruptMarkerMode = value;
            }
        }
    }

    public void Reset()
    {
        _scanlineIndex = 0;
        _ra = 0;
        _ma = 0;
        _isLineActive = false;
        InterruptDue = ulong.MaxValue;
        _videoRegistersDirty = true;
        _renderThisFrame = true;
        _renderNextFrame = false;
        _frameRenderStarted = false;
        _finalValid = false;
        ForgetColourChanges();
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
                BeforeChange();
                _renderingEnabled = value;
            }
        }
    }

    /// <summary>
    /// Draws the whole screen from the current video memory and 6845 registers into a separate buffer. The raster
    /// position, the interrupts and the frame being drawn are not touched. Each line gets the mode, palette and border
    /// it had: in the middle of a frame those of this frame above the beam and of the last frame below it.
    /// </summary>
    public HostVideoFrame RenderStill()
    {
        int[] framePixels = _framePixels;
        var state = (_line, _scanlineIndex, _ra, _ma, _renderThisFrame, _renderingEnabled, _interruptMarkerCount);
        ColourChange colours = CurrentColours(0, 0);
        List<ColourChange> changes = CollectFrameColours(out ColourChange startColours);
        SetColours(startColours);
        int next = 0;
        int[] markers = (int[])_interruptMarkerScanlines.Clone();
        if (_videoRegistersDirty)
        {
            RebuildRendererCache();
        }

        Array.Clear(_stillPixels);
        _framePixels = _stillPixels;
        _renderThisFrame = true;
        _renderingEnabled = true;
        _interruptMarkerCount = 0;
        for (_scanlineIndex = ScanlineVSyncBackPorch - 1; _scanlineIndex < _cachedTotalVerticalLines; _scanlineIndex++)
        {
            StartLine();
            while (next < changes.Count && changes[next].Scanline <= _scanlineIndex)
            {
                DrawTo(changes[next].Scanline < _scanlineIndex ? 0 : changes[next].Character);
                SetColours(changes[next++]);
            }

            DrawTo(LineCharacters);
            if (FindCursor() >= 0)
            {
                CollectInterruptMarker();
            }
        }

        RenderInterruptMarkers();
        if (_overlaySource is not null)
        {
            BlitOverlay(_overlaySource, _stillPixels);
        }

        SetColours(colours);
        _framePixels = framePixels;
        (_line, _scanlineIndex, _ra, _ma, _renderThisFrame, _renderingEnabled, _interruptMarkerCount) = state;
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
            ForgetColourChanges();
        }
    }

    /// <summary>After loading a state: finds the place in the line again, which is not part of the state.</summary>
    /// <param name="lineStart">Null between two lines.</param>
    internal void ResumeFrame(bool isFrameActive, ulong? lineStart, ulong now)
    {
        _frameRenderStarted = isFrameActive;
        _isLineActive = lineStart is not null;
        _lineStart = lineStart ?? 0;
        InterruptDue = ulong.MaxValue;
        if (!_isLineActive)
        {
            return;
        }

        // The addresses are already those of the next line.
        int index = (_scanlineIndex == 0 ? _cachedTotalVerticalLines : _scanlineIndex) - 1;
        bool hasPicture = HasPicture(index);
        _line = new Line
        {
            Row = index - ScanlineVSyncBackPorch,
            Ra = (_ra + CrtcRasterAddressCount - 1) % CrtcRasterAddressCount,
            Ma = _ra == 0 ? (_ma - _cachedDisplayedCharacters) & (VideoMemoryAddressCount - 1) : _ma,
            FirstPixel = _cachedFirstVisiblePixel,
            PictureCharacters = hasPicture ? _cachedDisplayedCharacters : 0,
            Beam = GetCharactersAt(now)
        };
        UpdateInterruptDue(now);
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
        _renderThisFrame = true;
        _renderNextFrame = true;
    }

    /// <summary>
    /// To be called before anything that changes the picture: the beam draws what it has passed so far as it was, and the
    /// rest of this frame and the next one are drawn again.
    /// </summary>
    private void BeforeChange()
    {
        if (_isLineActive)
        {
            DrawTo(GetCharactersAt(_getWriteTime()));
        }

        if (_frameRenderStarted)
        {
            _renderNextFrame = true;
            if (!_renderThisFrame && _renderingEnabled)
            {
                Array.Copy(_completedFramePixels, _framePixels, _framePixels.Length);
            }
        }

        _renderThisFrame = true;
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
            _registerAddress = (byte)(data & 0x1f); // changes nothing in the picture
        });
        ports.AddPortReader(0x71, PortRead71H);
        ports.AddPortWriter(0x71, (_, data) =>
        {
            if (_registerAddress < _registers.Length && _registers[_registerAddress] != data)
            {
                BeforeChange();
                _registers[_registerAddress] = data;
                _videoRegistersDirty = true; // for the next line
                if (_isLineActive && _registerAddress is MC6845_CURSORSTART or MC6845_CURSORHI or MC6845_CURSORLO)
                {
                    UpdateInterruptDue(_getWriteTime());
                }
            }
        });
    }

    /// <summary>Only the cursor and light pen registers of an MC6845 can be read. The TVC has no light pen.</summary>
    private void PortRead71H(ushort address, ref byte data)
    {
        data = _registerAddress switch
        {
            MC6845_CURSORHI => (byte)(_registers[MC6845_CURSORHI] & 0x3f),
            MC6845_CURSORLO => _registers[MC6845_CURSORLO],
            _ => 0
        };
    }

    private void PortWrite00H(ushort address, byte data)
    {
        if (_borderColorPort != data)
        {
            BeforeChange();
            _borderColorPort = data;
            UpdateBorderColor();
            RecordColourChange();
        }
    }

    private void PortWrite06H(ushort address, byte data)
    {
        byte mode = (byte)(data & 0x03);
        if (_graphicsModePort != mode)
        {
            BeforeChange();
            _graphicsModePort = mode;
            RecordColourChange();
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
            BeforeChange();
            _palettePorts[index] = data;
            UpdatePalette();
            RecordColourChange();
        }
    }

    /// <summary>When the cursor of the 6845 will cause an interrupt in this line, if it does.</summary>
    internal ulong InterruptDue { get; private set; } = ulong.MaxValue;

    /// <summary>To be called as soon as <see cref="InterruptDue"/> is reached.</summary>
    internal void RaiseInterrupt()
    {
        InterruptDue = ulong.MaxValue;
        _interrupt.GenerateCursorSoundInterrupt(TvcInterruptSources.Cursor);
        CollectInterruptMarker();
    }

    /// <summary>
    /// The beam starts a line. Its characters are drawn later, by <see cref="EndScanline"/> or just before something
    /// changes.
    /// </summary>
    /// <returns>True for the last line of the frame.</returns>
    internal bool BeginScanline(ulong lineStart)
    {
        if (_scanlineIndex == 0)
        {
            _renderThisFrame |= _renderNextFrame;
            _renderNextFrame = false;
            _frameRenderStarted = true;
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
        foreach (IPortableTvcVideoOverlay overlay in _overlaySources) // a hidden one runs on too
        {
            overlay.StartRasterLine(_scanlineIndex - (_cachedTotalVerticalLines - _cachedVsyncLinePosition), _scanlineIndex == 0);
        }

        AdvanceOverlayScanlines();

        _lineStart = lineStart;
        _isLineActive = true;
        StartLine();
        UpdateInterruptDue(lineStart);
        _scanlineIndex++;
        if (_scanlineIndex < _cachedTotalVerticalLines)
        {
            return false;
        }

        _scanlineIndex = 0;

        return true;
    }

    internal void EndScanline(bool isLastOfFrame)
    {
        if (InterruptDue != ulong.MaxValue)
        {
            RaiseInterrupt(); // the CPU did nothing since then
        }

        DrawTo(LineCharacters);
        _isLineActive = false;
        if (isLastOfFrame)
        {
            EndFrame();
        }
    }

    private void EndFrame()
    {
        _frameCounter++;
        if (_renderThisFrame)
        {
            RenderInterruptMarkers();
        }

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
        StartColourFrame();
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
        if (!_overlaySource.IsScaled)
        {
            dueLine = rasterLine + 1; // the line that starts now
        }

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
    /// Installs an expansion graphics overlay composited over the TVC image. Only the one installed last
    /// is seen.
    /// </summary>
    public void AddOverlaySource(IPortableTvcVideoOverlay overlaySource)
    {
        _overlaySources.Add(overlaySource);
        SelectOverlaySource();
    }

    public void RemoveOverlaySource(IPortableTvcVideoOverlay overlaySource)
    {
        _overlaySources.Remove(overlaySource);
        SelectOverlaySource();
    }

    private void SelectOverlaySource()
    {
        _overlaySource = _overlaySources.Count == 0 ? null : _overlaySources[^1];
        _overlayScanlineCursor = 0;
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
        int destY = firstVisibleScanline - ScanlineVSyncBackPorch;
        int destHeight = _cachedVisibleLineCount;
        if (!overlay.IsScaled)
        {
            destWidth = Math.Min(destWidth, overlayWidth);
            destHeight = Math.Min(destHeight, overlayHeight);
            (overlayWidth, overlayHeight) = (destWidth, destHeight);
        }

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

            int overlayRow = (dy * overlayHeight / destHeight) * overlay.Width;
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

    /// <summary>T-states of a raster line: 100 characters of 2.</summary>
    public const int LineTStates = LineCharacters * 2;

    /// <summary>Raster lines of a frame, usually 312.</summary>
    public int TotalLines => _cachedTotalVerticalLines;

    /// <summary>
    /// Where the beam draws a character of a raster line (as in <see cref="GetBeam"/>) in the picture of <see cref="Width"/>
    /// × <see cref="Height"/> pixels, as the 6845 is set now; null if that is outside the picture.
    /// </summary>
    public (int X, int Row)? GetPicturePosition(int line, int character)
    {
        int scanline = (line + _cachedTotalVerticalLines - _cachedVsyncLinePosition) % _cachedTotalVerticalLines;
        int row = scanline - ScanlineVSyncBackPorch;
        int x = _cachedFirstVisiblePixel + character * CharacterPixels;
        if (x >= Width)
        {
            // The end of a line is drawn at the start of the next one, as the beam goes on there.
            x -= LineCharacters * CharacterPixels;
            row++;
        }

        return x is >= 0 and < Width && row is >= 0 and < Height ? (x, row) : null;
    }

    /// <summary>Character n is fetched at T-state 2n + 1 of its line: the CPU and the picture use the video memory in turns.</summary>
    private int GetCharactersAt(ulong time) => (int)Math.Min((time - _lineStart + 1) / 2, LineCharacters);

    /// <summary>
    /// Where the beam is at a time in the current instruction, which may end in the next line: the line as in
    /// <see cref="RasterLine"/> and the character, 0 to 99.
    /// </summary>
    internal (int Line, int Character) GetBeam(ulong time)
    {
        int characters = _isLineActive ? (int)((time - _lineStart + 1) / 2) : 0;

        return ((RasterLine + characters / LineCharacters) % _cachedTotalVerticalLines, characters % LineCharacters);
    }

    private bool HasPicture(int scanlineIndex)
    {
        int first = _cachedTotalVerticalLines - _cachedVsyncLinePosition;

        return scanlineIndex >= first && scanlineIndex < first + _cachedVisibleLineCount;
    }

    private void StartLine()
    {
        if (_scanlineIndex == _cachedTotalVerticalLines - _cachedVsyncLinePosition)
        {
            _ra = 0;
            _ma = ((_registers[MC6845_STARTADDRHI] & 0x3f) << 8) + _registers[MC6845_STARTADDRLO];
        }

        int previousFirstPixel = _line.FirstPixel;
        bool hasPicture = HasPicture(_scanlineIndex);
        _line = new Line
        {
            Row = _scanlineIndex - ScanlineVSyncBackPorch,
            Ra = _ra,
            Ma = _ma,
            FirstPixel = _cachedFirstVisiblePixel,
            PictureCharacters = hasPicture ? _cachedDisplayedCharacters : 0
        };
        if (_line.FirstPixel > previousFirstPixel)
        {
            FillPixels(_line.Row, 0, _line.FirstPixel); // the picture has just moved to the right
        }

        if (!hasPicture)
        {
            return;
        }

        _ra = (_ra + 1) % CrtcRasterAddressCount;
        if (_ra == 0)
        {
            _ma = (_ma + _cachedDisplayedCharacters) & (VideoMemoryAddressCount - 1);
        }
    }

    /// <summary>
    /// Draws the characters of the line up to the given one. First comes the picture, then the right border, and after the
    /// retrace the left border, which is already that of the next row.
    /// </summary>
    private void DrawTo(int end)
    {
        int start = _line.Beam;
        if (end <= start)
        {
            return;
        }

        _line.Beam = end;
        int pictureEnd = Math.Min(end, _line.PictureCharacters);
        if (start < pictureEnd)
        {
            DrawPicture(start, pictureEnd);
        }

        start = Math.Max(start, _line.PictureCharacters);
        if (start < end)
        {
            FillPixels(_line.Row, _line.FirstPixel + start * CharacterPixels, _line.FirstPixel + end * CharacterPixels);
            FillPixels(
                _line.Row + 1, _line.FirstPixel + (start - LineCharacters) * CharacterPixels,
                _line.FirstPixel + (end - LineCharacters) * CharacterPixels);
        }
    }

    private void DrawPicture(int start, int end)
    {
        end = Math.Min(end, (Width - _line.FirstPixel) / CharacterPixels);
        if (!_renderThisFrame || !_renderingEnabled || (uint)_line.Row >= Height || start >= end)
        {
            return;
        }

        byte[] videoMemory = _memory.VisibleVideoMemory;
        (uint[] pixels, int[] colors) = _graphicsModePort switch
        {
            0 => (s_graphics2Pixels, _paletteColors),
            1 => (s_graphics4Pixels, _paletteColors),
            _ => (s_graphics16Pixels, _tvcColors)
        };

        int position = _line.Row * Width + _line.FirstPixel + start * CharacterPixels;
        int lookupOffset = _line.Ra << 14;
        for (int character = start; character < end; character++)
        {
            int address = s_videoMemoryAddressLookup[lookupOffset | (_line.Ma + character) & (VideoMemoryAddressCount - 1)];
            uint colorNumbers = pixels[videoMemory[address & 0x3fff]];
            Span<int> target = _framePixels.AsSpan(position, CharacterPixels);
            for (int i = 0; i < CharacterPixels; i++)
            {
                target[i] = colors[(int)(colorNumbers >> (4 * i)) & 0x0f];
            }

            position += CharacterPixels;
        }
    }

    /// <summary>Draws bytes one after the other, eight pixels each, in the current colours.</summary>
    /// <param name="mode">0, 1 and 2 have 2, 4 and 16 colours.</param>
    /// <param name="inGrey">Use greys instead of the palette.</param>
    internal void DrawBytes(ReadOnlySpan<byte> bytes, int mode, bool inGrey, Span<int> target)
    {
        uint[] pixels = mode switch
        {
            0 => s_graphics2Pixels,
            1 => s_graphics4Pixels,
            _ => s_graphics16Pixels
        };
        int[] colors = mode switch
        {
            > 1 => _tvcColors,
            0 when inGrey => s_twoGreys,
            1 when inGrey => s_fourGreys,
            _ => Array.ConvertAll(_palettePorts, ColorRegisterToColor)
        };
        for (int i = 0; i < bytes.Length; i++)
        {
            uint colorNumbers = pixels[bytes[i]];
            for (int pixel = 0; pixel < CharacterPixels; pixel++)
            {
                target[i * CharacterPixels + pixel] = colors[(int)(colorNumbers >> (4 * pixel)) & 0x0f];
            }
        }
    }

    private void FillPixels(int row, int left, int right)
    {
        left = Math.Max(left, 0);
        right = Math.Min(right, Width);
        if (left < right && (uint)row < Height && _renderThisFrame && _renderingEnabled)
        {
            _framePixels.AsSpan(row * Width + left, right - left).Fill(_borderColor);
        }
    }

    /// <summary>The character of the line at which the cursor causes an interrupt, or -1.</summary>
    private int FindCursor()
    {
        if ((_registers[MC6845_CURSORSTART] & 0x60) == 0x20 || (_registers[MC6845_CURSORSTART] & 0x1f) != _line.Ra)
        {
            return -1;
        }

        int cursorAddress = ((_registers[MC6845_CURSORHI] << 8) + _registers[MC6845_CURSORLO]) & (VideoMemoryAddressCount - 1);
        int character = (cursorAddress - _line.Ma) & (VideoMemoryAddressCount - 1);

        return character < _line.PictureCharacters ? character : -1;
    }

    private void UpdateInterruptDue(ulong now)
    {
        if (InterruptDue <= now)
        {
            return; // the beam has reached it within this instruction
        }

        int character = FindCursor();
        ulong due = _lineStart + 2 * (ulong)character + 1;
        InterruptDue = character >= 0 && due > now ? due : ulong.MaxValue;
    }

    private void CollectInterruptMarker()
    {
        if (_interruptMarkerMode == TvcInterruptMarkerMode.Off || _interruptMarkerCount >= MaxInterruptMarkerCount)
        {
            return;
        }

        _interruptMarkerScanlines[_interruptMarkerCount++] = _line.Row;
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
        for (int dy = -2; dy <= 2; dy++)
        {
            int y = scanline + dy;
            if ((uint)y >= Height)
            {
                continue;
            }

            int width = 5 - 2 * Math.Abs(dy);
            int rowOffset = y * Width;
            for (int x = 0; x < width; x++)
            {
                _framePixels[rowOffset + x] = InterruptMarkerColor;
            }
        }
    }

    private void RenderRightInterruptArrow(int scanline)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            int y = scanline + dy;
            if ((uint)y >= Height)
            {
                continue;
            }

            int width = 5 - 2 * Math.Abs(dy);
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

    private void RebuildRendererCache()
    {
        UpdateCrtcGeometryCache();
        UpdateBorderColor();
        UpdatePalette();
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
    }

    private void UpdateBorderColor()
    {
        _borderColor = BorderColorRegisterToColor(_borderColorPort);
    }

    private void UpdatePalette()
    {
        for (int i = 0; i < PaletteColorCount; i++)
        {
            _paletteColors[i] = ColorRegisterToColor(_palettePorts[i]);
        }
    }

    private static uint[] BuildPixelTable(Func<int, int, int> getColorNumber)
    {
        uint[] table = new uint[256];
        for (int data = 0; data < table.Length; data++)
        {
            for (int pixel = 0; pixel < 8; pixel++)
            {
                table[data] |= (uint)getColorNumber(data, pixel) << (4 * pixel);
            }
        }

        return table;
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
    private static int BlendOver(int background, int foreground)
    {
        int alpha = (foreground >> 24) & 0xff;
        int inverseAlpha = 255 - alpha;
        int blue = (((foreground & 0x000000ff) * alpha) + ((background & 0x000000ff) * inverseAlpha)) / 255;
        int green = ((((foreground >> 8) & 0x000000ff) * alpha) + (((background >> 8) & 0x000000ff) * inverseAlpha)) / 255;
        int red = ((((foreground >> 16) & 0x000000ff) * alpha) + (((background >> 16) & 0x000000ff) * inverseAlpha)) / 255;
        return unchecked((int)0xff000000) | blue | (green << 8) | (red << 16);
    }

    /// <summary>The line that the beam is drawing.</summary>
    private struct Line
    {
        public int Row;
        public int Ra;
        public int Ma;
        public int FirstPixel;
        public int PictureCharacters; // 0 in the upper and lower border
        public int Beam;              // the characters drawn so far
    }

    /// <summary>The colours from a place in the frame on: scanline index and character, and the ports' values.</summary>
    private struct ColourChange
    {
        public int Scanline;
        public int Character;
        public byte Mode;
        public byte Border;
        public uint Palette;          // ports 60h to 63h, 60h lowest

        public readonly int Position => Scanline * (LineCharacters + 1) + Character;
    }

    private ColourChange CurrentColours(int scanline, int character) => new()
    {
        Scanline = scanline,
        Character = character,
        Mode = _graphicsModePort,
        Border = _borderColorPort,
        Palette = (uint)(_palettePorts[0] | _palettePorts[1] << 8 | _palettePorts[2] << 16 | _palettePorts[3] << 24)
    };

    private void SetColours(in ColourChange colours)
    {
        _graphicsModePort = colours.Mode;
        _borderColorPort = colours.Border;
        for (int i = 0; i < PaletteColorCount; i++)
        {
            _palettePorts[i] = (byte)(colours.Palette >> (8 * i));
        }

        UpdateBorderColor();
        UpdatePalette();
    }

    /// <summary>Where the beam is now: the scanline index of the line it draws (or the next one) and the character.</summary>
    private (int Scanline, int Character) GetBeamPosition()
    {
        if (!_isLineActive)
        {
            return (_scanlineIndex, 0);
        }

        int scanline = (_scanlineIndex == 0 ? _cachedTotalVerticalLines : _scanlineIndex) - 1;

        return (scanline, GetCharactersAt(_getWriteTime()));
    }

    /// <summary>After a port changed the mode, the palette or the border.</summary>
    private void RecordColourChange()
    {
        if (_colourChangeCount < MaxColourChanges)
        {
            (int scanline, int character) = GetBeamPosition();
            _colourChanges[_colourChangeCount++] = CurrentColours(scanline, character);
        }
    }

    /// <summary>The frame has ended: its changes are what the next one will probably do.</summary>
    private void StartColourFrame()
    {
        (_colourChanges, _lastFrameColourChanges) = (_lastFrameColourChanges, _colourChanges);
        _lastFrameColourChangeCount = _colourChangeCount;
        _colourChangeCount = 0;
        _frameStartColours = CurrentColours(0, 0);
        _frameStartColoursKnown = true;
    }

    private void ForgetColourChanges()
    {
        _colourChangeCount = 0;
        _lastFrameColourChangeCount = 0;
        _frameStartColoursKnown = false;
    }

    /// <summary>
    /// The colour changes of a whole frame as far as they are known, in order: this frame's so far, then the last frame's
    /// below the beam. Their state at the start in <paramref name="start"/>; empty if nothing is known.
    /// </summary>
    private List<ColourChange> CollectFrameColours(out ColourChange start)
    {
        var changes = new List<ColourChange>();
        if (!_frameStartColoursKnown)
        {
            start = CurrentColours(0, 0);

            return changes;
        }

        start = _frameStartColours;
        (int scanline, int character) = GetBeamPosition();
        int now = new ColourChange { Scanline = scanline, Character = character }.Position;
        for (int i = 0; i < _colourChangeCount; i++)
        {
            changes.Add(_colourChanges[i]);
        }

        // The last frame's later changes, each from the colours they set then on; what this frame has changed since the
        // last change before the beam stays (the colours now).
        bool first = true;
        for (int i = 0; i < _lastFrameColourChangeCount; i++)
        {
            ColourChange change = _lastFrameColourChanges[i];
            if (change.Position > now || change.Position == now && _colourChangeCount == 0 && now == 0)
            {
                if (first)
                {
                    changes.Add(CurrentColours(scanline, character));
                    first = false;
                }

                changes.Add(change);
            }
        }

        return changes;
    }
}

public enum TvcInterruptMarkerMode
{
    Off,
    LeftArrow,
    RightArrow,
    HorizontalLine
}
