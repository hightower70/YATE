using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using YATE.AvaloniaHost.Ide.Project;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation.Files;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Ide;

/// <summary>
/// The IDE's coordinator, independent of how its panes are hosted. It owns the three IDE panes (project
/// manager, editor, error list), the open <see cref="AsmProject"/> and the build pipeline, and exposes the
/// File/Project actions as <see cref="ICommand"/>s. Whether the panes live in their own window or are docked
/// into the main YATE window, this is the single source of truth for IDE behaviour.
/// </summary>
public sealed class IdeController
{
    private const string NewFileTemplate = "; New TVC assembly program\r\n\r\n    org $1a00\r\n\r\nstart:\r\n    ret\r\n";

    private AsmProject? _project;
    private IReadOnlyList<LoadSegment> _lastBuild = Array.Empty<LoadSegment>();

    public IdeController()
    {
        ProjectManagerViewModel = new ProjectManagerPaneViewModel();
        EditorViewModel = new AsmEditorPaneViewModel();
        ErrorsViewModel = new ErrorListPaneViewModel();

        NewProjectCommand = new RelayCommand(_ => _ = NewProjectAsync());
        OpenProjectCommand = new RelayCommand(_ => _ = OpenProjectAsync());
        SaveProjectCommand = new RelayCommand(_ => SaveProject(), _ => _project is not null);
        BuildCommand = new RelayCommand(_ => _ = BuildAsync(), _ => _project is not null);
        NewAssemblySourceCommand = new RelayCommand(_ => ProjectManagerViewModel.NewAssemblyFileCommand.Execute(null), _ => _project is not null);
        NewBasicSourceCommand = new RelayCommand(_ => _ = NewBasicSourceAsync());

        WireProjectManager();
        ErrorsViewModel.DiagnosticActivated += diagnostic => _ = NavigateToAsync(diagnostic);
    }

    /// <summary>The three IDE pane view models (wrap these in DockPaneContent wherever docking requires).</summary>
    public ProjectManagerPaneViewModel ProjectManagerViewModel { get; }
    public AsmEditorPaneViewModel EditorViewModel { get; }
    public ErrorListPaneViewModel ErrorsViewModel { get; }

    /// <summary>Set by the host so pickers can resolve a StorageProvider/owner window.</summary>
    public Func<TopLevel?>? TopLevelProvider { get; set; }

    public ICommand NewProjectCommand { get; }
    public ICommand OpenProjectCommand { get; }
    public ICommand SaveProjectCommand { get; }
    public ICommand BuildCommand { get; }
    public ICommand NewAssemblySourceCommand { get; }
    public ICommand NewBasicSourceCommand { get; }

    public AsmProject? Project => _project;

    /// <summary>Raised when the open project or build status changes (host can update a title/status line).</summary>
    public event Action<string>? StatusChanged;

    /// <summary>Requests that the host bring the editor pane to the front (e.g. after opening a file).</summary>
    public event Action? EditorActivationRequested;

    /// <summary>Requests that the host bring the error list to the front (e.g. after a build).</summary>
    public event Action? ErrorListActivationRequested;

    private IStorageProvider? StorageProvider => TopLevelProvider?.Invoke()?.StorageProvider;

    private void WireProjectManager()
    {
        ProjectManagerViewModel.FileOpenRequested += path => _ = OpenFileAsync(path);
        ProjectManagerViewModel.MessageReported += (message, severity) => ErrorsViewModel.Add(message, severity);
        ProjectManagerViewModel.ProjectMutated += () => SetStatus(_project?.Name ?? "(no project)");
        ProjectManagerViewModel.PathsMoved += moved =>
        {
            foreach ((string oldAbsolute, string newAbsolute) in moved)
            {
                EditorViewModel.NotifyFileMoved(oldAbsolute, newAbsolute);
            }
        };
        ProjectManagerViewModel.PathsDeleted += deleted =>
        {
            foreach (string path in deleted)
            {
                EditorViewModel.CloseIfOpen(path);
            }
        };
    }

    // --- File / Project commands --------------------------------------------------------------------

    private async Task NewProjectAsync()
    {
        IStorageProvider? storage = StorageProvider;
        if (storage is null)
        {
            return;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "New assembly project",
            DefaultExtension = AsmProject.FileExtension.TrimStart('.'),
            SuggestedFileName = "project" + AsmProject.FileExtension,
            FileTypeChoices = [new FilePickerFileType("YATE project") { Patterns = ["*" + AsmProject.FileExtension] }],
        });

