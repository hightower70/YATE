using System.Text;

namespace YATE.Core.Emulation.Files;

/// <summary>
/// Generates DOS style 8.3 short file names in a portable way.
/// The legacy WPF code used the Windows-only kernel32 GetShortPathName to obtain the real NTFS
/// 8.3 alias; that is not available on Linux/macOS, so this produces a valid, deterministic
/// synthetic 8.3 name instead (e.g. "LongName.text" -> "LONGNA~1.TEX").
/// </summary>
public static class ShortFilenameHelper
{
    private const int BaseLength = 8;
    private const int ExtensionLength = 3;

    /// <summary>
    /// Converts a leaf file or directory name to an uppercase 8.3 short name.
    /// </summary>
    public static string ToShortName(string longName)
    {
        if (string.IsNullOrEmpty(longName))
        {
            return string.Empty;
        }

        int lastDot = longName.LastIndexOf('.');

        // A leading dot (or no dot) means there is no real extension.
        string rawBase = lastDot > 0 ? longName.Substring(0, lastDot) : longName;
        string rawExtension = lastDot > 0 ? longName.Substring(lastDot + 1) : string.Empty;

        string cleanBase = CleanSegment(rawBase);
        string cleanExtension = CleanSegment(rawExtension);

        if (cleanBase.Length == 0)
        {
            cleanBase = "_";
        }

        // Determine whether the name already fits the 8.3 form without mangling.
        bool baseFits = cleanBase.Length <= BaseLength && cleanBase.Length == rawBase.Length;
        bool extensionFits = cleanExtension.Length == rawExtension.Length;
        bool singleDot = lastDot == longName.IndexOf('.');

        string shortBase;
        if (baseFits && extensionFits && singleDot)
        {
            shortBase = cleanBase;
        }
        else
        {
            string prefix = cleanBase.Length > 6 ? cleanBase.Substring(0, 6) : cleanBase;
            shortBase = prefix + "~1";
        }

        string shortExtension = cleanExtension.Length > ExtensionLength
            ? cleanExtension.Substring(0, ExtensionLength)
            : cleanExtension;

        return shortExtension.Length > 0 ? shortBase + "." + shortExtension : shortBase;
    }

    /// <summary>
    /// Converts a leaf name to a unique uppercase 8.3 short name by adding or advancing a numeric
    /// "~n" tail when the generated name already exists.
    /// </summary>
    public static string ToUniqueShortName(string longName, IEnumerable<string> existingNames)
    {
        HashSet<string> existing = existingNames as HashSet<string> ?? new(existingNames, StringComparer.OrdinalIgnoreCase);
        string shortName = ToShortName(longName);
        if (!existing.Contains(shortName))
        {
            return shortName;
        }

        SplitShortName(shortName, out string baseName, out string extension);
        string cleanBase = StripNumericTail(baseName);
        if (cleanBase.Length == 0)
        {
            cleanBase = "_";
        }

        for (int index = 1; index < 1_000_000; index++)
        {
            string suffix = "~" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            int prefixLength = Math.Max(1, BaseLength - suffix.Length);
            string prefix = cleanBase.Length > prefixLength ? cleanBase.Substring(0, prefixLength) : cleanBase;
            string candidateBase = prefix + suffix;
            string candidate = extension.Length > 0 ? candidateBase + "." + extension : candidateBase;
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Could not generate a unique 8.3 file name.");
    }

    /// <summary>
    /// The short names of all entries of a folder, in the same order. Names that are short already are kept;
    /// the others get different ones.
    /// </summary>
    public static string[] ToShortNames(IReadOnlyList<string> longNames)
    {
        string[] shortNames = longNames.Select(ToShortName).ToArray();
        bool[] isShort = longNames.Select((name, i) => name.Equals(shortNames[i], StringComparison.OrdinalIgnoreCase)).ToArray();
        HashSet<string> used = new(shortNames.Where((_, i) => isShort[i]), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < shortNames.Length; i++)
        {
            if (!isShort[i])
            {
                shortNames[i] = ToUniqueShortName(longNames[i], used);
                used.Add(shortNames[i]);
            }
        }

        return shortNames;
    }

    private static void SplitShortName(string shortName, out string baseName, out string extension)
    {
        int dot = shortName.LastIndexOf('.');
        if (dot > 0)
        {
            baseName = shortName.Substring(0, dot);
            extension = shortName.Substring(dot + 1);
        }
        else
        {
            baseName = shortName;
            extension = string.Empty;
        }
    }

    private static string StripNumericTail(string baseName)
    {
        int tilde = baseName.LastIndexOf('~');
        if (tilde <= 0 || tilde == baseName.Length - 1)
        {
            return baseName;
        }

        for (int index = tilde + 1; index < baseName.Length; index++)
        {
            if (!char.IsDigit(baseName[index]))
            {
                return baseName;
            }
        }

        return baseName.Substring(0, tilde);
    }

    private static string CleanSegment(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            char upper = char.ToUpperInvariant(c);
            if ((upper >= 'A' && upper <= 'Z') || (upper >= '0' && upper <= '9') ||
                upper is '_' or '-' or '!' or '#' or '$' or '%' or '&' or '(' or ')' or '@' or '^' or '{' or '}' or '~')
            {
                builder.Append(upper);
            }
            // characters that are not valid in an 8.3 name (spaces, dots, etc.) are dropped
        }

        return builder.ToString();
    }
}
