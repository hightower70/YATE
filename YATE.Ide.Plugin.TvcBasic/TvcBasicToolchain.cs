using System.Text;
using YATE.Basic;
using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.TvcBasic;

/// <summary>
/// Compiles the project's main <c>.bas</c> file in-process. Besides the code it writes the listing (<c>.lst</c>), the
/// tape file with the loader line (<c>.cas</c>) and the debug information (<c>.debug.json</c>) into the project's
/// <c>build</c> folder.
/// </summary>
public sealed class TvcBasicToolchain : IToolchain
{
    public string Id => "tvcbasic";

    public string DisplayName => "TVC BASIC compiler";

    public async Task<CompileResult> CompileAsync(CompileRequest request, CancellationToken cancellationToken = default)
    {
        string text = await File.ReadAllTextAsync(request.MainFile, Encoding.UTF8, cancellationToken);
        var options = new BasicCompilerOptions
        {
            TrackLines = Flag(request, TvcBasicPlugin.TrackLinesSetting),
            StopKey = Flag(request, TvcBasicPlugin.StopKeySetting),
        };

        BasicCompilation compilation = await Task.Run(() => BasicCompiler.Compile(text, request.MainFile, options), cancellationToken);
        var diagnostics = new List<Diagnostic>(compilation.Diagnostics);
        if (compilation.Success)
        {
            string build = Path.Combine(request.ProjectDirectory, "build");
            Directory.CreateDirectory(build);
            string name = Path.GetFileNameWithoutExtension(request.MainFile);
            string listing = Path.Combine(build, name + ".lst");
            string cas = Path.Combine(build, name + ".cas");
            await File.WriteAllTextAsync(listing, compilation.Listing, cancellationToken);
            await File.WriteAllBytesAsync(cas, compilation.CasFile, cancellationToken);
            string debug = Path.Combine(build, name + BasicDebugInfo.FileEnding);
            compilation.DebugInfo?.Save(debug);
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, $"Listing: {listing}"));
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, $"Debug information (lines, variables): {debug}"));
            diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, $"Tape file, starts itself after LOAD: {cas}"));
        }

        return new CompileResult
        {
            Success = compilation.Success,
            Diagnostics = diagnostics,
            Segments = compilation.Segments,
            DebugInfo = compilation.DebugInfo,
        };
    }

    private static bool Flag(CompileRequest request, string key) =>
        !request.Settings.TryGetValue(key, out string? value) || !string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
}
