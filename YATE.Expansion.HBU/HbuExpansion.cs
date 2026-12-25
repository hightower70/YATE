using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.HBU;

/// <summary>
/// Videoton's general purpose parallel interface: an 8255A, an 8 bit input port and the ready signals of two devices.
/// After its manual, 210-07584-11.
/// </summary>
public sealed class HbuExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "HBU";
    public const string SlotIndexSettingName = "SlotIndex";

    private readonly int _slotIndex;

    public HbuExpansion(int slotIndex)
    {
        _slotIndex = slotIndex;
    }

    public string Id => ExpansionId;
    public string DisplayName => "Parallel Interface Card";

    /// <summary>The card that is in, for the window's pane.</summary>
    internal static HbuExpansion? Installed { get; private set; }

    internal int SlotIndex => _slotIndex;
    internal HbuCard Card { get; } = new();

    public void Install(PortableTvcCore core)
    {
        core.CardSlots.InsertCard(_slotIndex, Card);
        Installed = this;
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        if (Installed == this)
        {
            Installed = null;
        }
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        Card.SyncState(archive);
    }
}

/// <summary>
/// What comes in on the connector. Nothing can be plugged into the emulated card, so the lines are open, which the card's
/// TTL inputs take for 1.
/// </summary>
/// <param name="B">BB0-BB7, which reach port B inverted.</param>
/// <param name="C">The 8 bit input port, as the TVC reads it: the manual does not tell whether it is inverted.</param>
/// <param name="Lac">0 when the output device has taken the data.</param>
/// <param name="Osc">1 when the input device has data.</param>
/// <param name="NotReady">Bit 0 the output device and bit 1 the input device, as the TVC reads them: 0 is ready.</param>
internal sealed record HbuInputLines(byte B, byte C, bool Lac, bool Osc, byte NotReady)
{
    public static HbuInputLines Open { get; } = new(0xff, 0xff, true, true, 0x03);
}

internal sealed class HbuCard : IPortableTvcCard, IPortableTvcState
{
    private const byte UnidentifiedCardId = 0x03;

    private readonly I8255 _ppi = new();
    private HbuInputLines _inputs = HbuInputLines.Open;

    public HbuCard()
    {
        ConnectInputs();
    }

    public HbuInputLines Inputs
    {
        get => _inputs;
        set
        {
            _inputs = value;
            ConnectInputs();
        }
    }

    /// <summary>The last command that set the mode, or 9Bh after a reset.</summary>
    public byte Control => Read(3);

    public byte PortA => _ppi.PortA;
    public byte PortB => _ppi.PortB;
    public byte PortC => _ppi.PortC;

    /// <summary>AB0-AB7 at the connector, behind inverters. As an input, port A leaves them open.</summary>
    public byte LinesA => (byte)~_ppi.PortA;

    public bool Lsc => (_ppi.PortC & 0x01) == 0;
    public bool Oac => (_ppi.PortC & 0x02) == 0;

    /// <summary>The card is wired for mode 0 only, with A and the low half of C as outputs, B and the high half as inputs.</summary>
    public bool IsModeOfManual => Control == 0x8a;

    public byte MemoryRead(ushort pageAddress) => 0xff;

    public void MemoryWrite(ushort pageAddress, byte data)
    {
    }

    public void PortRead(ushort address, ref byte data)
    {
        switch (address & 0x0f)
        {
            case <= 3:
                _ppi.PortRead((ushort)(address & 0x03), ref data);
                break;

            case 4:
                data = _inputs.C;
                break;

            case 8:
                data = (byte)(0xfc | _inputs.NotReady); // the manual tells nothing about the other bits
                break;
        }
    }

    public void PortWrite(ushort address, byte data)
    {
        if ((address & 0x0f) <= 3)
        {
            _ppi.PortWrite((ushort)(address & 0x03), data);
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
    }

    public void Reset() => _ppi.Reset();

    /// <summary>The TVC knows only serial, game and floppy cards by their number.</summary>
    public byte GetId() => UnidentifiedCardId;

    public void SyncState(StateArchive archive)
    {
        _ppi.SyncState(archive);
        if (archive.IsLoading)
        {
            ConnectInputs(); // what is plugged in is not part of the machine
        }
    }

    private void ConnectInputs()
    {
        _ppi.PortA = 0xff; // only the inverters of the outputs are there
        _ppi.PortB = (byte)~_inputs.B;
        _ppi.PortC = (byte)(0xaf | (_inputs.Lac ? 0x40 : 0) | (_inputs.Osc ? 0 : 0x10));
    }

    private byte Read(ushort register)
    {
        byte data = 0;
        _ppi.PortRead(register, ref data);

        return data;
    }
}
