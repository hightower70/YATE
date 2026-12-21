using System.Reflection;
using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>The Z80/sjasmplus editor language: file extensions + the embedded AvaloniaEdit highlighting.</summary>
internal sealed class Z80Language : ILanguage
{
    private const string HighlightingResource = "YATE.Ide.Plugin.Sjasmplus.Resources.Z80.xshd";

    public string Id => "z80-sjasmplus";

    public string DisplayName => "Z80 assembly (sjasmplus)";

    public IReadOnlyList<string> FileExtensions { get; } = new[] { ".asm", ".z80", ".inc", ".s", ".a80" };

    public string GetHighlightingXshd()
    {
        using Stream? stream = typeof(Z80Language).Assembly.GetManifestResourceStream(HighlightingResource);
        if (stream is null)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
