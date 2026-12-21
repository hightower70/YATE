using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace YATE.AvaloniaHost.Ide.Project;

/// <summary>
/// An IDE project: which toolchain/target builds it, its source files and include dirs, and toolchain
/// settings. Persisted as a small XML <c>.yateproj</c> file; all paths are stored relative to it.
/// </summary>
public sealed class AsmProject
{
    public const string FileExtension = ".yateproj";

    public string ProjectFilePath { get; set; } = string.Empty;
    public string ProjectTypeId { get; set; } = "sjasmplus-tvc";
    public string TargetId { get; set; } = "tvc-cpu";
    public string MainFile { get; set; } = "main.asm";

    /// <summary>"main" = assemble <see cref="MainFile"/> (which pulls in the rest via includes);
    /// "filelist" = assemble <see cref="Files"/> in order (the IDE generates the master unit).</summary>
    public string Mode { get; set; } = "main";

    /// <summary>"bin" or "cas" — whether the build also emits an OS-loadable .cas.</summary>
    public string OutputFormat { get; set; } = "bin";

    public List<string> Files { get; } = new();

    /// <summary>Explicit project folders (relative paths). Kept so a folder shows in the tree even when it
    /// holds no files yet; the tree also derives folders from the parent directories of <see cref="Files"/>.</summary>
    public List<string> Folders { get; } = new();

    public List<string> IncludeDirectories { get; } = new();

    /// <summary>Shell commands run (in the project directory) before / after the assembler.</summary>
    public List<string> PreBuild { get; } = new();
    public List<string> PostBuild { get; } = new();

    public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsFileListMode => string.Equals(Mode, "filelist", StringComparison.OrdinalIgnoreCase);
    public bool EmitsCas => string.Equals(OutputFormat, "cas", StringComparison.OrdinalIgnoreCase);

    public string Directory => Path.GetDirectoryName(ProjectFilePath) ?? string.Empty;

    public string Name => Path.GetFileNameWithoutExtension(ProjectFilePath);

    /// <summary>Resolves a project-relative path to an absolute one.</summary>
    public string ResolveAbsolute(string relative) => Path.GetFullPath(Path.Combine(Directory, relative));

