using System.Globalization;
using System.Text.RegularExpressions;
using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>Finds out where each part of a program has to be loaded, which the raw image does not say.</summary>
internal static partial class SjasmplusSegments
{
    /// <summary>
    /// Reads sjasmplus's Intel HEX output, which has the bytes in source order with the address each was assembled for.
    /// Code between DISP and ENT is assembled for another address than the one it is stored at. sjasmplus reports the
    /// distance of every ORG that moves the output, so a jump of the address without such a report is a DISP.
    /// </summary>
    public static IReadOnlyList<LoadSegment> Parse(IEnumerable<string> hexLines, string assemblerOutput)
    {
        var skips = new Queue<int>(SkipRegex().Matches(assemblerOutput)
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)));
        var segments = new List<LoadSegment>();
        var data = new List<byte>();
        int start = 0;
        int assembledEnd = -1;
        int upperAddress = 0;

        foreach (string line in hexLines.Where(line => line.StartsWith(':')))
        {
            byte[] record = Convert.FromHexString(line.AsSpan(1).Trim());
            byte type = record[3];
            byte[] bytes = record[4..^1];
            if (type is 2 or 4)
            {
                upperAddress = (bytes[0] << 8 | bytes[1]) << (type == 4 ? 16 : 4);
                continue;
            }

            if (type != 0 || bytes.Length == 0)
            {
                continue;
            }

            int address = upperAddress + (record[1] << 8 | record[2]);
            if (assembledEnd < 0)
            {
                start = address;
            }
            else if (address != assembledEnd && IsOrg(skips, address - (start + data.Count)))
            {
                segments.Add(new LoadSegment(start, data.ToArray()));
                data.Clear();
                start = address;
            }

            data.AddRange(bytes);
            assembledEnd = address + bytes.Length;
        }

        if (data.Count > 0)
        {
            segments.Add(new LoadSegment(start, data.ToArray()));
        }

        return segments;
    }

    /// <summary>Several ORGs without bytes between them add up.</summary>
    private static bool IsOrg(Queue<int> skips, int distance)
    {
        int sum = 0;
        int count = 0;
        foreach (int skip in skips)
        {
            sum += skip;
            count++;
            if (sum == distance)
            {
                for (int i = 0; i < count; i++)
                {
                    skips.Dequeue();
                }

                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"\[fileorg\].*bytes skipped: (-?\d+)")]
    private static partial Regex SkipRegex();
}
