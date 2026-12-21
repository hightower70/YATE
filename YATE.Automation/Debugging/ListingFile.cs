using System.Globalization;
using System.Text.RegularExpressions;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;

namespace YATE.Automation.Debugging;

/// <param name="Text">The line as it is in the file, with tabs expanded.</param>
/// <param name="Address">The CPU address, or null if the line has none.</param>
/// <param name="Bytes">What the assembler produced for this line of the listing.</param>
public sealed record ListingLine(string Text, ushort? Address, byte[] Bytes);

/// <summary>
/// A listing written by sjasmplus (<c>--lst</c>) or the older sjasm. It is a way to debug a program whose sources or
/// project are not at hand, for example the ROM of a cartridge. Its lines serve as source lines.
/// </summary>
public sealed partial class ListingFile : IDebugInfo
{
    private const int TabWidth = 8;
    private const string LabelTableHeader = "Value    Label";

    private readonly List<ListingLine> _lines = new();
    private readonly Dictionary<ushort, int> _rowOfAddress = new();
    private readonly Dictionary<string, int> _symbols = new(StringComparer.Ordinal);

    private ListingFile(string path) => Path = path;

    public string Path { get; }
    public IReadOnlyList<ListingLine> Lines => _lines;
    public IReadOnlyDictionary<string, int> Symbols => _symbols;

    /// <exception cref="FormatException">The file has no line with an address and bytes.</exception>
    public static ListingFile Load(string path) => Parse(path, File.ReadAllLines(path));

    /// <exception cref="FormatException">The text has no line with an address and bytes.</exception>
    public static ListingFile Parse(string path, IEnumerable<string> text)
    {
        var listing = new ListingFile(path);
        bool inLabelTable = false;
        foreach (string rawLine in text)
        {
            string line = ExpandTabs(rawLine);
            inLabelTable |= line.StartsWith(LabelTableHeader, StringComparison.Ordinal);
            if (inLabelTable)
            {
                listing.AddLabel(line);
                listing._lines.Add(new ListingLine(line, null, []));
            }
            else
            {
                listing.AddLine(line);
            }
        }

        return listing._rowOfAddress.Count > 0
            ? listing
            : throw new FormatException("This is not a listing of sjasmplus: no line has an address and bytes.");
    }

    public bool IsLabel(string symbol) => _symbols.TryGetValue(symbol, out int value) && value <= 0xffff && FindRow((ushort)value) >= 0;

    /// <summary>The row, from 0, that produced the byte at an address, or -1.</summary>
    public int FindRow(ushort address) => _rowOfAddress.GetValueOrDefault(address, -1);

    /// <summary>How many of the listing's bytes are in the memory, and how many it has.</summary>
    public (int Matching, int Total) Compare(MemoryView memory)
    {
        int matching = 0;
        int total = 0;
        foreach (ListingLine line in _lines)
        {
            for (int i = 0; i < line.Bytes.Length; i++)
            {
                total++;
                matching += memory.Peek((ushort)(line.Address!.Value + i)) == line.Bytes[i] ? 1 : 0;
            }
        }

        return (matching, total);
    }

    /// <summary>The line number is the row in the listing, from 1.</summary>
    public bool TryGetLocation(int address, out string file, out int line)
    {
        file = Path;
        line = address is >= 0 and <= 0xffff ? FindRow((ushort)address) + 1 : 0;

        return line > 0;
    }

    public bool TryGetAddress(string file, int line, out int address)
    {
        address = 0;
        if (!string.Equals(file, Path, StringComparison.OrdinalIgnoreCase) || line < 1 || line > _lines.Count ||
            _lines[line - 1] is not { Address: { } found, Bytes.Length: > 0 })
        {
            return false;
        }

        address = found;

        return true;
    }

    private void AddLine(string text)
    {
        Match match = LinePattern().Match(text);
        if (!match.Success || !int.TryParse(match.Groups["address"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int address) ||
            address > 0xffff)
        {
            _lines.Add(new ListingLine(text, null, []));
            return;
        }

        byte[] bytes = Convert.FromHexString(match.Groups["bytes"].Value.Replace(" ", string.Empty));
        for (int i = 0; i < bytes.Length; i++)
        {
            _rowOfAddress.TryAdd((ushort)(address + i), _lines.Count);
        }

        _lines.Add(new ListingLine(text, (ushort)address, bytes));
    }

    private void AddLabel(string text)
    {
        Match match = LabelPattern().Match(text);
        if (match.Success)
        {
            _symbols[match.Groups["name"].Value] = int.Parse(match.Groups["value"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }
    }

    private static string ExpandTabs(string text)
    {
        int tab;
        while ((tab = text.IndexOf('\t')) >= 0)
        {
            text = text[..tab] + new string(' ', TabWidth - tab % TabWidth) + text[(tab + 1)..];
        }

        return text;
    }

    /// <summary>Line number, a plus for each level of include, address, then up to four bytes with one space before each.</summary>
    [GeneratedRegex(@"^\s*\d+\+*\s+(?<address>[0-9A-F]{4,8})(?<bytes>(?: [0-9A-F]{2}(?![0-9A-Za-z_]))*)")]
    private static partial Regex LinePattern();

    [GeneratedRegex(@"^0x(?<value>[0-9A-Fa-f]{1,7})\s+(?:X\s+)?(?<name>\S+)\s*$")]
    private static partial Regex LabelPattern();
}
