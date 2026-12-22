namespace YATE.Automation.Building;

public static class ProjectFiles
{
    /// <summary>
    /// Loads a <c>.yateproj</c> project, or makes one in memory for a single source file. The output goes to the folder
    /// <c>build</c> beside the file in both cases.
    /// </summary>
    /// <param name="projectTypes">
    /// For a single file, the project type is the first whose main file has the file's extension, such as <c>.bas</c>
    /// for the BASIC compiler; else the assembler's.
    /// </param>
    /// <exception cref="FileNotFoundException" />
    public static AsmProject Open(string path, IEnumerable<YATE.Ide.Contracts.IProjectType>? projectTypes = null)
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
                ProjectTypeId = projectTypes?.FirstOrDefault(type => Path.GetExtension(type.DefaultMainFileName)
                    .Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))?.Id ?? "sjasmplus-tvc",
            };
    }
}
