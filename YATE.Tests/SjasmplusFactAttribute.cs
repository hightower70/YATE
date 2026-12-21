using Xunit;

namespace YATE.Tests;

/// <summary>
/// A test that needs the real assembler. It is skipped unless the environment variable YATE_SJASMPLUS has its path or
/// it is on the PATH.
/// </summary>
internal sealed class SjasmplusFactAttribute : FactAttribute
{
    public static readonly string? Executable = Find();

    public SjasmplusFactAttribute()
    {
        if (Executable is null)
        {
            Skip = "sjasmplus was not found. Set YATE_SJASMPLUS to its path.";
        }
    }

    private static string? Find()
    {
        if (Environment.GetEnvironmentVariable("YATE_SJASMPLUS") is { Length: > 0 } path)
        {
            return path; // also if it is wrong, so that the mistake is seen
        }

        string name = OperatingSystem.IsWindows() ? "sjasmplus.exe" : "sjasmplus";

        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }
}

/// <summary>A folder for the files of one test.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("yate-tests-").FullName;

    public string Write(string name, string text)
    {
        string path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);

        return path;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