    /// <summary>Stores paths with the platform separator and no leading/trailing separators.</summary>
    public static string Normalize(string path) =>
        path.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)
            .Trim(Path.DirectorySeparatorChar);

    private static bool PathEquals(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string folder)
    {
        string prefix = Normalize(folder) + Path.DirectorySeparatorChar;
        return Normalize(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adds a folder (relative path) to the project if not already present.</summary>
    public void AddFolder(string relative)
    {
        relative = Normalize(relative);
        if (relative.Length > 0 && !Folders.Any(f => PathEquals(f, relative)))
        {
            Folders.Add(relative);
        }
    }

    /// <summary>Adds a source file (relative path) to the project if not already present.</summary>
    public void AddFile(string relative)
    {
        relative = Normalize(relative);
        if (relative.Length > 0 && !Files.Any(f => PathEquals(f, relative)))
        {
            Files.Add(relative);
        }
    }

    /// <summary>Removes a file reference from the project (does not touch the disk).</summary>
    public void RemoveFile(string relative) => Files.RemoveAll(f => PathEquals(f, relative));

    /// <summary>Removes a folder and every file/subfolder under it from the project (does not touch the disk).</summary>
    public void RemoveFolder(string relative)
    {
        relative = Normalize(relative);
        Folders.RemoveAll(f => PathEquals(f, relative) || IsUnder(f, relative));
        Files.RemoveAll(f => IsUnder(f, relative));
    }

    /// <summary>
    /// Rewrites every project path affected by renaming/moving <paramref name="oldRelative"/> to
    /// <paramref name="newRelative"/> (a file, or a folder and everything beneath it). Also updates
    /// <see cref="MainFile"/> when it points at the moved file.
    /// </summary>
    public void RenamePath(string oldRelative, string newRelative, bool isFolder)
    {
        oldRelative = Normalize(oldRelative);
        newRelative = Normalize(newRelative);

        string Rewrite(string p)
        {
            p = Normalize(p);
            if (PathEquals(p, oldRelative))
            {
                return newRelative;
            }

            if (isFolder && IsUnder(p, oldRelative))
            {
                return newRelative + p.Substring(oldRelative.Length);
            }

            return p;
        }

        for (int i = 0; i < Files.Count; i++)
        {
            Files[i] = Rewrite(Files[i]);
        }

        for (int i = 0; i < Folders.Count; i++)
        {
            Folders[i] = Rewrite(Folders[i]);
        }

        if (PathEquals(MainFile, oldRelative))
        {
            MainFile = newRelative;
        }
    }

    public static AsmProject Load(string path)
    {
        XDocument document = XDocument.Load(path);
        XElement root = document.Root ?? throw new InvalidDataException("Empty project file.");

        var project = new AsmProject
        {
            ProjectFilePath = path,
            ProjectTypeId = (string?)root.Attribute("type") ?? "sjasmplus-tvc",
            TargetId = (string?)root.Attribute("target") ?? "tvc-cpu",
            MainFile = (string?)root.Attribute("main") ?? "main.asm",
            Mode = (string?)root.Attribute("mode") ?? "main",
            OutputFormat = (string?)root.Attribute("output") ?? "bin",
        };

        foreach (XElement command in root.Element("PreBuild")?.Elements("Command") ?? Enumerable.Empty<XElement>())
        {
            if (!string.IsNullOrWhiteSpace(command.Value))
            {
                project.PreBuild.Add(command.Value.Trim());
            }
        }

        foreach (XElement command in root.Element("PostBuild")?.Elements("Command") ?? Enumerable.Empty<XElement>())
        {
            if (!string.IsNullOrWhiteSpace(command.Value))
            {
                project.PostBuild.Add(command.Value.Trim());
            }
        }

        foreach (XElement folder in root.Element("Folders")?.Elements("Folder") ?? Enumerable.Empty<XElement>())
        {
            if (!string.IsNullOrWhiteSpace(folder.Value))
            {
                project.Folders.Add(Normalize(folder.Value));
            }
        }

        foreach (XElement file in root.Element("Files")?.Elements("File") ?? Enumerable.Empty<XElement>())
        {
            if (!string.IsNullOrWhiteSpace(file.Value))
            {
                project.Files.Add(Normalize(file.Value));
            }
        }

        foreach (XElement dir in root.Element("IncludeDirs")?.Elements("Dir") ?? Enumerable.Empty<XElement>())
        {
            if (!string.IsNullOrWhiteSpace(dir.Value))
            {
                project.IncludeDirectories.Add(dir.Value.Trim());
            }
        }

        foreach (XElement setting in root.Element("Settings")?.Elements("Setting") ?? Enumerable.Empty<XElement>())
        {
            if ((string?)setting.Attribute("key") is { Length: > 0 } key)
            {
                project.Settings[key] = (string?)setting.Attribute("value") ?? string.Empty;
            }
        }

        return project;
    }

    public void Save()
    {
        var document = new XDocument(
            new XElement("Project",
                new XAttribute("type", ProjectTypeId),
                new XAttribute("target", TargetId),
                new XAttribute("main", MainFile),
                new XAttribute("mode", Mode),
                new XAttribute("output", OutputFormat),
                new XElement("Folders", Folders.Select(f => new XElement("Folder", f))),
                new XElement("Files", Files.Select(f => new XElement("File", f))),
                new XElement("IncludeDirs", IncludeDirectories.Select(d => new XElement("Dir", d))),
                new XElement("PreBuild", PreBuild.Select(c => new XElement("Command", c))),
                new XElement("PostBuild", PostBuild.Select(c => new XElement("Command", c))),
                new XElement("Settings", Settings.Select(kv =>
                    new XElement("Setting", new XAttribute("key", kv.Key), new XAttribute("value", kv.Value))))));

        document.Save(ProjectFilePath);
    }
}
