using System.Globalization;
using System.Text.RegularExpressions;
using YATE.Ide.Contracts;

namespace YATE.Automation.Debugging;

/// <summary>
/// Source lines and symbols from the debug files of C compilers: SDCC's NoICE (<c>.noi</c>), CDB (<c>.cdb</c>) and linker
/// map (<c>.map</c>) with <c>--debug</c>, and z88dk's map with <c>-debug -m</c>. The compilers mark where the code of a
/// line starts, so a line lasts until the next mark of the same file, at most 256 bytes. C lines win over the lines of
/// the generated assembly. Relative file names are taken from the debug file's folder.
/// </summary>
public sealed partial class CompilerDebugInfo : IDebugInfo
{
    private const int MaxLineLength = 256;

    /// <param name="Rank">0 for the C source, 1 for assembly the compiler generated.</param>
    private sealed record Mark(int Address, string File, int Line, int Rank, int Order);

    private readonly List<Mark> _marks = [];
    private readonly Dictionary<string, int> _symbols = new(StringComparer.Ordinal);
    private readonly HashSet<string> _constants = new(StringComparer.Ordinal);
    private readonly string _folder;
    private Dictionary<(int Rank, string File), Mark[]>? _byFile;

    private CompilerDebugInfo(string path, string format)
    {
        Path = path;
        Format = format;
        _folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? string.Empty;
    }

    public string Path { get; }

    /// <summary>What wrote the file, for messages.</summary>
    public string Format { get; }

    public IReadOnlyDictionary<string, int> Symbols => _symbols;

    /// <summary>How many places a source line starts at.</summary>
    public int LineCount => _marks.Count;

    public bool IsLabel(string symbol) => !_constants.Contains(symbol);

    /// <summary>Reads a debug file of SDCC or z88dk, or null if the text is neither.</summary>
    public static CompilerDebugInfo? TryParse(string path, IReadOnlyList<string> lines)
    {
        string first = lines.FirstOrDefault(line => line.Trim().Length > 0)?.Trim() ?? string.Empty;
        CompilerDebugInfo info;
        if (first.StartsWith("ASxxxx Linker", StringComparison.Ordinal))
        {
            info = new CompilerDebugInfo(path, "SDCC map");
            foreach (string line in lines)
            {
                if (SdccMapPattern().Match(line) is { Success: true } match)
                {
                    info.AddSdcc(match.Groups["name"].Value, Hex(match.Groups["value"].Value));
                }
            }
        }
        else if (lines.Any(line => line.StartsWith("DEF ", StringComparison.Ordinal)))
        {
            info = new CompilerDebugInfo(path, "SDCC NoICE");
            foreach (string line in lines)
            {
                if (NoicePattern().Match(line) is { Success: true } match)
                {
                    info.AddSdcc(match.Groups["name"].Value, Hex(match.Groups["value"].Value));
                }
            }
        }
        else if (lines.Any(line => line.StartsWith("M:", StringComparison.Ordinal)) && lines.Any(line => line.StartsWith("L:", StringComparison.Ordinal)))
        {
            info = new CompilerDebugInfo(path, "SDCC CDB");
            foreach (string line in lines)
            {
                if (CdbPattern().Match(line) is { Success: true } match)
                {
                    info.AddSdcc(match.Groups["name"].Value, Hex(match.Groups["value"].Value));
                }
            }
        }
        else if (Z88dkPattern().IsMatch(first))
        {
            info = new CompilerDebugInfo(path, "z88dk map");
            foreach (string line in lines)
            {
                if (Z88dkPattern().Match(line) is { Success: true } match)
                {
                    info.AddZ88dk(match);
                }
            }
        }
        else
        {
            return null;
        }

        return info;
    }

    public bool TryGetLocation(int address, out string file, out int line)
    {
        file = string.Empty;
        line = 0;
        Mark? best = null;
        foreach (((int rank, _), Mark[] marks) in ByFile)
        {
            if (best is not null && rank > best.Rank)
            {
                continue;
            }

            // The last mark at or before the address; at one address the one written last.
            int index = LastAtOrBefore(marks, address);
            if (index < 0 || address - marks[index].Address >= MaxLineLength)
            {
                continue;
            }

            Mark mark = marks[index];
            if (best is null || rank < best.Rank || mark.Address > best.Address || (mark.Address == best.Address && mark.Order > best.Order))
            {
                best = mark;
            }
        }

        if (best is null)
        {
            return false;
        }

        file = best.File;
        line = best.Line;
        return true;
    }

    public bool TryGetAddress(string file, int line, out int address)
    {
        string full = System.IO.Path.GetFullPath(file);
        int found = int.MaxValue;
        foreach (Mark mark in _marks)
        {
            if (mark.Line == line && mark.Address < found && string.Equals(mark.File, full, StringComparison.OrdinalIgnoreCase))
            {
                found = mark.Address;
            }
        }

        address = found == int.MaxValue ? 0 : found;
        return found != int.MaxValue;
    }

    private Dictionary<(int Rank, string File), Mark[]> ByFile => _byFile ??= _marks
        .GroupBy(mark => (mark.Rank, mark.File.ToUpperInvariant()))
        .OrderBy(group => group.Key.Rank)
        .ToDictionary(group => group.Key, group => group.OrderBy(mark => mark.Address).ThenBy(mark => mark.Order).ToArray());

