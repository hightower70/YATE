using System.Diagnostics;
using System.Text;
using YATE.Core.Emulation.Files;
using YATE.Ide.Contracts;

namespace YATE.Automation.Building;

public sealed class BuildOptions
{
    /// <summary>The user's settings for the compiler plug-in, such as the path of the assembler.</summary>
    public IReadOnlyDictionary<string, string> PluginSettings { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Allows a project to run commands on this computer: its pre-build and post-build commands, its own assembler path
    /// and arguments, and the assembler's directives that start programs. A person who presses Build has chosen to; an
    /// LLM may not have seen what a project contains.
    /// </summary>
    public bool AllowCommands { get; init; }
}

/// <param name="Summary">One line for a status bar, starting with the project's name.</param>
/// <param name="OutputFiles">What was written, absolute paths.</param>
public sealed record BuildResult(
    bool Success,
    string Summary,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<LoadSegment> Segments,
    IReadOnlyList<string> OutputFiles,
    IDebugInfo? DebugInfo);

/// <summary>Builds a project without any user interface: commands, compiler, output files.</summary>
public static class BuildService
{
    public static async Task<BuildResult> BuildAsync(
        AsmProject project,
        IProjectType projectType,
        BuildOptions options,
        Action<Diagnostic>? report = null,
        CancellationToken cancellationToken = default)
    {
        var diagnostics = new List<Diagnostic>();
        var outputFiles = new List<string>();

        void Report(Diagnostic diagnostic)
        {
            diagnostics.Add(diagnostic);
            report?.Invoke(diagnostic);
        }

        BuildResult Failed(string reason) =>
            new(false, $"{project.Name} — {reason}", diagnostics, [], outputFiles, null);

        if (!options.AllowCommands && project.PreBuild.Count + project.PostBuild.Count > 0)
        {
            Report(Error("The project has pre-build or post-build commands, and running commands is not allowed here."));
            return Failed("build FAILED (commands not allowed)");
        }

        try
        {
            if (!await RunCommandsAsync(project, project.PreBuild, "pre-build", Report, cancellationToken))
            {
                return Failed("pre-build FAILED");
            }

            CompileResult result = await projectType.Toolchain.CompileAsync(
                CreateRequest(project, projectType, options, Report), cancellationToken);
            foreach (Diagnostic diagnostic in result.Diagnostics)
            {
                Report(diagnostic);
            }

            if (!result.Success)
            {
                return Failed("build FAILED");
            }

            await WriteOutputAsync(project, result.Segments, outputFiles, Report, cancellationToken);
            if (!await RunCommandsAsync(project, project.PostBuild, "post-build", Report, cancellationToken))
            {
                return Failed("post-build FAILED");
            }

            int bytes = result.Segments.Sum(segment => segment.Data.Length);
            int load = result.Segments.Count > 0 ? result.Segments[0].LoadAddress : 0;

            return new BuildResult(
                true, $"{project.Name} — build OK ({bytes} bytes @ ${load:X4})", diagnostics, result.Segments, outputFiles, result.DebugInfo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Report(Error($"Build failed: {ex.Message}"));
            return Failed("build FAILED");
        }
    }

    private static CompileRequest CreateRequest(
        AsmProject project, IProjectType projectType, BuildOptions options, Action<Diagnostic> report)
    {
        BuildTarget target =
            projectType.Targets.FirstOrDefault(t => string.Equals(t.Id, project.TargetId, StringComparison.OrdinalIgnoreCase))
            ?? projectType.Targets.FirstOrDefault()
            ?? new BuildTarget(project.TargetId, project.TargetId);

        var settings = new Dictionary<string, string>(options.PluginSettings, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in project.Settings)
        {
            if (!options.AllowCommands && (key.EndsWith(".path", StringComparison.OrdinalIgnoreCase) ||
                                           key.EndsWith(".extraArgs", StringComparison.OrdinalIgnoreCase)))
            {
                report(new Diagnostic(DiagnosticSeverity.Warning, $"The project's setting '{key}' is not used: commands are not allowed here."));
                continue;
            }

            settings[key] = value;
        }

        return new CompileRequest
        {
            ProjectDirectory = project.Directory,
            MainFile = project.IsFileListMode ? WriteFileListMaster(project) : project.ResolveAbsolute(project.MainFile),
            Target = target,
            IncludeDirectories = project.IncludeDirectories.Select(project.ResolveAbsolute).ToList(),
            Settings = settings,
            AllowCommands = options.AllowCommands,
        };
    }

    /// <summary>Runs each shell command in the project directory and reports its output.</summary>
    private static async Task<bool> RunCommandsAsync(
        AsmProject project, IReadOnlyList<string> commands, string phase, Action<Diagnostic> report, CancellationToken cancellationToken)
    {
        foreach (string command in commands)
        {
            report(Info($"[{phase}] {command}"));
            (int exitCode, string output) = await RunShellAsync(command, project.Directory, cancellationToken);
            foreach (string line in output.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)))
            {
                report(Info(line.TrimEnd()));
            }

            if (exitCode != 0)
            {
                report(Error($"[{phase}] command failed (exit {exitCode}): {command}"));
                return false;
            }
        }

