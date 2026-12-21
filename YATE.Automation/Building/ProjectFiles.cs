namespace YATE.Automation.Building;

public static class ProjectFiles
{
    /// <summary>
    /// Loads a <c>.yateproj</c> project, or makes one in memory for a single source file. The output goes to the folder
    /// <c>build</c> beside the file in both cases.
    /// </summary>
    /// <exception cref="FileNotFoundException" />
    public static AsmProject Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"There is no file '{path}'.");
        }

        return Path.GetExtension(path).Equals(AsmProject.FileExtension, StringComparison.OrdinalIgnoreCase)
            ? AsmProject.Load(path)
            : new AsmProject
            {
                ProjectFilePath = Path.ChangeExtension(Path.GetFullPath(path), AsmProject.FileExtension),
                MainFile = Path.GetFileName(path),
            };
    }
}
