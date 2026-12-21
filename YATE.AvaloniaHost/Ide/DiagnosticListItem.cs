using System.IO;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Ide;

/// <summary>Wraps a build <see cref="Diagnostic"/> for display in the error list.</summary>
public sealed class DiagnosticListItem
{
    public DiagnosticListItem(Diagnostic diagnostic)
    {
        Diagnostic = diagnostic;

        string severity = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            _ => "info",
        };

        string location = diagnostic.File is { Length: > 0 } file
            ? $"{Path.GetFileName(file)}({diagnostic.Line}): "
            : string.Empty;

        Display = $"{severity}: {location}{diagnostic.Message}";
    }

    public Diagnostic Diagnostic { get; }

    public string Display { get; }
}