    private static int LastAtOrBefore(Mark[] marks, int address)
    {
        int low = 0;
        int high = marks.Length - 1;
        int found = -1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (marks[middle].Address <= address)
            {
                found = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    private void AddMark(int address, string file, int line, int rank)
    {
        if (address is < 0 or > 0xffff || line < 1)
        {
            return;
        }

        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(_folder, file));
        _marks.Add(new Mark(address, full, line, rank, _marks.Count));
        _byFile = null;
    }

    private void AddSymbol(string name, int value, bool isLabel)
    {
        if (value is < 0 or > 0xffff || name.Length == 0)
        {
            return;
        }

        _symbols[name] = value;
        if (isLabel)
        {
            _constants.Remove(name);
        }
        else
        {
            _constants.Add(name);
        }
    }

    /// <summary>
    /// SDCC's names: <c>C$file$line$…</c> a C line, <c>A$module$line</c> a line of <c>module.asm</c>,
    /// <c>G$name$…</c> a global, <c>Fmodule$name$…</c> a static, a plain name as the assembler sees it.
    /// </summary>
    private void AddSdcc(string name, int value)
    {
        string[] parts = name.Split('$');
        if (parts.Length >= 3 && parts[0] == "C" && int.TryParse(parts[2], CultureInfo.InvariantCulture, out int cLine))
        {
            AddMark(value, parts[1], cLine, 0);
        }
        else if (parts.Length >= 3 && parts[0] == "A" && int.TryParse(parts[2], CultureInfo.InvariantCulture, out int asmLine))
        {
            AddMark(value, parts[1] + ".asm", asmLine, 1);
        }
        else if (parts.Length >= 2 && parts[0] == "G")
        {
            AddSymbol(parts[1], value, isLabel: true);
        }
        else if (parts.Length >= 3 && parts[0].StartsWith('F'))
        {
            AddSymbol(parts[1], value, isLabel: true);
        }
        else if (parts.Length == 1 && !name.StartsWith("s__", StringComparison.Ordinal) && !name.StartsWith("l__", StringComparison.Ordinal) &&
                 !name.StartsWith('.'))
        {
            AddSymbol(name, value, isLabel: true);
        }
    }

    /// <summary>
    /// z88dk's lines: <c>name = $VALUE ; kind, scope, , module, section, location</c>. <c>__C_LINE_</c> names mark C lines
    /// (location <c>file::function::…:line</c>); those without a section are the preprocessor's. <c>__ASM_LINE_</c> names mark
    /// lines of assembly sources.
    /// </summary>
    private void AddZ88dk(Match match)
    {
        string name = match.Groups["name"].Value;
        int value = Hex(match.Groups["value"].Value);
        string[] fields = match.Groups["rest"].Value.Split(',', 6);
        string kind = fields[0].Trim();
        string section = fields.Length > 4 ? fields[4].Trim() : string.Empty;
        string location = fields.Length > 5 ? fields[5].Trim() : string.Empty;
        if (name.StartsWith("__C_LINE_", StringComparison.Ordinal) || name.StartsWith("__ASM_LINE_", StringComparison.Ordinal))
        {
            bool isC = name.StartsWith("__C_LINE_", StringComparison.Ordinal);
            int colon = location.LastIndexOf(':');
            if ((isC && section.Length == 0) || colon <= 0 || !int.TryParse(location[(colon + 1)..], CultureInfo.InvariantCulture, out int line))
            {
                return;
            }

            string file = location[..colon];
            int function = file.IndexOf("::", StringComparison.Ordinal);
            AddMark(value, function >= 0 ? file[..function] : file, line, isC ? 0 : 1);
        }
        else if (!name.StartsWith("__CDBINFO__", StringComparison.Ordinal) && kind is "addr" or "const")
        {
            AddSymbol(name, value, kind == "addr");
        }
    }

    private static int Hex(string text) =>
        long.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long value) && value <= int.MaxValue ? (int)value : -1;

    [GeneratedRegex(@"^\s+(?<value>[0-9A-Fa-f]{4,8})\s+(?<name>[^\s.][^\s]*)")]
    private static partial Regex SdccMapPattern();

    [GeneratedRegex(@"^DEF\s+(?<name>\S+)\s+0x(?<value>[0-9A-Fa-f]+)\s*$")]
    private static partial Regex NoicePattern();

    [GeneratedRegex(@"^L:(?<name>[^:]+):(?<value>[0-9A-Fa-f]+)\s*$")]
    private static partial Regex CdbPattern();

    [GeneratedRegex(@"^(?<name>\S+)\s+= \$(?<value>[0-9A-Fa-f]+) ; (?<rest>.*)$")]
    private static partial Regex Z88dkPattern();
}

/// <summary>Debug files YATE can read for a program it did not build.</summary>
public static class DebugFile
{
    public const string Description =
        "a listing of sjasmplus (--lst), SDCC's .noi, .cdb or .map (--debug), z88dk's .map (-debug -m), or the .debug.json of YATE's BASIC compiler";

    /// <exception cref="FormatException">The file is none of them.</exception>
    public static IDebugInfo Load(string path)
    {
        string text = File.ReadAllText(path);
        if (YATE.Basic.BasicDebugInfo.IsSavedFile(text))
        {
            return YATE.Basic.BasicDebugInfo.Load(path);
        }

        string[] lines = File.ReadAllLines(path);
        if (lines.FirstOrDefault()?.StartsWith("|SLD.data.version", StringComparison.Ordinal) == true)
        {
            throw new FormatException("An SLD file is read when YATE builds the sjasmplus project; for a program built elsewhere use its listing (--lst).");
        }

        if (CompilerDebugInfo.TryParse(path, lines) is { } info)
        {
            return info.LineCount > 0 || info.Symbols.Count > 0
                ? info
                : throw new FormatException($"The {info.Format} file has no source lines and no symbols.");
        }

        try
        {
            return ListingFile.Parse(path, lines);
        }
        catch (FormatException)
        {
            throw new FormatException($"{System.IO.Path.GetFileName(path)} is not {Description}.");
        }
    }
}
