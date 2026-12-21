using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;

namespace YATE.AvaloniaExpansion;

public interface IAvaloniaTvcExpansionPlugin
{
    string Id { get; }
    string DisplayName { get; }
    string Version { get; }
    AvaloniaTvcExpansionKind Kind { get; }
    IPortableTvcExpansion CreateRuntimeExpansion(IReadOnlyDictionary<string, string> settings, IExpansionHostServices hostServices);
    IEnumerable<AvaloniaSetupPageInfo> GetSetupPages();

    /// <summary>
    /// Optional UI contributions shown by the host under Windows -> Expansions.
    /// </summary>
    IEnumerable<AvaloniaExpansionToolWindowInfo> GetToolWindows(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        return Array.Empty<AvaloniaExpansionToolWindowInfo>();
    }
}

public interface IExpansionHostServices
{
    IExpansionFileSystem FileSystem { get; }
    IHostJoystickInput JoystickInput { get; }
    IReadOnlyList<ExpansionSerialPortInfo> GetAvailableSerialPorts();
    IFloppyDiskImageProvider? CreateReadOnlyDiskImageProvider(ExpansionSharedDiskImageKind kind);
}

/// <summary>
/// Describes a serial port that the host can expose to an expansion configuration page.
/// </summary>
public sealed record ExpansionSerialPortInfo(string PortName, string DisplayName);

public enum ExpansionSharedDiskImageKind
{
    CpmEditor,
    Fat12Editor
}

public interface IExpansionFileSystem
{
    string ConfigurationDirectory { get; }
    string UserDataDirectory { get; }
    string GetExpansionDataDirectory(string expansionId);
    string ResolveConfiguredPath(string path);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path);
    IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path);
    void CreateDirectory(string path);
    void DeleteFile(string path);
    void DeleteDirectory(string path);
    byte[] ReadAllBytes(string path);
    void WriteAllBytes(string path, ReadOnlySpan<byte> data);
    Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share);
    IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed);
    IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed);
}

/// <summary>
/// Describes a single file entry returned by <see cref="IExpansionFileSystem.EnumerateFiles"/>.
/// <paramref name="Name"/> is the file name including its extension.
/// </summary>
public sealed record ExpansionFileEntry(string Name, long Length);

/// <summary>
/// Describes a file or directory entry returned by <see cref="IExpansionFileSystem.EnumerateEntries"/>.
/// <paramref name="Name"/> is the entry name including any extension; <paramref name="FullPath"/> is
/// the resolved absolute path. <paramref name="Length"/> is 0 for directories.
/// </summary>
public sealed record ExpansionFileSystemEntry(string Name, string FullPath, bool IsDirectory, long Length);

public interface IExpansionFileWatcher : IDisposable
{
    bool IsActive { get; }
}

public sealed record ExpansionFileChangedEvent(string FullPath);

public enum AvaloniaTvcExpansionKind
{
    Unknown,
    Card,
    Cartridge,
    Hardware
}
