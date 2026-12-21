using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using YATE.AvaloniaHost.Ide;
using YATE.Automation.Building;
using YATE.AvaloniaHost.Ide.Project;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.ViewModels;

/// <summary>
/// UI operations the project-manager view provides to its view model (file/folder pickers, name prompts
/// and confirmations). Kept as a delegate so the view model owns the logic while the view — which has the
/// visual-tree/TopLevel access dialogs need — supplies the presentation. Re-wired whenever the docking
/// system recreates the view.
/// </summary>
public interface IProjectManagerUi
{
    Task<string?> PromptAsync(string title, string prompt, string initialValue);
    Task<IReadOnlyList<string>> PickExistingFilesAsync(string startFolder);
    Task<bool> ConfirmAsync(string title, string message, string confirmText);
}

/// <summary>
/// View model for the project-manager pane: owns the file-system-backed project tree and all
/// add/rename/remove/delete operations as reusable <see cref="ICommand"/>s. State lives here so the pane
/// stays dockable/floatable anywhere (the view can be recreated freely). Raises events for the host to keep
/// the editor in sync.
/// </summary>
public sealed class ProjectManagerPaneViewModel : ViewModelBase
{
    private const string NewFileTemplate = "; New TVC assembly source\r\n\r\n";

    private AsmProject? _project;
    private ProjectNode? _rootNode;
    private ProjectNode? _selectedNode;

    public ProjectManagerPaneViewModel()
    {
        AddFolderCommand = new RelayCommand(_ => _ = AddFolderAsync(), _ => _project is not null);
        NewAssemblyFileCommand = new RelayCommand(_ => _ = NewAssemblyFileAsync(), _ => _project is not null);
        AddExistingFileCommand = new RelayCommand(_ => _ = AddExistingFileAsync(), _ => _project is not null);
        RenameCommand = new RelayCommand(_ => _ = RenameAsync(), _ => CanActOnSelection());
        RemoveFromProjectCommand = new RelayCommand(_ => RemoveFromProject(), _ => CanActOnSelection());
        DeleteFromDiskCommand = new RelayCommand(_ => _ = DeleteFromDiskAsync(), _ => CanActOnSelection());
    }

    public ObservableCollection<ProjectNode> Roots { get; } = new();

    public string Header => _project?.Name ?? "(no project)";

