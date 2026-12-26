#nullable enable

using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace YATE.Core.Emulation.Debugging;

/// <param name="Address">CPU address as written in the source.</param>
/// <param name="IsLabel">False for a constant: it can be looked up, but does not name an address.</param>
/// <param name="Home">Where the address lives, for symbols that belong to one bank.</param>
public sealed record Symbol(string Name, ushort Address, TvcAddress? Home, string Source, string Comment, bool IsLabel = true)
{
    public TvcAddress Location => Home ?? new TvcAddress(Address);
}

/// <summary>
/// Names of addresses: ROM and system variables, and those of the user's program. When two sources clash, the one
/// loaded last wins. The file format and the ROM files come from FreeTVC (GPL-3.0-or-later).
/// </summary>
public sealed partial class SymbolTable
{
    private readonly record struct Placement(TvcBank Bank, ushort Base, ushort First, ushort Last);

    private readonly record struct RomFile(uint Crc, string File, Placement Placement);

    // CRC-32 of the SYS and EXT images. The 1.x EXT is 4 KB, seen in the upper half of YATE's 8 KB image.
    private static readonly RomFile[] RomFiles =
    [
        new(0x79fa818c, "tvc-sys22.sym", new(TvcBank.Sys, 0xc000, 0xc000, 0xffff)),
        new(0x79fa818c, "tvc-sys22-page0.sym", new(TvcBank.Sys, 0, 0, 0x3fff)),
        // Of SYS 2.1 only these two parts are equal to 2.2.
        new(0x53c8ff98, "tvc-sys22.sym", new(TvcBank.Sys, 0xc000, 0xc0e8, 0xcf01)),
        new(0x53c8ff98, "tvc-sys22-page0.sym", new(TvcBank.Sys, 0, 0x021c, 0x034f)),
        new(0x6da8809a, "tvc-sys12.sym", new(TvcBank.Sys, 0xc000, 0xc000, 0xffff)),
        new(0x6da8809a, "tvc-sys12-page0.sym", new(TvcBank.Sys, 0, 0, 0x3fff)),
        new(0x05e1c3a8, "tvc-ext2x.sym", new(TvcBank.Ext, 0xc000, 0xe000, 0xffff)),
        new(0x59c6b9f9, "tvc-ext1x.sym", new(TvcBank.Ext, 0xc000, 0xf000, 0xffff)),
    ];

    private readonly List<Symbol> _symbols = new();
    private readonly Dictionary<string, Symbol> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<TvcAddress, Symbol> _byLocation = new();

    public IReadOnlyList<Symbol> Symbols => _symbols;

    /// <summary>Changes whenever a symbol is added or removed.</summary>
    public int Version { get; private set; }

    public void Add(Symbol symbol)
    {
        Version++;
        _symbols.Add(symbol);
        _byName[symbol.Name] = symbol;

        // The first name of an address is the best one within a source; a later source replaces it.
        if (symbol.IsLabel && (!_byLocation.TryGetValue(symbol.Location, out Symbol? old) || old.Source != symbol.Source))
        {
            _byLocation[symbol.Location] = symbol;
        }
    }

    public void RemoveSource(string source)
    {
        Version++;
        Symbol[] kept = _symbols.Where(symbol => symbol.Source != source).ToArray();
        _symbols.Clear();
        _byName.Clear();
        _byLocation.Clear();
        foreach (Symbol symbol in kept)
        {
            Add(symbol);
        }
    }

    /// <summary>Finds the exact name, or else a name that differs only in case if there is just one.</summary>
    public Symbol? Find(string name)
    {
        if (_byName.TryGetValue(name, out Symbol? symbol))
        {
            return symbol;
        }

        Symbol[] matches = _byName.Values.Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();

        return matches.Length == 1 ? matches[0] : null;
    }

    /// <summary>The name of a CPU address that currently shows <paramref name="home"/>.</summary>
    public Symbol? At(ushort address, TvcAddress home) =>
        _byLocation.GetValueOrDefault(home) ?? _byLocation.GetValueOrDefault(new TvcAddress(address));

    /// <summary>
    /// Finds the routine of an address: the last label at or before it in the same bank, without the part of a local label.
    /// The names of system variables do not count, because a program is no part of them.
    /// </summary>
    public Func<TvcAddress, string?> CreateRoutineLookup()
    {
        var labels = _byLocation.Values
            .Where(symbol => !CompilerLabelPattern().IsMatch(symbol.Name))
            .Select(symbol => (symbol.Name, symbol.Source, Location: ToRamBank(symbol.Location)))
            .Where(label => label.Location.Bank is TvcBank.Sys or TvcBank.Ext || !label.Source.StartsWith("rom:", StringComparison.Ordinal))
            .GroupBy(label => label.Location.Bank)
            .ToDictionary(
                bank => bank.Key!.Value,
                bank => bank.OrderBy(label => label.Location.Address).Select(label => (label.Location.Address, Name: RoutineName(label.Name))).ToArray());

        return location =>
        {
            if (location.Bank is not { } bank || !labels.TryGetValue(bank, out var candidates))
            {
                return null;
            }

            int index = Array.FindLastIndex(candidates, label => label.Address <= location.Address);

            return index < 0 ? null : candidates[index].Name;
        };
    }

