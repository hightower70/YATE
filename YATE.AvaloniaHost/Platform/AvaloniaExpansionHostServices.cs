using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using YATE.AvaloniaExpansion;
using YATE.AvaloniaHost.Configuration;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.Serial;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

internal sealed class AvaloniaExpansionHostServices : IExpansionHostServices
{
    public AvaloniaExpansionHostServices(IHostJoystickInput joystickInput)
    {
        JoystickInput = joystickInput;
        FileSystem = new AvaloniaExpansionFileSystem(AvaloniaSettingsPathProvider.GetConfigFileName());
    }

    public IExpansionFileSystem FileSystem { get; }
    public IHostJoystickInput JoystickInput { get; }

    public IReadOnlyList<ExpansionSerialPortInfo> GetAvailableSerialPorts()
    {
        return [.. HostSerialPort.GetNames().Select(name => new ExpansionSerialPortInfo(name, name))];
    }

    public Func<byte[]?>? CpmDiskImageAccessor { get; set; }
    public Func<byte[]?>? Fat12DiskImageAccessor { get; set; }

    public IFloppyDiskImageProvider? CreateReadOnlyDiskImageProvider(ExpansionSharedDiskImageKind kind)
    {
        Func<byte[]?>? imageAccessor = kind switch
        {
            ExpansionSharedDiskImageKind.CpmEditor => CpmDiskImageAccessor,
            ExpansionSharedDiskImageKind.Fat12Editor => Fat12DiskImageAccessor,
            _ => null
        };

        return imageAccessor is null
            ? null
            : new LiveReadOnlyFloppyDiskImageProvider(imageAccessor);
    }
}

internal sealed class LiveReadOnlyFloppyDiskImageProvider : IFloppyDiskImageProvider
{
    private readonly Func<byte[]?> _imageAccessor;

    public LiveReadOnlyFloppyDiskImageProvider(Func<byte[]?> imageAccessor)
    {
        _imageAccessor = imageAccessor;
    }

    public int SectorSize => Geometry.SectorLength;

    public int TotalSectorCount
    {
        get
        {
            FloppyDiskGeometry geometry = Geometry;
            return geometry.NumberOfTracks * geometry.NumberOfSides * geometry.SectorPerTrack;
        }
    }

    public FloppyDiskGeometry Geometry
    {
        get
        {
            byte[]? image = _imageAccessor();
            return image is { Length: > 0 }
                ? FloppyDiskGeometryDetector.Detect(image)
                : new FloppyDiskGeometry();
        }
    }

    public bool IsDiskPresent => _imageAccessor() is { Length: > 0 };
    public bool IsReadOnly => true;
    public bool IsDirty => false;

    public void ReadSector(int linearSectorIndex, byte[] buffer)
    {
        byte[]? image = _imageAccessor();
        if (image is null || image.Length == 0)
        {
            Array.Clear(buffer, 0, buffer.Length);
            return;
        }

        FloppyDiskGeometry geometry = FloppyDiskGeometryDetector.Detect(image);
        int offset = linearSectorIndex * geometry.SectorLength;
        if (offset < 0 || offset >= image.Length)
        {
            Array.Clear(buffer, 0, buffer.Length);
            return;
        }

        int length = Math.Min(buffer.Length, image.Length - offset);
        Array.Copy(image, offset, buffer, 0, length);
        if (length < buffer.Length)
        {
            Array.Clear(buffer, length, buffer.Length - length);
        }
    }

    public void WriteSector(int linearSectorIndex, byte[] buffer)
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class AvaloniaExpansionFileSystem : IExpansionFileSystem
{
    private const string ApplicationName = "YATE";

    public AvaloniaExpansionFileSystem(string configurationFileName)
    {
        ConfigurationDirectory = Path.GetDirectoryName(configurationFileName) ?? AppContext.BaseDirectory;
        UserDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ApplicationName);

        Directory.CreateDirectory(ConfigurationDirectory);
        Directory.CreateDirectory(UserDataDirectory);
    }

    public string ConfigurationDirectory { get; }
    public string UserDataDirectory { get; }

    public string GetExpansionDataDirectory(string expansionId)
    {
        string sanitizedId = SanitizePathSegment(expansionId);
        string directory = Path.Combine(UserDataDirectory, "Expansions", sanitizedId);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public string ResolveConfiguredPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string expandedPath = Environment.ExpandEnvironmentVariables(path.Trim());
        return Path.IsPathRooted(expandedPath)
            ? Path.GetFullPath(expandedPath)
            : Path.GetFullPath(Path.Combine(ConfigurationDirectory, expandedPath));
    }

