#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// One memory as a debugger window shows it: what the CPU sees now (no bank), or a bank or a page of a card, paged in or
/// not. Its addresses are CPU addresses; a bank is shown where the TVC normally pages it in.
/// </summary>
public sealed class MemoryView
{
    private readonly PortableTvcMemory _memory;
    private readonly ushort _firstOffset;

    public MemoryView(PortableTvcMemory memory, TvcBank? bank = null, int? page = null)
    {
        _memory = memory;
        Bank = bank;
        Page = bank is null ? null : page;
        (BaseAddress, _firstOffset, Length) = bank switch
        {
            null => ((ushort)0, (ushort)0, 0x10000),
            TvcBank.U0 => ((ushort)0x0000, (ushort)0, PortableTvcMemory.PageLength),
            TvcBank.U1 => ((ushort)0x4000, (ushort)0, PortableTvcMemory.PageLength),
            TvcBank.U2 or >= TvcBank.Vid0 and <= TvcBank.Vid3 => ((ushort)0x8000, (ushort)0, PortableTvcMemory.PageLength),
            TvcBank.Ext => ((ushort)0xe000, (ushort)0x2000, PortableTvcMemory.ExtensionRomLength),
            >= TvcBank.Card0 => ((ushort)0xc000, (ushort)0, 0x2000),
            _ => ((ushort)0xc000, (ushort)0, PortableTvcMemory.PageLength)
        };
    }

    public TvcBank? Bank { get; }

    /// <summary>The page of a card, or null for the one the CPU sees.</summary>
    public int? Page { get; }

    public ushort BaseAddress { get; }
    public int Length { get; }

    public bool Contains(ushort address) => address >= BaseAddress && address < BaseAddress + Length;

    /// <summary>The place of an address of this view, for breakpoints and <see cref="PortableTvcMemory.Poke"/>.</summary>
    public TvcAddress GetPlace(ushort address) =>
        Bank is null || !Contains(address) ? new TvcAddress(address) : new TvcAddress((ushort)(address - BaseAddress + _firstOffset), Bank, Page);

    /// <summary>Which bank and offset an address belongs to, without the page, as symbols are stored.</summary>
    public TvcAddress Locate(ushort address) =>
        Bank is null || !Contains(address) ? _memory.Locate(address) : GetPlace(address) with { Page = null };

    /// <summary>Addresses outside a bank show what the CPU sees there.</summary>
    public byte Peek(ushort address) => _memory.Peek(GetPlace(address));

    /// <summary>Where this view shows a place, or null if it does not.</summary>
    public ushort? Find(TvcAddress place)
    {
        if (place.Bank is not { } bank)
        {
            return Find(place.Address);
        }

        if (Bank is not null)
        {
            bool samePage = Page is null || place.Page is null || Page == place.Page;
            int address = place.Address - _firstOffset + BaseAddress;

            return Bank == bank && samePage && address >= BaseAddress && address < BaseAddress + Length ? (ushort)address : null;
        }

        if (place.Page is { } page && _memory.GetPages(bank)?.PageIndex != page)
        {
            return null;
        }

        for (int start = 0; start < 0x10000; start += PortableTvcMemory.PageLength)
        {
            ushort address = (ushort)(start + place.Address);
            if (_memory.Locate(address) == place with { Page = null })
            {
                return address;
            }
        }

        return null;
    }

    /// <summary>Where this view shows what the CPU sees at an address, or null if it does not.</summary>
    public ushort? Find(ushort cpuAddress)
    {
        if (Bank is not { } bank)
        {
            return cpuAddress;
        }

        TvcAddress place = _memory.Locate(cpuAddress);
        if (place.Bank != bank || place.Address < _firstOffset || (Page is { } page && _memory.GetPages(bank)?.PageIndex != page))
        {
            return null;
        }

        int address = place.Address - _firstOffset + BaseAddress;

        return address < BaseAddress + Length ? (ushort)address : null;
    }
}