    /// <summary>A program's labels are CPU addresses; its code normally is in RAM.</summary>
    private static TvcAddress ToRamBank(TvcAddress location) => location.Bank is null
        ? new TvcAddress((ushort)(location.Address & (PortableTvcMemory.PageLength - 1)), TvcBank.U0 + location.Address / PortableTvcMemory.PageLength)
        : location;

    /// <summary>The label a local one belongs to: <c>draw</c> for <c>draw.loop</c>, but <c>screen.draw</c> stays if screen is a module.</summary>
    private string RoutineName(string label)
    {
        int dot = label.LastIndexOf('.');
        while (dot > 0)
        {
            if (_byName.TryGetValue(label[..dot], out Symbol? owner) && owner.IsLabel)
            {
                label = label[..dot];
            }

            dot = label.LastIndexOf('.', dot - 1);
        }

        return label;
    }

    /// <summary>The labels SDCC makes inside a function, as z88dk's map lists them: <c>l_main_00103</c>.</summary>
    [GeneratedRegex(@"^l_.+_\d{5}\$?$")]
    private static partial Regex CompilerLabelPattern();

    /// <summary>
    /// Loads lines <c>name = value</c>, <c>name EQU value</c> or <c>name: EQU value</c>; a semicolon starts a comment.
    /// Replaces what the same source loaded before. Returns the errors, one per bad line.
    /// </summary>
    public IReadOnlyList<string> Load(string text, string source)
    {
        RemoveSource(source);

        return Load(text, source, null);
    }

    /// <summary>Replaces the ROM symbols by those of the ROM that is loaded. Unknown ROMs get none.</summary>
    public int LoadRomSymbols(PortableTvcMemory memory)
    {
        foreach (string source in _symbols.Select(s => s.Source).Where(s => s.StartsWith("rom:", StringComparison.Ordinal)).Distinct().ToArray())
        {
            RemoveSource(source);
        }

        uint systemCrc = Crc32(ReadBank(memory, TvcBank.Sys, 0, PortableTvcMemory.SystemRomLength));
        uint[] crcs =
        [
            systemCrc,
            Crc32(ReadBank(memory, TvcBank.Ext, 0x2000, PortableTvcMemory.ExtensionRomLength)),
            Crc32(ReadBank(memory, TvcBank.Ext, 0x3000, PortableTvcMemory.ExtensionRomLength / 2)),
        ];
        int before = _symbols.Count;
        foreach (RomFile file in RomFiles.Where(file => crcs.Contains(file.Crc)))
        {
            Load(ReadResource(file.File), "rom:" + file.File, file.Placement);
        }

        if (RomFiles.Any(file => file.Crc == systemCrc))
        {
            Load(ReadResource("tvc-ram.sym"), "rom:tvc-ram.sym", new Placement(TvcBank.U0, 0, 0, 0x3fff));
        }

        return _symbols.Count - before;
    }

    private List<string> Load(string text, string source, Placement? placement)
    {
        var errors = new List<string>();
        int lineNumber = 0;
        foreach (string rawLine in text.Split('\n'))
        {
            lineNumber++;
            string[] parts = rawLine.Split(';', 2);
            string line = parts[0].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            int nameLength = line.TakeWhile(c => char.IsAsciiLetterOrDigit(c) || "_.@?!".Contains(c)).Count();
            string name = line[..nameLength];
            string rest = line[nameLength..].TrimStart().TrimStart(':').TrimStart();
            if (nameLength == 0 || char.IsAsciiDigit(name[0]))
            {
                errors.Add($"line {lineNumber}: expected a name");
                continue;
            }

            if (rest.StartsWith('='))
            {
                rest = rest[1..].Trim();
            }
            else if (rest.StartsWith("EQU ", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("EQU\t", StringComparison.OrdinalIgnoreCase))
            {
                rest = rest[3..].Trim();
            }
            else
            {
                errors.Add($"line {lineNumber}: expected '=' or EQU");
                continue;
            }

            if (!DebugExpression.TryParseNumber(rest, out long value))
            {
                errors.Add($"line {lineNumber}: bad value '{rest}'");
                continue;
            }

            if (value is < 0 or > 0xffff)
            {
                continue; // assemblers also list constants that are not addresses
            }

            TvcAddress? home = null;
            if (placement is { } place)
            {
                if (value < place.First || value > place.Last)
                {
                    continue;
                }

                home = new TvcAddress((ushort)(value - place.Base), place.Bank);
            }

            Add(new Symbol(name, (ushort)value, home, source, parts.Length > 1 ? parts[1].Trim() : string.Empty));
        }

        return errors;
    }

    private static byte[] ReadBank(PortableTvcMemory memory, TvcBank bank, int start, int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = memory.Peek(new TvcAddress((ushort)(start + i), bank));
        }

        return data;
    }

    private static string ReadResource(string fileName)
    {
        Assembly assembly = typeof(SymbolTable).Assembly;
        string name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("RomSymbols." + fileName, StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);

        return reader.ReadToEnd();
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
