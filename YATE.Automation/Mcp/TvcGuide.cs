using System.Reflection;
using System.Text;

namespace YATE.Automation.Mcp;

/// <summary>
/// The programming guide of the repository, <c>TVCskill.md</c>, cut into its top-level chapters, with a last chapter on
/// the BASIC compiler (<c>Mcp/TvcBasicGuide.md</c>).
/// </summary>
public static class TvcGuide
{
    private static readonly Lazy<IReadOnlyList<(string Title, string Text)>> LazyChapters = new(ReadChapters);

    public static IReadOnlyList<(string Title, string Text)> Chapters => LazyChapters.Value;

    public static string Contents =>
        string.Join('\n', Chapters.Select((chapter, i) => $"{i + 1}. {chapter.Title} ({chapter.Text.Length / 1000 + 1} KB)"));

    public static string FullText => string.Concat(Chapters.Select(chapter => chapter.Text));

    /// <summary>Lines with a text, each with the number of its chapter.</summary>
    public static IEnumerable<string> Search(string text) =>
        Chapters.SelectMany((chapter, i) => chapter.Text.Split('\n')
            .Where(line => line.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(line => $"[{i + 1}] {line.Trim()}"));

    private static IReadOnlyList<(string Title, string Text)> ReadChapters()
    {
        var chapters = new List<(string Title, string Text)>();
        var text = new StringBuilder();
        string title = string.Empty;
        bool inCode = false;
        foreach (string line in ReadLines("TVCskill.md").Concat(ReadLines("TvcBasicGuide.md")))
        {
            inCode ^= line.TrimStart().StartsWith("```", StringComparison.Ordinal);
            if (!inCode && line.StartsWith("# ", StringComparison.Ordinal))
            {
                Add();
                title = line[2..].Trim();
            }

            text.Append(line).Append('\n');
        }

        Add();

        return chapters;

        static IEnumerable<string> ReadLines(string resource)
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
        }

        void Add()
        {
            if (text.Length > 0)
            {
                chapters.Add((title, text.ToString()));
                text.Clear();
            }
        }
    }
}
