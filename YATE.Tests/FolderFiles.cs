using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;

namespace YATE.Tests;

/// <summary>A temporary folder for the disks and SD cards of a test. It counts how often a card uses it.</summary>
internal sealed class FolderFiles : IExpansionFileSystem, IExpansionHostServices, IDisposable
{
    private readonly List<FileStream> _streams = new();

    public FolderFiles()
    {
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(DataFolder);
    }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), $"yate-{Guid.NewGuid():N}");

    private string DataFolder => Folder + "-data";

    /// <summary>How many times something was asked of the folder. Reading and writing open files is not counted.</summary>
    public int Uses { get; private set; }

    public string this[string name] => Path.Combine(Folder, name);

    /// <summary>The names and contents of all files, also of those that are open and locked.</summary>
    public SortedDictionary<string, byte[]> Contents
    {
        get
        {
            var contents = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
            {
                contents[Path.GetRelativePath(Folder, file)] = Read(file);
            }

            return contents;
        }
    }

    public string ContentsHash =>
        string.Join(' ', Contents.Select(file => $"{file.Key}:{file.Value.Length}:{TvcTestMachine.Hash<byte>(file.Value)}"));

    /// <summary>A FAT12 disk with 720 KB, no files, and a pattern in the unused sectors.</summary>
    public static byte[] CreateDisk()
    {
        byte[] disk = new byte[737280];
        new byte[] // the boot sector
        {
            0xeb, 0x3c, 0x90, 0x4d, 0x53, 0x44, 0x4f, 0x53, 0x35, 0x2e, 0x30,
            0x00, 0x02, 0x02, 0x01, 0x00, 0x02, 0x70, 0x00, 0xa0, 0x05, 0xf9, 0x03, 0x00, 0x09, 0x00, 0x02, 0x00
        }.CopyTo(disk, 0);
        for (int fat = 0; fat < 2; fat++)
        {
            new byte[] { 0xf9, 0xff, 0xff }.CopyTo(disk, 512 * (1 + 3 * fat));
        }

        for (int i = 14 * 512; i < disk.Length; i++)
        {
            disk[i] = (byte)(i * 7 + i / 512);
        }

        return disk;
    }

    public FolderFiles Copy()
    {
        var copy = new FolderFiles();
        foreach (string folder in Directory.EnumerateDirectories(Folder, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(copy[Path.GetRelativePath(Folder, folder)]);
        }

        foreach ((string name, byte[] content) in Contents)
        {
            File.WriteAllBytes(copy[name], content);
        }

        return copy;
    }

    public void Dispose()
    {
        _streams.ForEach(stream => stream.Dispose());
        foreach (string folder in new[] { Folder, DataFolder })
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    public string ConfigurationDirectory => Folder;
    public string UserDataDirectory => Folder;
    public string GetExpansionDataDirectory(string expansionId) => DataFolder;
    public string ResolveConfiguredPath(string path) => path.Length == 0 ? "" : Path.GetFullPath(path, Folder);
    public bool FileExists(string path) => File.Exists(Use(path));
    public bool DirectoryExists(string path) => Directory.Exists(Use(path));

    public IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path) =>
        [.. new DirectoryInfo(Use(path)).GetFiles().OrderBy(file => file.Name).Select(file => new ExpansionFileEntry(file.Name, GetLength(file)))];

    public IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path) =>
        [.. new DirectoryInfo(Use(path)).GetFileSystemInfos().OrderBy(entry => entry.Name).Select(entry =>
            new ExpansionFileSystemEntry(entry.Name, entry.FullName, entry is DirectoryInfo, entry is FileInfo file ? GetLength(file) : 0))];

    public void CreateDirectory(string path) => Directory.CreateDirectory(Use(path));
    public void DeleteFile(string path) => File.Delete(Use(path));
    public void DeleteDirectory(string path) => Directory.Delete(Use(path));
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(Use(path));
    public void WriteAllBytes(string path, ReadOnlySpan<byte> data) => File.WriteAllBytes(Use(path), data.ToArray());

    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share)
    {
        var stream = new FileStream(Use(path), mode, access, share);
        _streams.Add(stream);

        return stream;
    }

    public IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => new NoWatcher();
    public IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => new NoWatcher();

    public IExpansionFileSystem FileSystem => this;
    public IHostJoystickInput JoystickInput => throw new NotSupportedException();
    public IReadOnlyList<ExpansionSerialPortInfo> GetAvailableSerialPorts() => [];
    public IFloppyDiskImageProvider? CreateReadOnlyDiskImageProvider(ExpansionSharedDiskImageKind kind) => null;

    private string Use(string path)
    {
        Uses++;

        return ResolveConfiguredPath(path);
    }

    private FileStream? FindWriter(string file) => _streams.LastOrDefault(stream => stream.CanWrite && stream.Name == file);

    // Windows gives the length of a file that is being written with a delay, which no test could repeat.
    private long GetLength(FileInfo file) => FindWriter(file.FullName)?.Length ?? file.Length;

    private byte[] Read(string file)
    {
        FileStream? writer = FindWriter(file);
        if (writer is null)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] content = new byte[stream.Length];
            stream.ReadExactly(content);

            return content;
        }

        writer.Flush();
        byte[] written = new byte[writer.Length];
        int count = 0;
        while (count < written.Length)
        {
            count += RandomAccess.Read(writer.SafeFileHandle, written.AsSpan(count), count);
        }

        return written;
    }

    private sealed class NoWatcher : IExpansionFileWatcher
    {
        public bool IsActive => false;
        public void Dispose() { }
    }
}