        string? projectPath = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return;
        }

        try
        {
            var project = new AsmProject { ProjectFilePath = projectPath, MainFile = "main.asm" };
            project.AddFile("main.asm");

            string mainPath = project.ResolveAbsolute("main.asm");
            if (!File.Exists(mainPath))
            {
                await File.WriteAllTextAsync(mainPath, NewFileTemplate, new UTF8Encoding(false));
            }

            project.Save();
            OpenProject(project);
            await OpenFileAsync(mainPath);
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not create project: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private async Task OpenProjectAsync()
    {
        IStorageProvider? storage = StorageProvider;
        if (storage is null)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open assembly project",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("YATE project") { Patterns = ["*" + AsmProject.FileExtension] }],
        });

        string? projectPath = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return;
        }

        try
        {
            OpenProject(AsmProject.Load(projectPath));
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not open project: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    /// <summary>Opens a project supplied by the host (e.g. from a recent-files entry).</summary>
    public void OpenProjectFile(string projectPath)
    {
        try
        {
            OpenProject(AsmProject.Load(projectPath));
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not open project: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private void SaveProject()
    {
        try
        {
            _project?.Save();
            SetStatus($"{_project?.Name} — saved");
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not save project: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private async Task NewBasicSourceAsync()
    {
        IStorageProvider? storage = StorageProvider;
        if (storage is null)
        {
            return;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "New BASIC source",
            DefaultExtension = "bas",
            SuggestedFileName = "program.bas",
            SuggestedStartLocation = _project is not null
                ? await storage.TryGetFolderFromPathAsync(_project.Directory)
                : null,
            FileTypeChoices = [new FilePickerFileType("BASIC source") { Patterns = ["*.bas"] }],
        });

        string? path = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                await File.WriteAllTextAsync(path, string.Empty, new UTF8Encoding(false));
            }

            await OpenFileAsync(path);
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not create BASIC source: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private void OpenProject(AsmProject project)
    {
        _project = project;
        _lastBuild = Array.Empty<LoadSegment>();
        ProjectManagerViewModel.SetProject(project);
        ErrorsViewModel.Clear();
        SetStatus(project.Name);
        RaiseProjectCommandStates();
    }

    private async Task OpenFileAsync(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                await EditorViewModel.LoadFileAsync(path);
                EditorActivationRequested?.Invoke();
            }
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not open file: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private async Task NavigateToAsync(Diagnostic diagnostic)
    {
        if (diagnostic.File is not { Length: > 0 } file || !File.Exists(file))
        {
            return;
        }

        try
        {
            if (!string.Equals(EditorViewModel.CurrentFile, file, StringComparison.OrdinalIgnoreCase))
            {
                await EditorViewModel.LoadFileAsync(file);
            }

            EditorActivationRequested?.Invoke();
            EditorViewModel.GoToLine(diagnostic.Line, Math.Max(1, diagnostic.Column));
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not navigate: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private void RaiseProjectCommandStates()
    {
        (SaveProjectCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (BuildCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (NewAssemblySourceCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void SetStatus(string text) => StatusChanged?.Invoke(text);

    // --- Build pipeline -----------------------------------------------------------------------------

    private async Task BuildAsync()
    {
        if (_project is null)
        {
            return;
        }

        await EditorViewModel.SaveCurrentAsync();
        ErrorsViewModel.Clear();
        ErrorListActivationRequested?.Invoke();
        SetStatus($"{_project.Name} — building…");

        if (!IdePlugins.Instance.TryResolveProjectType(_project.ProjectTypeId, out IProjectType? projectType, out string? resolveError))
        {
            ErrorsViewModel.Add(resolveError!, DiagnosticSeverity.Error);
            SetStatus($"{_project.Name} — build FAILED (compiler plug-in not loaded)");
            return;
        }

        // 1. Pre-build commands (e.g. a sprite/asset generator).
        if (!await RunCommandsAsync(_project.PreBuild, "pre-build"))
        {
            SetStatus($"{_project.Name} — pre-build FAILED");
            return;
        }

        // 2. Assemble. In file-list mode the IDE generates the master unit from the ordered Files.
        BuildTarget target = projectType.Targets.FirstOrDefault(t =>
                                 string.Equals(t.Id, _project.TargetId, StringComparison.OrdinalIgnoreCase))
                             ?? projectType.Targets.FirstOrDefault()
                             ?? new BuildTarget(_project.TargetId, _project.TargetId);

        IYateToolPlugin? plugin = IdePlugins.Instance.FindPluginForProjectType(_project.ProjectTypeId);
        var settings = new Dictionary<string, string>(
            plugin is null ? new Dictionary<string, string>() : IdePluginSettings.Instance.GetAll(plugin.Id),
            StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> setting in _project.Settings)
        {
            settings[setting.Key] = setting.Value;
        }

        string mainFile = _project.IsFileListMode ? GenerateFileListMaster() : _project.ResolveAbsolute(_project.MainFile);

        var request = new CompileRequest
        {
            ProjectDirectory = _project.Directory,
            MainFile = mainFile,
            Target = target,
            IncludeDirectories = _project.IncludeDirectories.Select(_project.ResolveAbsolute).ToList(),
            Settings = settings,
        };

        CompileResult result;
        try
        {
            result = await projectType.Toolchain.CompileAsync(request);
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Build failed: {ex.Message}", DiagnosticSeverity.Error);
            SetStatus($"{_project.Name} — build FAILED");
            return;
        }

        foreach (Diagnostic diagnostic in result.Diagnostics)
        {
            ErrorsViewModel.Add(diagnostic);
        }

        if (!result.Success)
        {
            SetStatus($"{_project.Name} — build FAILED");
            return;
        }

        // 3. Write outputs (bin + optional CAS).
        _lastBuild = result.Segments;
        try
        {
            string binPath = await WriteBinAsync(result.Segments);
            ErrorsViewModel.Add($"Output: {binPath}");

            if (_project.EmitsCas)
            {
                string casPath = await WriteCasAsync(result.Segments, binPath);
                ErrorsViewModel.Add($"CAS: {casPath}");
            }
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Writing output failed: {ex.Message}", DiagnosticSeverity.Error);
            SetStatus($"{_project.Name} — build FAILED");
            return;
        }

        // 4. Post-build commands.
        if (!await RunCommandsAsync(_project.PostBuild, "post-build"))
        {
            SetStatus($"{_project.Name} — post-build FAILED");
            return;
        }

        int bytes = result.Segments.Sum(s => s.Data.Length);
        int load = result.Segments.FirstOrDefault()?.LoadAddress ?? 0;
        SetStatus($"{_project.Name} — build OK ({bytes} bytes @ ${load:X4})");
    }

    /// <summary>Runs each shell command in the project directory, echoing output to the error list.</summary>
    private async Task<bool> RunCommandsAsync(IReadOnlyList<string> commands, string phase)
    {
        foreach (string command in commands)
        {
            ErrorsViewModel.Add($"[{phase}] {command}");
            (int exitCode, string output) = await RunShellAsync(command, _project!.Directory);
            foreach (string line in output.Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    ErrorsViewModel.Add(line.TrimEnd());
                }
            }

            if (exitCode != 0)
            {
                ErrorsViewModel.Add($"[{phase}] command failed (exit {exitCode}): {command}", DiagnosticSeverity.Error);
                return false;
            }
        }

        return true;
    }

    private static async Task<(int ExitCode, string Output)> RunShellAsync(string commandLine, string workingDirectory)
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
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout + await stderr);
    }

    /// <summary>
    /// Generates <c>build/_generated_master.asm</c> that <c>include</c>s the project's Files in order
    /// (absolute paths), so the ordered file list is the compilation unit — no includes in the sources.
    /// </summary>
    private string GenerateFileListMaster()
    {
        string buildDir = Path.Combine(_project!.Directory, "build");
        Directory.CreateDirectory(buildDir);
        string masterPath = Path.Combine(buildDir, "_generated_master.asm");

        var builder = new StringBuilder();
        builder.AppendLine("; Auto-generated by the YATE IDE from the project file list. Do not edit.");
        foreach (string file in _project.Files)
        {
            string absolute = _project.ResolveAbsolute(file).Replace('\\', '/');
            builder.AppendLine($"    include \"{absolute}\"");
        }

        File.WriteAllText(masterPath, builder.ToString());
        return masterPath;
    }

    private async Task<string> WriteCasAsync(IReadOnlyList<LoadSegment> segments, string binPath)
    {
        byte[] data = segments.Count == 1
            ? segments[0].Data
            : await File.ReadAllBytesAsync(binPath);

        byte[] cas = PortableTvcCasWriter.Wrap(data, autoStart: true);
        string casPath = Path.ChangeExtension(binPath, ".cas");
        await File.WriteAllBytesAsync(casPath, cas);
        return casPath;
    }

    /// <summary>Writes the build's segments to <c>build/&lt;main&gt;.bin</c>. Returns the absolute path.</summary>
    private async Task<string> WriteBinAsync(IReadOnlyList<LoadSegment> segments)
    {
        string relative = Path.Combine("build", Path.GetFileNameWithoutExtension(_project!.MainFile) + ".bin");
        string outputPath = _project.ResolveAbsolute(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? _project.Directory);

        if (segments.Count <= 1)
        {
            await File.WriteAllBytesAsync(outputPath, segments.FirstOrDefault()?.Data ?? Array.Empty<byte>());
        }
        else
        {
            // Multiple ORG segments: write each next to the main output as <name>.<addr>.bin.
            string stem = Path.Combine(
                Path.GetDirectoryName(outputPath) ?? _project.Directory,
                Path.GetFileNameWithoutExtension(outputPath));
            foreach (LoadSegment segment in segments)
            {
                await File.WriteAllBytesAsync($"{stem}.{segment.LoadAddress:X4}.bin", segment.Data);
            }
        }

        return outputPath;
    }
}
