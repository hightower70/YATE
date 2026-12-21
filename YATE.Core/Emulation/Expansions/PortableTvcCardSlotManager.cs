namespace YATE.Core.Emulation.Expansions;

public sealed class PortableTvcCardSlotManager
{
    public const int SlotCount = 4;
    public const int SlotPortRange = 16;

    private readonly PortableTvcCore _core;
    private readonly IPortableTvcCard[] _cards = new IPortableTvcCard[SlotCount];

    public PortableTvcCardSlotManager(PortableTvcCore core)
    {
        _core = core;
        _core.Ports.AddPortReader(0x5a, ReadCardIdPort);
    }

    public void InsertCard(int slotIndex, IPortableTvcCard card)
    {
        if (slotIndex < 0 || slotIndex >= SlotCount || card is null)
        {
            return;
        }

        RemoveCard(slotIndex);
        _cards[slotIndex] = card;
        RegisterCardPorts(slotIndex, card);
        card.Reset();
    }

    public void RemoveCard(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= SlotCount)
        {
            return;
        }

        IPortableTvcCard card = _cards[slotIndex];
        if (card is null)
        {
            return;
        }

        UnregisterCardPorts(slotIndex, card);
        _cards[slotIndex] = null;
    }

    public IPortableTvcCard GetCard(int slotIndex) => IsValidSlot(slotIndex) ? _cards[slotIndex] : null;

    public byte MemoryRead(int slotIndex, ushort pageAddress)
    {
        return IsValidSlot(slotIndex) && _cards[slotIndex] is { } card
            ? card.MemoryRead(pageAddress)
            : (byte)0xff;
    }

    public byte MemoryPeek(int slotIndex, ushort pageAddress)
    {
        return IsValidSlot(slotIndex) && _cards[slotIndex] is { } card
            ? card.MemoryPeek(pageAddress)
            : (byte)0xff;
    }

    public void MemoryWrite(int slotIndex, ushort pageAddress, byte data)
    {
        if (IsValidSlot(slotIndex) && _cards[slotIndex] is { } card)
        {
            card.MemoryWrite(pageAddress, data);
        }
    }

    public bool IsLoading => Array.Exists(_cards, card => card?.IsLoading == true);

    public void Reset()
    {
        foreach (IPortableTvcCard card in _cards)
        {
            card?.Reset();
        }
    }

    public void ColdReset()
    {
        foreach (IPortableTvcCard card in _cards)
        {
            card?.ColdReset();
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        foreach (IPortableTvcCard card in _cards)
        {
            card?.PeriodicCallback(cpuTStates);
        }
    }

    private void ReadCardIdPort(ushort address, ref byte data)
    {
        byte value = 0;
        for (int i = 0; i < SlotCount; i++)
        {
            value |= (byte)((_cards[i]?.GetId() ?? 0x03) << (i * 2));
        }

        data = value;
    }

    private void RegisterCardPorts(int slotIndex, IPortableTvcCard card)
    {
        ushort address = GetCardPortBase(slotIndex);
        for (int i = 0; i < SlotPortRange; i++)
        {
            _core.Ports.AddPortReader((ushort)(address + i), card.PortRead);
            _core.Ports.AddPortWriter((ushort)(address + i), card.PortWrite);
        }
    }

    private void UnregisterCardPorts(int slotIndex, IPortableTvcCard card)
    {
        ushort address = GetCardPortBase(slotIndex);
        for (int i = 0; i < SlotPortRange; i++)
        {
            _core.Ports.RemovePortReader((ushort)(address + i), card.PortRead);
            _core.Ports.RemovePortWriter((ushort)(address + i), card.PortWrite);
        }
    }

    private static ushort GetCardPortBase(int slotIndex)
    {
        return (ushort)((slotIndex + 1) * SlotPortRange);
    }

    private static bool IsValidSlot(int slotIndex)
    {
        return slotIndex >= 0 && slotIndex < SlotCount;
    }
}
