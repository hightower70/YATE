namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>
/// Parses a sjasmplus SLD (Source Level Debugging) file into <see cref="SjasmplusDebugInfo"/>.
/// <para>
/// SLD v1 is pipe-separated, one record per line, with a leading <c>|SLD.data.version|N</c> header.
/// Record layout (0-based fields):
///   0 source-file · 1 source-line · 2 def-file · 3 def-line · 4 page · 5 value · 6 type · 7 data
/// The types we consume: <c>T</c> = trace (executable code → address↔line), <c>L</c> = label
/// (symbol → value). Other types are ignored. Malformed lines are skipped, so a format mismatch
/// degrades to "no debug info" rather than throwing. (Field positions verified against sjasmplus SLD
/// v1 — adjust the FieldXxx constants if a newer version reorders them.)
/// </para>
/// </summary>
internal static class SjasmplusSldParser
{
    private const int FieldSourceFile = 0;
    private const int FieldSourceLine = 1;
    private const int FieldValue = 5;
    private const int FieldType = 6;
    private const int FieldData = 7;
    private const int MinFields = 7;

    public static SjasmplusDebugInfo Parse(string sldPath, string projectDirectory)
    {
        var info = new SjasmplusDebugInfo();
        if (!File.Exists(sldPath))
        {
            return info;
        }

        foreach (string rawLine in File.ReadLines(sldPath))
        {
            string line = rawLine.TrimEnd();
            if (line.Length == 0 || line.StartsWith('|'))
            {
                continue; // header / directive lines start with '|'
            }

            string[] fields = line.Split('|');
            if (fields.Length < MinFields)
            {
                continue;
            }

            string type = fields[FieldType].Trim();
            switch (type)
            {
                case "T":
                    AddTrace(info, fields, projectDirectory);
                    break;
                case "L":
                    AddLabel(info, fields);
                    break;
            }
        }

        return info;
    }

    private static void AddTrace(SjasmplusDebugInfo info, string[] fields, string projectDirectory)
    {
        if (!TryParseInt(fields[FieldValue], out int address) ||
            !int.TryParse(fields[FieldSourceLine], out int lineNumber))
        {
            return;
        }

        string sourceFile = fields[FieldSourceFile].Trim();
        if (sourceFile.Length == 0)
        {
            return;
        }

        string absolute = Path.IsPathRooted(sourceFile)
            ? Path.GetFullPath(sourceFile)
            : Path.GetFullPath(Path.Combine(projectDirectory, sourceFile));

        info.AddLocation(address, absolute, lineNumber);
    }

    private static void AddLabel(SjasmplusDebugInfo info, string[] fields)
    {
        if (fields.Length <= FieldData || !TryParseInt(fields[FieldValue], out int value))
        {
            return;
        }

        // The data field carries the label, sometimes as "module,macro,name" or "..,name"; take the
        // last non-empty comma segment as the symbol name.
        string data = fields[FieldData].Trim();
        string name = data;
        int comma = data.LastIndexOf(',');
        if (comma >= 0 && comma < data.Length - 1)
        {
            name = data[(comma + 1)..];
        }

        if (name.Length > 0)
        {
            info.AddSymbol(name, value);
        }
    }

    private static bool TryParseInt(string text, out int value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith('$'))
        {
            string hex = text[0] == '$' ? text[1..] : text[2..];
            return int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        return int.TryParse(text, out value);
    }
}