    public bool FileExists(string path)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        return !string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath);
    }

    public bool DirectoryExists(string path)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        return !string.IsNullOrEmpty(resolvedPath) && Directory.Exists(resolvedPath);
    }

    public IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        if (string.IsNullOrEmpty(resolvedPath) || !Directory.Exists(resolvedPath))
        {
            return Array.Empty<ExpansionFileEntry>();
        }

        var entries = new List<ExpansionFileEntry>();
        foreach (FileInfo info in new DirectoryInfo(resolvedPath).GetFiles())
        {
            entries.Add(new ExpansionFileEntry(info.Name, info.Length));
        }

        return entries;
    }

    public IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        if (string.IsNullOrEmpty(resolvedPath) || !Directory.Exists(resolvedPath))
        {
            return Array.Empty<ExpansionFileSystemEntry>();
        }

        var entries = new List<ExpansionFileSystemEntry>();
        foreach (FileSystemInfo info in new DirectoryInfo(resolvedPath).GetFileSystemInfos())
        {
            bool isDirectory = (info.Attributes & FileAttributes.Directory) == FileAttributes.Directory;
            long length = !isDirectory && info is FileInfo fileInfo ? fileInfo.Length : 0;
            entries.Add(new ExpansionFileSystemEntry(info.Name, info.FullName, isDirectory, length));
        }

        return entries;
    }

    public void CreateDirectory(string path)
    {
        Directory.CreateDirectory(ResolveConfiguredPath(path));
    }

    public void DeleteFile(string path)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        if (!string.IsNullOrEmpty(resolvedPath))
        {
            File.Delete(resolvedPath);
        }
    }

    public void DeleteDirectory(string path)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        if (!string.IsNullOrEmpty(resolvedPath))
        {
            Directory.Delete(resolvedPath);
        }
    }

    public byte[] ReadAllBytes(string path)
    {
        return File.ReadAllBytes(ResolveConfiguredPath(path));
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        string? directory = Path.GetDirectoryName(resolvedPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(resolvedPath, data.ToArray());
    }

    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        string? directory = Path.GetDirectoryName(resolvedPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return new FileStream(resolvedPath, mode, access, share);
    }

    public IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        string? directory = Path.GetDirectoryName(resolvedPath);
        string fileName = Path.GetFileName(resolvedPath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName) || !Directory.Exists(directory))
        {
            return InactiveExpansionFileWatcher.Instance;
        }

        try
        {
            return new AvaloniaExpansionFileWatcher(directory, fileName, resolvedPath, debounce, changed);
        }
        catch
        {
            return InactiveExpansionFileWatcher.Instance;
        }
    }

    public IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed)
    {
        string resolvedPath = ResolveConfiguredPath(path);
        if (string.IsNullOrEmpty(resolvedPath) || !Directory.Exists(resolvedPath))
        {
            return InactiveExpansionFileWatcher.Instance;
        }

        try
        {
            return new AvaloniaExpansionDirectoryWatcher(resolvedPath, debounce, changed);
        }
        catch
        {
            return InactiveExpansionFileWatcher.Instance;
        }
    }

    private static string SanitizePathSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "Unknown";
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        char[] chars = value.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalidChars, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }
}

internal sealed class AvaloniaExpansionFileWatcher : IExpansionFileWatcher
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _debounceTimer;
    private readonly TimeSpan _debounce;
    private readonly Action<ExpansionFileChangedEvent> _changed;
    private readonly string _fullPath;
    private bool _disposed;

    public AvaloniaExpansionFileWatcher(
        string directory,
        string fileName,
        string fullPath,
        TimeSpan debounce,
        Action<ExpansionFileChangedEvent> changed)
    {
        _fullPath = fullPath;
        _debounce = debounce <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(250) : debounce;
        _changed = changed;
        _debounceTimer = new Timer(OnDebounceTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _watcher = new FileSystemWatcher(directory, fileName)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true
        };

        _watcher.Changed += OnFileChanged;
        _watcher.Created += OnFileChanged;
        _watcher.Deleted += OnFileChanged;
        _watcher.Renamed += OnFileRenamed;
    }

    public bool IsActive => !_disposed;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher.Dispose();
        _debounceTimer.Dispose();
    }

    private void OnFileChanged(object sender, FileSystemEventArgs args)
    {
        _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
    }

    private void OnFileRenamed(object sender, RenamedEventArgs args)
    {
        _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
    }

    private void OnDebounceTimer(object? state)
    {
        if (!_disposed)
        {
            _changed(new ExpansionFileChangedEvent(_fullPath));
        }
    }
}

internal sealed class AvaloniaExpansionDirectoryWatcher : IExpansionFileWatcher
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _debounceTimer;
    private readonly TimeSpan _debounce;
    private readonly Action<ExpansionFileChangedEvent> _changed;
    private string _lastChangedPath = string.Empty;
    private bool _disposed;

    public AvaloniaExpansionDirectoryWatcher(
        string directory,
        TimeSpan debounce,
        Action<ExpansionFileChangedEvent> changed)
    {
        _debounce = debounce <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(250) : debounce;
        _changed = changed;
        _debounceTimer = new Timer(OnDebounceTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _watcher = new FileSystemWatcher(directory)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            IncludeSubdirectories = true,
            EnableRaisingEvents = true
        };

        _watcher.Created += OnChanged;
        _watcher.Deleted += OnChanged;
        _watcher.Changed += OnChanged;
        _watcher.Renamed += OnRenamed;
    }

    public bool IsActive => !_disposed;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher.Dispose();
        _debounceTimer.Dispose();
    }

    private void OnChanged(object sender, FileSystemEventArgs args)
    {
        _lastChangedPath = args.FullPath;
        _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
    }

    private void OnRenamed(object sender, RenamedEventArgs args)
    {
        _lastChangedPath = args.FullPath;
        _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
    }

    private void OnDebounceTimer(object? state)
    {
        if (!_disposed)
        {
            _changed(new ExpansionFileChangedEvent(_lastChangedPath));
        }
    }
}

internal sealed class InactiveExpansionFileWatcher : IExpansionFileWatcher
{
    public static readonly InactiveExpansionFileWatcher Instance = new();

    private InactiveExpansionFileWatcher()
    {
    }

    public bool IsActive => false;

    public void Dispose()
    {
    }
}
