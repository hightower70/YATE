using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>
/// The neutral <see cref="IDebugInfo"/> filled from a sjasmplus SLD file: address ↔ source location
/// and the symbol table. File paths are stored absolute; lookups are case-insensitive.
/// </summary>
internal sealed class SjasmplusDebugInfo : IDebugInfo
{
    private readonly Dictionary<int, (string File, int Line)> _byAddress = new();
    private readonly Dictionary<string, int> _byLocation = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _symbols = new(StringComparer.Ordinal);
    private readonly HashSet<string> _constants = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, int> Symbols => _symbols;

    public void AddLocation(int address, string absoluteFile, int line)
    {
        _byAddress[address] = (absoluteFile, line);
        _byLocation.TryAdd(LocationKey(absoluteFile, line), address); // first address on a line wins
    }

    public void AddSymbol(string name, int value, bool isLabel)
    {
        _symbols[name] = value;
        if (!isLabel)
        {
            _constants.Add(name);
        }
    }

    public bool IsLabel(string symbol) => !_constants.Contains(symbol);

    public bool TryGetLocation(int address, out string file, out int line)
    {
        if (_byAddress.TryGetValue(address, out (string File, int Line) location))
        {
            file = location.File;
            line = location.Line;
            return true;
        }

        file = string.Empty;
        line = 0;
        return false;
    }

    public bool TryGetAddress(string file, int line, out int address)
    {
        string absolute = Path.GetFullPath(file);
        return _byLocation.TryGetValue(LocationKey(absolute, line), out address);
    }

    private static string LocationKey(string absoluteFile, int line) => $"{absoluteFile}|{line}";
}