    /// <summary>Bound two-way to the tree selection.</summary>
    public ProjectNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value))
            {
                RaiseCommandStates();
            }
        }
    }

    /// <summary>Supplied by the view; used by the commands for pickers/prompts/confirmations.</summary>
    public IProjectManagerUi? Ui { get; set; }

    public AsmProject? Project => _project;

    public ICommand AddFolderCommand { get; }
    public ICommand NewAssemblyFileCommand { get; }
    public ICommand AddExistingFileCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand RemoveFromProjectCommand { get; }
    public ICommand DeleteFromDiskCommand { get; }

    public event Action<string>? FileOpenRequested;
    public event Action<IReadOnlyList<(string OldAbsolute, string NewAbsolute)>>? PathsMoved;
    public event Action<IReadOnlyList<string>>? PathsDeleted;
    public event Action? ProjectMutated;
    public event Action<string, DiagnosticSeverity>? MessageReported;

    public void SetProject(AsmProject? project)
    {
        _project = project;
        RefreshTree();
        OnPropertyChanged(nameof(Header));
        RaiseCommandStates();
    }

    public void RefreshTree()
    {
        Roots.Clear();
        _rootNode = null;

        if (_project is null)
        {
            OnPropertyChanged(nameof(Header));
            return;
        }

        _rootNode = ProjectNode.Build(_project);
        Roots.Add(_rootNode);
        OnPropertyChanged(nameof(Header));
    }

    /// <summary>Opens the selected file (double-click / Enter).</summary>
    public void ActivateSelected()
    {
        if (SelectedNode is { IsFile: true, AbsolutePath: { } path } && File.Exists(path))
        {
            FileOpenRequested?.Invoke(path);
        }
    }

    private bool CanActOnSelection() => _project is not null && SelectedNode is { IsRoot: false };

    /// <summary>The folder new items are created under: the selection's folder, else the project root.</summary>
    private ProjectNode TargetFolder() => (SelectedNode?.ContainingFolder ?? _rootNode)!;

    private void RaiseCommandStates()
    {
        foreach (ICommand command in new[]
                 {
                     AddFolderCommand, NewAssemblyFileCommand, AddExistingFileCommand,
                     RenameCommand, RemoveFromProjectCommand, DeleteFromDiskCommand,
                 })
        {
            (command as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private async Task AddFolderAsync()
    {
        if (_project is null || Ui is null)
        {
            return;
        }

        ProjectNode target = TargetFolder();
        string? name = await Ui.PromptAsync("Add Folder", "Folder name (created if it does not exist):", "new-folder");
        if (name is null)
        {
            return;
        }

        string relative = AsmProject.Normalize(Path.Combine(target.RelativePath, name));
        string absolute = _project.ResolveAbsolute(relative);
        try
        {
            Directory.CreateDirectory(absolute);
            _project.AddFolder(relative);
            _project.Save();
            RefreshTree();
            ProjectMutated?.Invoke();
        }
        catch (Exception ex)
        {
            Report($"Could not add folder: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private async Task NewAssemblyFileAsync()
    {
        if (_project is null || Ui is null)
        {
            return;
        }

        ProjectNode target = TargetFolder();
        string? name = await Ui.PromptAsync("New Assembly File", "File name:", "new.asm");
        if (name is null)
        {
            return;
        }

        if (!Path.HasExtension(name))
        {
            name += ".asm";
        }

        string relative = AsmProject.Normalize(Path.Combine(target.RelativePath, name));
        string absolute = _project.ResolveAbsolute(relative);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
            if (!File.Exists(absolute))
            {
                await File.WriteAllTextAsync(absolute, NewFileTemplate, new UTF8Encoding(false));
            }

            _project.AddFile(relative);
            _project.Save();
            RefreshTree();
            ProjectMutated?.Invoke();
            FileOpenRequested?.Invoke(absolute);
        }
        catch (Exception ex)
        {
            Report($"Could not create file: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private async Task AddExistingFileAsync()
    {
        if (_project is null || Ui is null)
        {
            return;
        }

        ProjectNode target = TargetFolder();
        IReadOnlyList<string> files = await Ui.PickExistingFilesAsync(_project.ResolveAbsolute(target.RelativePath));

        bool changed = false;
        string? lastOpened = null;
        foreach (string source in files)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                continue;
            }

            try
            {
                string targetAbsolute = _project.ResolveAbsolute(target.RelativePath);
                string destination = source;

                // If the file lives outside the target folder, copy it in (VS-style "add existing").
                if (!string.Equals(Path.GetDirectoryName(source), targetAbsolute, StringComparison.OrdinalIgnoreCase))
                {
                    destination = Path.Combine(targetAbsolute, Path.GetFileName(source));
                    if (File.Exists(destination))
                    {
                        Report($"A file named '{Path.GetFileName(source)}' already exists in that folder — skipped.",
                            DiagnosticSeverity.Warning);
                        continue;
                    }

                    Directory.CreateDirectory(targetAbsolute);
                    File.Copy(source, destination);
                }

                string relative = Path.GetRelativePath(_project.Directory, destination);
                _project.AddFile(relative);
                changed = true;
                lastOpened = destination;
            }
            catch (Exception ex)
            {
                Report($"Could not add '{Path.GetFileName(source)}': {ex.Message}", DiagnosticSeverity.Error);
            }
        }

        if (changed)
        {
            _project.Save();
            RefreshTree();
            ProjectMutated?.Invoke();
            if (lastOpened is not null)
            {
                FileOpenRequested?.Invoke(lastOpened);
            }
        }
    }

    private async Task RenameAsync()
    {
        if (_project is null || Ui is null || SelectedNode is not { IsRoot: false } node)
        {
            return;
        }

        string? name = await Ui.PromptAsync(node.IsFolder ? "Rename Folder" : "Rename File", "New name:", node.Name);
        if (name is null || string.Equals(name, node.Name, StringComparison.Ordinal))
        {
            return;
        }

        string parentRelative = node.Parent?.RelativePath ?? string.Empty;
        string oldRelative = node.RelativePath;
        string newRelative = AsmProject.Normalize(Path.Combine(parentRelative, name));
        string oldAbsolute = node.AbsolutePath;
        string newAbsolute = _project.ResolveAbsolute(newRelative);

        try
        {
            if (File.Exists(newAbsolute) || Directory.Exists(newAbsolute))
            {
                Report($"'{name}' already exists.", DiagnosticSeverity.Error);
                return;
            }

            List<(string OldAbsolute, string NewAbsolute)> moved = new();
            if (node.IsFolder)
            {
                foreach (string file in _project.Files.Where(f =>
                             AsmProject.Normalize(f).StartsWith(oldRelative + Path.DirectorySeparatorChar,
                                 StringComparison.OrdinalIgnoreCase)))
                {
                    string rel = AsmProject.Normalize(file);
                    string newRel = newRelative + rel.Substring(oldRelative.Length);
                    moved.Add((_project.ResolveAbsolute(rel), _project.ResolveAbsolute(newRel)));
                }

                Directory.Move(oldAbsolute, newAbsolute);
            }
            else
            {
                File.Move(oldAbsolute, newAbsolute);
                moved.Add((oldAbsolute, newAbsolute));
            }

            _project.RenamePath(oldRelative, newRelative, node.IsFolder);
            _project.Save();
            RefreshTree();
            PathsMoved?.Invoke(moved);
            ProjectMutated?.Invoke();
        }
        catch (Exception ex)
        {
            Report($"Rename failed: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private void RemoveFromProject()
    {
        if (_project is null || SelectedNode is not { IsRoot: false } node)
        {
            return;
        }

        if (node.IsFolder)
        {
            _project.RemoveFolder(node.RelativePath);
        }
        else
        {
            _project.RemoveFile(node.RelativePath);
        }

        _project.Save();
        RefreshTree();
        ProjectMutated?.Invoke();
    }

    private async Task DeleteFromDiskAsync()
    {
        if (_project is null || Ui is null || SelectedNode is not { IsRoot: false } node)
        {
            return;
        }

        bool ok = await Ui.ConfirmAsync("Delete", $"Delete '{node.Name}' from disk? This cannot be undone.", "Delete");
        if (!ok)
        {
            return;
        }

        try
        {
            List<string> deleted = new();
            if (node.IsFolder)
            {
                deleted.AddRange(_project.Files
                    .Where(f => AsmProject.Normalize(f).StartsWith(node.RelativePath + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    .Select(_project.ResolveAbsolute));

                if (Directory.Exists(node.AbsolutePath))
                {
                    Directory.Delete(node.AbsolutePath, recursive: true);
                }

                _project.RemoveFolder(node.RelativePath);
            }
            else
            {
                if (File.Exists(node.AbsolutePath))
                {
                    File.Delete(node.AbsolutePath);
                }

                deleted.Add(node.AbsolutePath);
                _project.RemoveFile(node.RelativePath);
            }

            _project.Save();
            RefreshTree();
            PathsDeleted?.Invoke(deleted);
            ProjectMutated?.Invoke();
        }
        catch (Exception ex)
        {
            Report($"Delete failed: {ex.Message}", DiagnosticSeverity.Error);
        }
    }

    private void Report(string message, DiagnosticSeverity severity) => MessageReported?.Invoke(message, severity);
}
