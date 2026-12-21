using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using YATE.Ide.Contracts;

namespace YATE.Ide.Plugin.Sjasmplus;

/// <summary>
/// Toolchain that builds a project by shelling out to the external <c>sjasmplus</c> assembler:
/// <c>sjasmplus --raw=out.bin --sld=out.sld --hex=out.hex [--inc=dir…] main.asm</c>. It returns one
/// <see cref="LoadSegment"/> for each ORG, parses the assembler's messages into <see cref="Diagnostic"/>s, and turns
/// the SLD file into neutral <see cref="IDebugInfo"/>. CAS wrapping is left to the host (YATE.Core).
/// </summary>
internal sealed partial class SjasmplusToolchain : IToolchain
{
    /// <summary>Settings key (in <see cref="CompileRequest.Settings"/>) for the sjasmplus executable path.</summary>
    public const string ExecutablePathSetting = "sjasmplus.path";

    /// <summary>Settings key for an explicit load address (hex like $1A00 or decimal) of the whole image; else each ORG gives its own.</summary>
    public const string LoadAddressSetting = "sjasmplus.loadAddress";

    /// <summary>Settings key for extra command-line arguments appended verbatim.</summary>
    public const string ExtraArgumentsSetting = "sjasmplus.extraArgs";

    private const string BlockedPrefix = "blocked_by_yate_";
    private const string DeviceSource = "    DEVICE NOSLOT64K\n";

    /// <summary>Directives that run programs or write files on this computer, and UNDEFINE, which would allow them again.</summary>
    private static readonly string[] BlockedDirectives =
    [
        "LUA", "INCLUDELUA", "SHELLEXEC", "UNDEFINE", "OUTPUT", "TAPOUT", "EXPORT", "LABELSLIST", "CSPECTMAP", "BPLIST",
        "EMPTYTAP", "EMPTYTRD", "SAVE3DOS", "SAVEAMSDOS", "SAVEBIN", "SAVECDT", "SAVECPCSNA", "SAVECPR", "SAVEDEV", "SAVEHOB",
        "SAVENEX", "SAVESNA", "SAVETAP", "SAVETRD"
    ];

    private const string DefaultExecutable = "sjasmplus";

    public string Id => "sjasmplus";

    public string DisplayName => "sjasmplus";

    public async Task<CompileResult> CompileAsync(CompileRequest request, CancellationToken cancellationToken = default)
    {
        string executable = GetSetting(request, ExecutablePathSetting, DefaultExecutable);
        string workDir = Directory.CreateTempSubdirectory("yate-sjasmplus-").FullName;
        string binPath = Path.Combine(workDir, "out.bin");
        string sldPath = Path.Combine(workDir, "out.sld");
        string hexPath = Path.Combine(workDir, "out.hex");

        try
        {
            var args = new List<string>
            {
                "--nologo",
                "--msg=all",
                $"--raw={binPath}",
                $"--sld={sldPath}",
                "--fullpath",
                $"--hex={hexPath}",
            };
            if (!request.AllowCommands)
            {
                // As undefined words they give an error. A source can get around this with DEFINE+, so on Windows
                // RunAsync also takes the right to start programs away.
                foreach (string directive in BlockedDirectives)
                {
                    args.Add($"-D{directive}={BlockedPrefix}{directive}");
                    args.Add($"-D{directive.ToLowerInvariant()}={BlockedPrefix}{directive}");
                }
            }

            foreach (string include in request.IncludeDirectories)
            {
                args.Add($"--inc={include}");
            }

            string extra = GetSetting(request, ExtraArgumentsSetting, string.Empty);
            if (!string.IsNullOrWhiteSpace(extra))
            {
                args.Add(extra);
            }

            args.Add("-Wfileorg"); // SjasmplusSegments needs these messages
            args.Add("-"); // the first source is the standard input, see RunAsync
            args.Add(request.MainFile);

            // sjasmplus writes debug data only for a device. The source can still choose another one.
            string firstSource = request.Target.Id == SjasmplusProjectType.CpuTargetId ? DeviceSource : string.Empty;

            (int exitCode, string stdout, string stderr) = await RunAsync(
                executable, args, request.ProjectDirectory, firstSource, request.AllowCommands, cancellationToken).ConfigureAwait(false);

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
            IReadOnlyList<LoadSegment> segments = TryParseNumber(GetSetting(request, LoadAddressSetting, string.Empty), out int loadAddress)
                ? [new LoadSegment(loadAddress, image)]
                : SjasmplusSegments.Parse(File.ReadLines(hexPath), stderr + stdout);

            return new CompileResult
            {
                Success = true,
                Diagnostics = diagnostics,
                Segments = segments,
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

    /// <param name="firstSource">
    /// Goes to the standard input. sjasmplus waits for it before it reads any other source, so by then the limits are set.
    /// </param>
    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(
        string executable, IReadOnlyList<string> arguments, string workingDirectory, string firstSource, bool allowCommands,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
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
        using CancellationTokenRegistration kill = cancellationToken.Register(() => process.Kill(entireProcessTree: true));
        using ChildProcessBlocker? blocker =
            !allowCommands && OperatingSystem.IsWindows() ? new ChildProcessBlocker(process) : null;

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.StandardInput.WriteAsync(firstSource).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It ended without reading, for example because of a wrong argument; its messages say why.
        }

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

            string message = match.Groups["msg"].Value.Trim();
            if (BlockedRegex().Match(message) is { Success: true } blocked)
            {
                message = $"{blocked.Groups[1].Value} is blocked: running commands and writing files is not allowed here.";
            }

            string file = match.Groups["file"].Value.Trim();
            string absolute = Path.IsPathRooted(file)
                ? Path.GetFullPath(file)
                : Path.GetFullPath(Path.Combine(projectDirectory, file));
            int lineNumber = int.TryParse(match.Groups["line"].Value, out int parsed) ? parsed : 0;
            DiagnosticSeverity severity = match.Groups["sev"].Value.Equals("warning", StringComparison.OrdinalIgnoreCase)
                ? DiagnosticSeverity.Warning
                : DiagnosticSeverity.Error;

            diagnostics.Add(new Diagnostic(severity, message, absolute, lineNumber));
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
    [GeneratedRegex(BlockedPrefix + "([A-Z0-9]+)")]
    private static partial Regex BlockedRegex();

    [GeneratedRegex(@"^(?<file>.+?)\((?<line>\d+)\):\s*(?<sev>error|warning):\s*(?<msg>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticRegex();
}
