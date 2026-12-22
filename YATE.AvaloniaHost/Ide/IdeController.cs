using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using YATE.Automation.Building;
using YATE.AvaloniaHost.ViewModels;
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
    private const string NewBasicFileTemplate = "10 PRINT \"HELLO\"\r\n";

    private AsmProject? _project;

    public IdeController()
    {
        ProjectManagerViewModel = new ProjectManagerPaneViewModel();
        EditorViewModel = new AsmEditorPaneViewModel();
        ErrorsViewModel = new ErrorListPaneViewModel();

        NewProjectCommand = new RelayCommand(_ => _ = NewProjectAsync(basic: false));
        NewBasicProjectCommand = new RelayCommand(_ => _ = NewProjectAsync(basic: true));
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
    public ICommand NewBasicProjectCommand { get; }
    public ICommand OpenProjectCommand { get; }
    public ICommand SaveProjectCommand { get; }
    public ICommand BuildCommand { get; }
    public ICommand NewAssemblySourceCommand { get; }
    public ICommand NewBasicSourceCommand { get; }

    public AsmProject? Project => _project;

    /// <summary>A file of the project was renamed or moved: old and new path.</summary>
    public event Action<string, string>? FileMoved;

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
                FileMoved?.Invoke(oldAbsolute, newAbsolute);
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

    /// <param name="basic">A compiled TVC BASIC project (main.bas) instead of an assembly project.</param>
    private async Task NewProjectAsync(bool basic)
    {
        IStorageProvider? storage = StorageProvider;
        if (storage is null)
        {
            return;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = basic ? "New TVC BASIC project" : "New assembly project",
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
            string mainFile = basic ? "main.bas" : "main.asm";
            var project = new AsmProject { ProjectFilePath = projectPath, MainFile = mainFile };
            if (basic)
            {
                project.ProjectTypeId = YATE.Ide.Plugin.TvcBasic.TvcBasicProjectType.ProjectTypeId;
            }

            project.AddFile(mainFile);

            string mainPath = project.ResolveAbsolute(mainFile);
            if (!File.Exists(mainPath))
            {
                await File.WriteAllTextAsync(mainPath, basic ? NewBasicFileTemplate : NewFileTemplate, new UTF8Encoding(false));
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
            EditorActivationRequested?.Invoke();
            await ShowFileAsync(file, diagnostic.Line, Math.Max(1, diagnostic.Column));
        }
        catch (Exception ex)
        {
            ErrorsViewModel.Add($"Could not navigate: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    /// <summary>
    /// Opens a file at a line. Changes in the file that was open are saved first, as a build does. A new text without a
    /// file name is not replaced.
    /// </summary>
    public async Task ShowFileAsync(string file, int line, int column = 1)
    {
        file = Path.GetFullPath(file);
        if (EditorViewModel.CurrentFile is not { } open || !string.Equals(Path.GetFullPath(open), file, StringComparison.OrdinalIgnoreCase))
        {
            if (EditorViewModel.IsModified)
            {
                if (EditorViewModel.CurrentFile is null)
                {
                    EditorViewModel.StatusText = $"Save this text to see {Path.GetFileName(file)}:{line}";
                    return;
                }

                await EditorViewModel.SaveCurrentAsync();
            }

            await EditorViewModel.LoadFileAsync(file);
        }

        EditorViewModel.GoToLine(line, column);
    }

    private void RaiseProjectCommandStates()
    {
        (SaveProjectCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (BuildCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (NewAssemblySourceCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void SetStatus(string text) => StatusChanged?.Invoke(text);

    // --- Build pipeline -----------------------------------------------------------------------------

    /// <summary>Saves the open file and builds the project. Returns null if there is no project or no compiler for it.</summary>
    public async Task<BuildResult?> BuildAsync()
    {
        if (_project is null)
        {
            ErrorsViewModel.Add("Open or create an assembly project first.", DiagnosticSeverity.Error);
            ErrorListActivationRequested?.Invoke();
            return null;
        }

        await EditorViewModel.SaveCurrentAsync();
        ErrorsViewModel.Clear();
        ErrorListActivationRequested?.Invoke();
        SetStatus($"{_project.Name} — building…");

        if (!IdePlugins.Instance.TryResolveProjectType(_project.ProjectTypeId, out IProjectType? projectType, out string? resolveError))
        {
            ErrorsViewModel.Add(resolveError!, DiagnosticSeverity.Error);
            SetStatus($"{_project.Name} — build FAILED (compiler plug-in not loaded)");
            return null;
        }

        IYateToolPlugin? plugin = IdePlugins.Instance.FindPluginForProjectType(_project.ProjectTypeId);
        var options = new BuildOptions
        {
            PluginSettings = plugin is null ? new Dictionary<string, string>() : IdePluginSettings.Instance.GetAll(plugin.Id),
            AllowCommands = true,
        };
        BuildResult result = await BuildService.BuildAsync(_project, projectType, options, ErrorsViewModel.Add);
        SetStatus(result.Summary);

        return result;
    }
}
