#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// A whole memory as instructions. Code cannot be told from data, so the listing starts anew at every address that is
/// known to begin an instruction, such as PC, a breakpoint or a label. What does not fit before one is shown as data.
/// </summary>
public sealed class DisassemblyListing
{
    private readonly List<DisassemblyLine> _lines = new();
    private int _symbolVersion;

    private DisassemblyListing(MemoryView view) => View = view;

    public MemoryView View { get; }
    public IReadOnlyList<DisassemblyLine> Lines => _lines;

    /// <param name="starts">Addresses in the view at which an instruction is known to begin.</param>
    /// <param name="previous">An older listing, whose lines are used again where nothing has changed.</param>
    public static DisassemblyListing Create(MemoryView view, SymbolTable symbols, IEnumerable<ushort> starts, DisassemblyListing? previous = null)
    {
        var listing = new DisassemblyListing(view) { _symbolVersion = symbols.Version };
        if (previous is not null && (previous._symbolVersion != symbols.Version || previous.View.Bank != view.Bank || previous.View.Page != view.Page))
        {
            previous = null;
        }

        int old = 0;
        var disassembler = new TvcDisassembler(view, symbols);
        int end = view.BaseAddress + view.Length;
        ushort[] anchors = starts.Where(view.Contains).Distinct().Order().ToArray();
        int next = 0;
        int address = view.BaseAddress;
        while (address < end)
        {
            while (next < anchors.Length && anchors[next] <= address)
            {
                next++;
            }

            int limit = next < anchors.Length ? anchors[next] : end;
            while (previous is not null && old < previous._lines.Count && previous._lines[old].Address < address)
            {
                old++;
            }

            if (previous is not null && old < previous._lines.Count && previous._lines[old] is var known &&
                known.Address == address && known.TStates > 0 && address + known.Bytes.Length <= limit && IsUnchanged(known, view))
            {
                listing._lines.Add(known);
                address += known.Bytes.Length;
                continue;
            }

            DisassemblyLine line = disassembler.Disassemble((ushort)address);
            if (address + line.Bytes.Length > limit)
            {
                line = disassembler.DisassembleData((ushort)address, limit - address);
            }

            listing._lines.Add(line);
            address += line.Bytes.Length;
        }

        return listing;
    }

    private static bool IsUnchanged(DisassemblyLine line, MemoryView view)
    {
        for (int i = 0; i < line.Bytes.Length; i++)
        {
            if (view.Peek((ushort)(line.Address + i)) != line.Bytes[i])
            {
                return false;
            }
        }

        return view.Locate(line.Address) == line.Location;
    }

    /// <summary>The index of the line that contains an address, or -1.</summary>
    public int FindIndex(int address)
    {
        int low = 0;
        int high = _lines.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            DisassemblyLine line = _lines[middle];
            if (address < line.Address)
            {
                high = middle - 1;
            }
            else if (address >= line.Address + line.Bytes.Length)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }
}