        return true;
    }

    private static async Task<(int ExitCode, string Output)> RunShellAsync(
        string commandLine, string workingDirectory, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        startInfo.ArgumentList.Add(commandLine);

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        using CancellationTokenRegistration kill = cancellationToken.Register(() => process.Kill(entireProcessTree: true));
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        return (process.ExitCode, await stdout + await stderr);
    }

    /// <summary>
    /// Generates <c>build/_generated_master.asm</c> that <c>include</c>s the project's Files in order
    /// (absolute paths), so the ordered file list is the compilation unit — no includes in the sources.
    /// </summary>
    private static string WriteFileListMaster(AsmProject project)
    {
        string buildDirectory = Path.Combine(project.Directory, "build");
        Directory.CreateDirectory(buildDirectory);
        string masterPath = Path.Combine(buildDirectory, "_generated_master.asm");

        var builder = new StringBuilder();
        builder.AppendLine("; Auto-generated by the YATE IDE from the project file list. Do not edit.");
        foreach (string file in project.Files)
        {
            builder.AppendLine($"    include \"{project.ResolveAbsolute(file).Replace('\\', '/')}\"");
        }

        File.WriteAllText(masterPath, builder.ToString());

        return masterPath;
    }

    /// <summary>
    /// Writes <c>build/&lt;main&gt;.bin</c> with all bytes in source order, one <c>&lt;main&gt;.&lt;address&gt;.bin</c> per
    /// segment if there are several, and the CAS file if the project wants one.
    /// </summary>
    private static async Task WriteOutputAsync(
        AsmProject project, IReadOnlyList<LoadSegment> segments, List<string> outputFiles, Action<Diagnostic> report, CancellationToken cancellationToken)
    {
        string binPath = project.ResolveAbsolute(Path.Combine("build", Path.GetFileNameWithoutExtension(project.MainFile) + ".bin"));
        Directory.CreateDirectory(Path.GetDirectoryName(binPath)!);
        byte[] image = segments.SelectMany(segment => segment.Data).ToArray();
        await WriteAsync(binPath, image, "Output");
        if (segments.Count > 1)
        {
            foreach (LoadSegment segment in segments)
            {
                await WriteAsync(Path.ChangeExtension(binPath, $".{segment.LoadAddress:X4}.bin"), segment.Data, "Segment");
            }
        }

        if (project.EmitsCas)
        {
            await WriteAsync(Path.ChangeExtension(binPath, ".cas"), PortableTvcCasWriter.Wrap(image, autoStart: true), "CAS");
        }

        async Task WriteAsync(string path, byte[] data, string label)
        {
            await File.WriteAllBytesAsync(path, data, cancellationToken);
            outputFiles.Add(path);
            report(Info($"{label}: {path}"));
        }
    }

    private static Diagnostic Info(string message) => new(DiagnosticSeverity.Info, message);

    private static Diagnostic Error(string message) => new(DiagnosticSeverity.Error, message);
}
