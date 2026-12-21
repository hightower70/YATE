using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.HBE;

public sealed class HbeExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "HBE";
    public const string SlotIndexSettingName = "SlotIndex";

    private readonly int _slotIndex;
    private readonly HbeCard _card = new();

    public HbeExpansion(int slotIndex)
    {
        _slotIndex = slotIndex;
    }

    public string Id => ExpansionId;
    public string DisplayName => "EPROM Programmer Card";

    public void Install(PortableTvcCore core)
    {
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        _card.SyncState(archive);
    }
}

internal sealed class HbeCard : IPortableTvcCard, IPortableTvcState
{
    private const int MaxEpromSize = 32 * 1024;

    private readonly I8255 _ppi1 = new();
    private readonly I8255 _ppi2 = new();
    private readonly byte[] _epromBuffer = new byte[MaxEpromSize];
    private ushort _epromAddress;
    private byte _epromData;

    public HbeCard()
    {
        _ppi1.PortAChanged += Ppi1PortAChanged;
        _ppi1.PortBChanged += Ppi1PortBChanged;
        _ppi1.PortCChanged += Ppi1PortCChanged;
    }

    // _epromBuffer is left out, as nothing writes it.
    public void SyncState(StateArchive archive)
    {
        _ppi1.SyncState(archive);
        _ppi2.SyncState(archive);
        archive.Sync(ref _epromAddress);
        archive.Sync(ref _epromData);
    }

    public byte MemoryRead(ushort pageAddress)
    {
        return 0xff;
    }

    public void MemoryWrite(ushort pageAddress, byte data)
    {
    }

    public void PortRead(ushort address, ref byte data)
    {
        if ((address & 0x04) == 0)
        {
            _ppi1.PortRead((ushort)(address & 0x03), ref data);
        }
        else
        {
            _ppi2.PortRead((ushort)(address & 0x03), ref data);
        }
    }

    public void PortWrite(ushort address, byte data)
    {
        if ((address & 0x04) == 0)
        {
            _ppi1.PortWrite((ushort)(address & 0x03), data);
        }
        else
        {
            _ppi2.PortWrite((ushort)(address & 0x03), data);
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
    }

    public void Reset()
    {
        _ppi1.Reset();
        _ppi2.Reset();
    }

    public byte GetId()
    {
        return 0x03;
    }

    private void Ppi1PortAChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortAOutput)
        {
            _epromData = args.NewValue;
        }
    }

    private void Ppi1PortBChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortBOutput)
        {
            _epromAddress = (ushort)((_epromAddress & 0xff00) | args.NewValue);
        }
    }

    private void Ppi1PortCChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortCLoOutput)
        {
            _epromAddress = (ushort)((_epromAddress & 0xf0ff) | ((args.NewValue << 8) & 0x0f00));
        }

        if (_ppi1.IsPortCHiOutput)
        {
            _epromAddress = (ushort)((_epromAddress & 0x0fff) | ((args.NewValue << 8) & 0xf000));
        }
    }
}
