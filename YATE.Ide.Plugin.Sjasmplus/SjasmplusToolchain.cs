using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>
/// Toolchain that builds a project by shelling out to the external <c>sjasmplus</c> assembler:
/// <c>sjasmplus --raw=out.bin --sld=out.sld [--inc=dir…] main.asm</c>. It returns the raw image as a
/// <see cref="LoadSegment"/>, parses the assembler's messages into <see cref="Diagnostic"/>s, and turns
/// the SLD file into neutral <see cref="IDebugInfo"/>. CAS wrapping is left to the host (YATE.Core).
/// </summary>
internal sealed partial class SjasmplusToolchain : IToolchain
{
    /// <summary>Settings key (in <see cref="CompileRequest.Settings"/>) for the sjasmplus executable path.</summary>
    public const string ExecutablePathSetting = "sjasmplus.path";

    /// <summary>Settings key for an explicit load address (hex like $1A00 or decimal); else taken from the SLD.</summary>
    public const string LoadAddressSetting = "sjasmplus.loadAddress";

    /// <summary>Settings key for extra command-line arguments appended verbatim.</summary>
    public const string ExtraArgumentsSetting = "sjasmplus.extraArgs";

    private const string DefaultExecutable = "sjasmplus";

    public string Id => "sjasmplus";

    public string DisplayName => "sjasmplus";

    public async Task<CompileResult> CompileAsync(CompileRequest request, CancellationToken cancellationToken = default)
    {
        string executable = GetSetting(request, ExecutablePathSetting, DefaultExecutable);
        string workDir = Directory.CreateTempSubdirectory("yate-sjasmplus-").FullName;
        string binPath = Path.Combine(workDir, "out.bin");
        string sldPath = Path.Combine(workDir, "out.sld");

        try
        {
            var args = new List<string>
            {
                "--nologo",
                "--msg=all",
                $"--raw={binPath}",
                $"--sld={sldPath}",
            };
            foreach (string include in request.IncludeDirectories)
            {
                args.Add($"--inc={include}");
            }

            string extra = GetSetting(request, ExtraArgumentsSetting, string.Empty);
            if (!string.IsNullOrWhiteSpace(extra))
            {
                args.Add(extra);
            }

            args.Add(request.MainFile);

            (int exitCode, string stdout, string stderr) = await RunAsync(
                executable, args, request.ProjectDirectory, cancellationToken).ConfigureAwait(false);

            List<Diagnostic> diagnostics = ParseDiagnostics(stdout, stderr, request.ProjectDirectory);
            bool hasErrors = exitCode != 0 || diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

            if (hasErrors || !File.Exists(binPath))
            {
                if (!diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                        $"sjasmplus exited with code {exitCode} and produced no output."));
                }

                return new CompileResult { Success = false, Diagnostics = diagnostics };
            }

            byte[] image = await File.ReadAllBytesAsync(binPath, cancellationToken).ConfigureAwait(false);
            SjasmplusDebugInfo debug = SjasmplusSldParser.Parse(sldPath, request.ProjectDirectory);
            int loadAddress = ResolveLoadAddress(request, debug);

            return new CompileResult
            {
                Success = true,
                Diagnostics = diagnostics,
                Segments = new[] { new LoadSegment(loadAddress, image) },
                DebugInfo = debug,
            };
        }
        catch (Win32Exception)
        {
            return new CompileResult
            {
                Success = false,
                Diagnostics = new[]
                {
                    new Diagnostic(DiagnosticSeverity.Error,
                        $"Could not run sjasmplus. Set its path in the plug-in configuration (tried '{executable}')."),
                },
            };
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private static int ResolveLoadAddress(CompileRequest request, SjasmplusDebugInfo debug)
    {
        string setting = GetSetting(request, LoadAddressSetting, string.Empty);
        if (TryParseNumber(setting, out int explicitAddress))
        {
            return explicitAddress;
        }

        return debug.LowestAddress ?? 0;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string executable, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        return (process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }

    private static List<Diagnostic> ParseDiagnostics(string stdout, string stderr, string projectDirectory)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (string line in EnumerateLines(stderr).Concat(EnumerateLines(stdout)))
        {
            Match match = DiagnosticRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            string file = match.Groups["file"].Value.Trim();
            string absolute = Path.IsPathRooted(file)
                ? Path.GetFullPath(file)
                : Path.GetFullPath(Path.Combine(projectDirectory, file));
            int lineNumber = int.TryParse(match.Groups["line"].Value, out int parsed) ? parsed : 0;
            DiagnosticSeverity severity = match.Groups["sev"].Value.Equals("warning", StringComparison.OrdinalIgnoreCase)
                ? DiagnosticSeverity.Warning
                : DiagnosticSeverity.Error;

            diagnostics.Add(new Diagnostic(severity, match.Groups["msg"].Value.Trim(), absolute, lineNumber));
        }

        return diagnostics;
    }

    private static IEnumerable<string> EnumerateLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static string GetSetting(CompileRequest request, string key, string fallback)
        => request.Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    private static bool TryParseNumber(string text, out int value)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            value = 0;
            return false;
        }

        if (text.StartsWith('$'))
        {
            return int.TryParse(text[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        return int.TryParse(text, out value);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // best-effort cleanup of the temp build directory
        }
    }

    // sjasmplus:  file(line): error: message   /   file(line): warning: message
    [GeneratedRegex(@"^(?<file>.+?)\((?<line>\d+)\):\s*(?<sev>error|warning):\s*(?<msg>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticRegex();
}
