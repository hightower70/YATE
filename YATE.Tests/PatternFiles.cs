using YATE.AvaloniaExpansion;

namespace YATE.Tests;

/// <summary>A file system in which every file holds the same 512 KB, different in every 16 KB page, and nothing can be written.</summary>
internal sealed class PatternFiles : IExpansionFileSystem
{
    public string ConfigurationDirectory => "";
    public string UserDataDirectory => "";
    public string GetExpansionDataDirectory(string expansionId) => "";
    public string ResolveConfiguredPath(string path) => path;
    public bool FileExists(string path) => true;
    public bool DirectoryExists(string path) => false;
    public IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path) => [];
    public IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path) => [];
    public byte[] ReadAllBytes(string path) =>
        Enumerable.Range(0, 512 * 1024).Select(i => (byte)(i * 7 + i / 0x4000 * 31)).ToArray();
    public void CreateDirectory(string path) => throw new NotSupportedException();
    public void DeleteFile(string path) => throw new NotSupportedException();
    public void DeleteDirectory(string path) => throw new NotSupportedException();
    public void WriteAllBytes(string path, ReadOnlySpan<byte> data) => throw new NotSupportedException();
    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share) => throw new FileNotFoundException();
    public IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => throw new NotSupportedException();
    public IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => throw new NotSupportedException();
}
