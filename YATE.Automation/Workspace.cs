namespace YATE.Automation;

/// <summary>The folders whose files the tools may use.</summary>
public sealed class Workspace
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string[] _folders;

    /// <param name="folders">Must exist. Relative paths are relative to the first one.</param>
    public Workspace(IEnumerable<string> folders)
    {
        _folders = folders.Select(folder => ResolveLinks(Path.GetFullPath(folder))).ToArray();
        if (_folders.Length == 0 || _folders.FirstOrDefault(folder => !Directory.Exists(folder)) is { } missing && missing.Length > 0)
        {
            throw new DirectoryNotFoundException($"The allowed folders must exist: {string.Join(", ", _folders)}");
        }
    }

    public IReadOnlyList<string> Folders => _folders;

    /// <summary>The absolute path of a file that exists or can be created in an allowed folder.</summary>
    /// <exception cref="UnauthorizedAccessException">It is somewhere else, also if only a link leads there.</exception>
    public string Resolve(string path)
    {
        string absolute = Path.GetFullPath(path, _folders[0]);
        string real = ResolveLinks(absolute);
        if (!_folders.Any(folder => IsInside(real, folder)))
        {
            throw new UnauthorizedAccessException(
                $"'{path}' is outside the folders this server may use: {string.Join(", ", _folders)}. The user can allow more with --folder.");
        }

        return absolute;
    }

    private static bool IsInside(string path, string folder) =>
        path.Equals(folder, PathComparison) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, PathComparison);

    /// <summary>Follows links in every part of the path that exists.</summary>
    private static string ResolveLinks(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return path;
        }

        string real = Path.Combine(ResolveLinks(parent), Path.GetFileName(path));
        FileSystemInfo info = Directory.Exists(real) ? new DirectoryInfo(real) : new FileInfo(real);

        return info.Exists && info.ResolveLinkTarget(returnFinalTarget: true) is { } target ? target.FullName : real;
    }
}
