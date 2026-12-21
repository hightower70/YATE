using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TwoDfx;

/// <summary>
/// The 2dfx graphics card at the ports F8h (commands and status) and F9h (data). Its picture covers that of the TVC, but not
/// the border. The slot only matters for the interrupt.
/// </summary>
public sealed class TwoDfxExpansion : IPortableTvcExpansion, IPortableTvcState, IPortableTvcVideoOverlay
{
    public const string ExpansionId = "2dfx";
    public const string SlotIndexSettingName = "SlotIndex";

    private const ushort CommandPort = 0xf8;
    private const ushort DataPort = 0xf9;

    // Where the picture of BASIC starts, in the coordinates of the card.
    private const int FirstColumn = 126;
    private const int FirstRasterLine = 49;
    private const int RasterLineCount = 312;

    private static readonly int[] Colours = CreateColours();

    private readonly record struct LineKey(int Version, TwoDfxEngineMode Mode, byte TransparentColour, bool IsDoubled);

    private readonly int _slotIndex;
    private readonly TwoDfxChip _chip = new();
    private readonly int[] _pixels = new int[PictureWidth * PictureHeight];
    private readonly LineKey[] _drawn = new LineKey[PictureHeight];
    private PortableTvcCore? _core;
    private bool _isPictureChanged;

    // The largest picture of the TVC for which the card has pixels.
    private const int PictureWidth = 576;
    private const int PictureHeight = 248;

    public TwoDfxExpansion(int slotIndex)
    {
        _slotIndex = Math.Clamp(slotIndex, 0, 3);
    }

    public string Id => ExpansionId;
    public string DisplayName => "2dfx Graphics Card";

    int IPortableTvcVideoOverlay.Width => PictureWidth;
    int IPortableTvcVideoOverlay.Height => PictureHeight;
    bool IPortableTvcVideoOverlay.IsScaled => false;
    ReadOnlySpan<int> IPortableTvcVideoOverlay.Pixels => _pixels;

    public void Install(PortableTvcCore core)
    {
        _core = core;
        core.Ports.AddPortWriter(CommandPort, WriteCommand);
        core.Ports.AddPortReader(CommandPort, ReadStatus);
        core.Ports.AddPortWriter(DataPort, WriteData);
        core.Ports.AddPortReset(CommandPort, Reset);
        core.Video.AddOverlaySource(this);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Video.RemoveOverlaySource(this);
        core.Ports.RemovePortWriter(CommandPort, WriteCommand);
        core.Ports.RemovePortReader(CommandPort, ReadStatus);
        core.Ports.RemovePortWriter(DataPort, WriteData);
        core.Ports.RemovePortReset(CommandPort, Reset);
        core.Interrupt.SetSlotInterrupt(_slotIndex, false);
        _core = null;
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        _chip.SyncState(archive);
        if (archive.IsLoading)
        {
            DrawAll();
        }
    }

    private void Reset()
    {
        _chip.PowerOn();
        UpdateInterrupt();
        DrawAll();
    }

    private void WriteCommand(ushort address, byte data)
    {
        _chip.WriteCommand(data);
        UpdateInterrupt();
    }

    private void WriteData(ushort address, byte data)
    {
        _chip.WriteData(data);
        UpdateInterrupt();
    }

    private void ReadStatus(ushort address, ref byte data) => data = _chip.ReadStatus();

    private void UpdateInterrupt() => _core?.Interrupt.SetSlotInterrupt(_slotIndex, _chip.IsInterruptRequested);

    void IPortableTvcVideoOverlay.StartRasterLine(int line, bool isFirstOfFrame)
    {
        if (isFirstOfFrame)
        {
            _chip.StartFrame();
        }

        _chip.StartLine((line + FirstRasterLine) % RasterLineCount);
        UpdateInterrupt();
    }

    void IPortableTvcVideoOverlay.RenderScanline(int overlayLine)
    {
        // Only every second pixel of the card is seen when the TVC shows fewer than 512 in a line.
        bool isDoubled = _core is { } core && core.Video.GraphicsModePort != 0;
        var key = new LineKey(_chip.PictureVersion, _chip.EngineMode, _chip.TransparentColour, isDoubled);
        if (_drawn[overlayLine] == key)
        {
            return;
        }

        _drawn[overlayLine] = key;
        _isPictureChanged = true;
        Span<int> target = _pixels.AsSpan(overlayLine * PictureWidth, PictureWidth);
        ReadOnlySpan<byte> row = _chip.GetRow(FirstRasterLine + overlayLine);
        if (row.IsEmpty)
        {
            target.Clear();
            return;
        }

        int transparent = _chip.EngineMode == TwoDfxEngineMode.Forced ? -1 : _chip.TransparentColour;
        for (int x = 0; x < PictureWidth; x++)
        {
            byte pixel = row[FirstColumn + (isDoubled ? x & ~1 : x)];
            int colour = pixel & 15;
            target[x] = transparent < 0 || pixel >= TwoDfxRaster.Covered && colour != transparent ? Colours[colour] : 0;
        }
    }

    bool IPortableTvcVideoOverlay.Refresh()
    {
        bool isChanged = _isPictureChanged;
        _isPictureChanged = false;

        return isChanged;
    }

    private void DrawAll()
    {
        IPortableTvcVideoOverlay overlay = this;
        for (int line = 0; line < PictureHeight; line++)
        {
            overlay.RenderScanline(line);
        }
    }

    /// <summary>The bits of a colour are intensity, red, green and blue, the lowest first.</summary>
    private static int[] CreateColours()
    {
        int[] colours = new int[16];
        for (int i = 0; i < colours.Length; i++)
        {
            int level = (i & 1) != 0 ? 0xff : 0x80;
            int red = (i & 2) != 0 ? level : 0;
            int green = (i & 4) != 0 ? level : 0;
            int blue = (i & 8) != 0 ? level : 0;
            colours[i] = 0xff << 24 | red << 16 | green << 8 | blue;
        }

        return colours;
    }
}
