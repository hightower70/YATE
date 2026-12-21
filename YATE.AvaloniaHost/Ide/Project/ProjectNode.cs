using YATE.Automation.Building;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace YATE.AvaloniaHost.Ide.Project;

/// <summary>
/// A node in the project tree: the project root, a folder, or a source file. The tree mirrors the file
/// system (folders are real directories) rather than VS-style virtual folders. Built from an
/// <see cref="AsmProject"/> via <see cref="Build"/>.
/// </summary>
public sealed class ProjectNode
{
    private ProjectNode(string name, string relativePath, string absolutePath, bool isFolder, bool isRoot, ProjectNode? parent)
    {
        Name = name;
        RelativePath = relativePath;
        AbsolutePath = absolutePath;
        IsFolder = isFolder;
        IsRoot = isRoot;
        Parent = parent;
    }

    /// <summary>Display text — just the file or folder name, not the full relative path.</summary>
    public string Name { get; set; }

    /// <summary>Path relative to the project directory (platform separators). Empty for the root.</summary>
    public string RelativePath { get; }

    public string AbsolutePath { get; }

    public bool IsFolder { get; }

    public bool IsRoot { get; }

    public bool IsFile => !IsFolder;

    public ProjectNode? Parent { get; }

    public ObservableCollection<ProjectNode> Children { get; } = new();

    /// <summary>The folder this node represents, or (for a file) the folder that contains it.</summary>
    public ProjectNode ContainingFolder => IsFolder ? this : Parent ?? this;

    /// <summary>Builds the tree (single root) from a project's folders and files.</summary>
    public static ProjectNode Build(AsmProject project)
    {
        var root = new ProjectNode(project.Name, string.Empty, project.Directory, isFolder: true, isRoot: true, parent: null);
        var folders = new Dictionary<string, ProjectNode>(StringComparer.OrdinalIgnoreCase) { [string.Empty] = root };

        // Every explicit folder, plus the parent directory of every file, becomes a folder node.
        IEnumerable<string> allFolders = project.Folders
            .Concat(project.Files.Select(f => Path.GetDirectoryName(f) ?? string.Empty))
            .Where(f => f.Length > 0)
            .Select(AsmProject.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string folder in allFolders)
        {
            EnsureFolder(project, folder, folders);
        }

        foreach (string file in project.Files)
        {
            string relative = AsmProject.Normalize(file);
            string parentPath = AsmProject.Normalize(Path.GetDirectoryName(relative) ?? string.Empty);
            ProjectNode parent = EnsureFolder(project, parentPath, folders);
            parent.Children.Add(new ProjectNode(
                Path.GetFileName(relative), relative, project.ResolveAbsolute(relative),
                isFolder: false, isRoot: false, parent: parent));
        }

        Sort(root);
        return root;
    }

    private static ProjectNode EnsureFolder(AsmProject project, string relative, Dictionary<string, ProjectNode> folders)
    {
        relative = AsmProject.Normalize(relative);
        if (folders.TryGetValue(relative, out ProjectNode? existing))
        {
            return existing;
        }

        string parentPath = AsmProject.Normalize(Path.GetDirectoryName(relative) ?? string.Empty);
        ProjectNode parent = EnsureFolder(project, parentPath, folders);
        var node = new ProjectNode(
            Path.GetFileName(relative), relative, project.ResolveAbsolute(relative),
            isFolder: true, isRoot: false, parent: parent);
        parent.Children.Add(node);
        folders[relative] = node;
        return node;
    }

    /// <summary>Folders first (alphabetical), then files in project order — recursively.</summary>
    private static void Sort(ProjectNode node)
    {
        List<ProjectNode> ordered = node.Children
            .Where(c => c.IsFolder).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(node.Children.Where(c => c.IsFile))
            .ToList();

        node.Children.Clear();
        foreach (ProjectNode child in ordered)
        {
            node.Children.Add(child);
            Sort(child);
        }
    }
}
