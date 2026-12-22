#nullable enable

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace YATE.Core.Emulation.Files;

/// <summary>
/// A folder of the host as a memory card: a partition table and a FAT16 volume. The contents of files are read from the
/// folder when they are asked for. New and changed files are written back by <see cref="Poll"/>. Nothing in the folder is
/// ever deleted: a file that is deleted or renamed on the card keeps its old copy there, and is back on the card the next
/// time it is built.
/// </summary>
public sealed class VirtualFolderFat16Volume : IDisposable
{
    public const int SectorSize = 512;

    private const int PartitionStart = 2048;
    private const int EntrySize = 32;
    private const int RootEntries = 512;
    private const int RootSectors = RootEntries * EntrySize / SectorSize;
    private const int MaxDepth = 16;
    private const long MegaByte = 1 << 20;
    private const long MaxSize = 2048 * MegaByte;
    private const ushort EndOfChain = 0xffff;
    private const int PollsUntilQuiet = 4;

    private const byte VolumeAttribute = 0x08;
    private const byte DirectoryAttribute = 0x10;
    private const byte ArchiveAttribute = 0x20;

    private readonly string _folder;
    private readonly int _sectorsPerCluster;
    private readonly int _clusterCount;
    private readonly int _sectorsPerFat;
    private readonly int _firstFat;
    private readonly int _firstRoot;
    private readonly int _firstData;
    private readonly FileSystemWatcher? _watcher;

    // Everything but the unchanged contents of files, by sector. A missing sector is empty.
    private readonly Dictionary<int, byte[]> _sectors = new();
    private readonly HostFile?[] _owners; // by cluster
    private readonly Dictionary<string, KnownFile> _known = new(); // by the path on the card
    private readonly HashSet<int> _dirtyClusters = new();
    private bool _isDirty;
    private int _quietPolls;
    private int _nextFree;
    private string _fingerprint = string.Empty;
    private volatile bool _folderChanged;

    /// <summary>A file of the folder, whose contents start at a cluster.</summary>
    private sealed class HostFile(string path, int firstCluster, long length)
    {
        public string Path => path;
        public int FirstCluster => firstCluster;
        public long Length => length;

        /// <summary>The contents, once the file in the folder has been replaced.</summary>
        public byte[]? Kept { get; set; }
    }

    /// <summary>A file as it was when it was last the same on the card and in the folder.</summary>
    private readonly record struct KnownFile(string HostPath, int FirstCluster, uint Size, uint Time);

    private sealed record Node(FileSystemInfo Info, byte[] ShortName, int FirstCluster, List<Node>? Children);

    /// <param name="minimumSize">The card is at least this large; it has room for the folder and 16 MB more anyway.</param>
    public VirtualFolderFat16Volume(string folder, long minimumSize = 0)
    {
        _folder = folder;
        Size = ChooseSize(Measure(new DirectoryInfo(folder), 0), minimumSize);

        // Two sectors for each 32 MB make about 32000 clusters, which FAT16 allows and the TVC can search quickly.
        _sectorsPerCluster = (int)Math.Min(Size / (32 * MegaByte) * 2, 64);
        int sectors = (int)(Size / SectorSize) - PartitionStart;
        _sectorsPerFat = (sectors / _sectorsPerCluster + 2 + 255) / 256;
        _firstFat = PartitionStart + 1;
        _firstRoot = _firstFat + 2 * _sectorsPerFat;
        _firstData = _firstRoot + RootSectors;
        _clusterCount = ((int)(Size / SectorSize) - _firstData) / _sectorsPerCluster;
        _owners = new HostFile?[_clusterCount + 2];
        _watcher = Watch(folder, () => _folderChanged = true);
        Build();
    }

    /// <summary>The size of the card. It stays the same when the folder changes.</summary>
    public long Size { get; }

    /// <summary>How many files and folders did not fit on the card.</summary>
    public int MissingFiles { get; private set; }

    /// <summary>What went wrong when files were last written to the folder.</summary>
    public string Error { get; private set; } = string.Empty;

    private int ClusterSize => _sectorsPerCluster * SectorSize;

    /// <param name="sector">From the start of the card.</param>
    /// <returns>False if the file in the folder cannot be read.</returns>
    public bool ReadSector(int sector, Span<byte> data)
    {
        data.Clear();
        if (_sectors.TryGetValue(sector, out byte[]? stored))
        {
            stored.CopyTo(data);
            return true;
        }

        int cluster = FindCluster(sector);
        if (sector < _firstData || cluster >= _owners.Length || _owners[cluster] is not { } file)
        {
            return true;
        }

        long offset = (long)(sector - FindSector(file.FirstCluster)) * SectorSize;
        int length = (int)Math.Clamp(file.Length - offset, 0, SectorSize);
        if (length == 0)
        {
            return true;
        }

        if (file.Kept is { } kept)
        {
            kept.AsSpan((int)offset, length).CopyTo(data);
            return true;
        }

        try
        {
            using var handle = File.OpenHandle(file.Path, share: FileShare.ReadWrite | FileShare.Delete);

            return RandomAccess.Read(handle, data[..length], offset) == length;
        }
        catch (Exception e) when (IsFileError(e))
        {
            return false;
        }
    }

    public void WriteSector(int sector, ReadOnlySpan<byte> data)
    {
        _sectors[sector] = data.ToArray();
        _isDirty = true;
        _quietPolls = 0;
        if (sector >= _firstData)
        {
            _dirtyClusters.Add(FindCluster(sector));
        }
    }

    /// <summary>The TVC is using the card, so it must not change now.</summary>
    public void KeepQuiet() => _quietPolls = 0;

    /// <summary>
    /// Call it regularly. When the card has not been used for a few calls, this writes the changed files to the folder, or
    /// builds the card again if somebody else has changed the folder.
    /// </summary>
    /// <returns>True if the card has been built again.</returns>
    public bool Poll()
    {
        if (_quietPolls < PollsUntilQuiet)
        {
            _quietPolls++;
            return false;
        }

        if (_isDirty)
        {
            WriteBack();
            _quietPolls = 0; // after an error the next try has to wait
            return false;
        }

        if (!_folderChanged)
        {
            return false;
        }

        _folderChanged = false;
        if (GetFingerprint() == _fingerprint)
        {
            return false;
        }

        Build();

        return true;
    }

    /// <summary>Writes new and changed files to the folder.</summary>
    public void WriteBack()
    {
        if (!_isDirty)
        {
            return;
        }

        string before = GetFingerprint();
        Error = string.Empty;
        _isDirty = false;
        WriteBackDirectory(Enumerable.Range(_firstRoot, RootSectors), string.Empty, _folder, [], 0);
        _dirtyClusters.Clear();

        // What others have changed in the meantime is found at the next call.
        if (before == _fingerprint)
        {
            _fingerprint = GetFingerprint();
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        WriteBack();
    }

    // --- From the folder to the card ---

    private static long ChooseSize(long contents, long minimumSize)
    {
        long size = 32 * MegaByte;
        while (size < MaxSize && (size - size / 8 < contents + 16 * MegaByte || size < minimumSize))
        {
            size *= 2;
        }

        return size;
    }

    private static long Measure(DirectoryInfo folder, int depth) =>
        GetEntries(folder, depth).Sum(entry => 4096 + (entry is FileInfo file ? file.Length : Measure((DirectoryInfo)entry, depth + 1)));

    private static FileSystemInfo[] GetEntries(DirectoryInfo folder, int depth)
    {
        const FileAttributes Ignored = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;
        try
        {
            return [.. folder.GetFileSystemInfos()
                .Where(entry => (entry.Attributes & Ignored) == 0 && (entry is FileInfo || depth < MaxDepth))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (IsFileError(e))
        {
            return [];
        }
    }

    private string GetFingerprint()
    {
        var text = new StringBuilder();
        Add(new DirectoryInfo(_folder), 0);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));

        void Add(DirectoryInfo folder, int depth)
        {
            foreach (FileSystemInfo entry in GetEntries(folder, depth))
            {
                text.Append(entry.FullName).Append('|');
                if (entry is FileInfo file)
                {
                    text.Append(file.Length).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('\n');
                }
                else
                {
                    Add((DirectoryInfo)entry, depth + 1);
                }
            }
        }
    }

    private void Build()
    {
        _sectors.Clear();
        _known.Clear();
        _dirtyClusters.Clear();
        Array.Clear(_owners);
        _isDirty = false;
        _nextFree = 2;
        MissingFiles = 0;
        _fingerprint = GetFingerprint();

        byte[] fat = new byte[_sectorsPerFat * SectorSize];
        SetNext(fat, 0, 0xfff8);
        SetNext(fat, 1, EndOfChain);
        List<Node> nodes = Allocate(new DirectoryInfo(_folder), RootEntries - 1, 0, fat);
        byte[] root = new byte[RootSectors * SectorSize];
        WriteEntry(root, 0, "YATE       "u8, VolumeAttribute, 0, 0, 0);
        WriteDirectory(root, 1, nodes, 0, string.Empty);
        WriteBootSectors();
        Store(_firstFat, fat);
        Store(_firstFat + _sectorsPerFat, fat);
        Store(_firstRoot, root);
    }

    private List<Node> Allocate(DirectoryInfo folder, int maxEntries, int depth, byte[] fat)
    {
        var nodes = new List<Node>();
        var names = new HashSet<string>();

        // Names that fit get themselves, only the others have to find a free one.
        foreach (FileSystemInfo entry in GetEntries(folder, depth).OrderBy(entry => MakeShortName(entry.Name).IsExact ? 0 : 1))
        {
            var directory = entry as DirectoryInfo;
            long size = directory is null ? ((FileInfo)entry).Length : (GetEntries(directory, depth + 1).Length + 2) * EntrySize;
            long clusters = (size + ClusterSize - 1) / ClusterSize;
            if (nodes.Count == maxEntries || clusters > _owners.Length - _nextFree)
            {
                MissingFiles++;
                continue;
            }

            int first = clusters == 0 ? 0 : Chain((int)clusters, fat);
            byte[] name = FindFreeName(entry.Name, names);
            if (directory is null)
            {
                _owners.AsSpan(first, (int)clusters).Fill(new HostFile(entry.FullName, first, size));
            }

            nodes.Add(new Node(entry, name, first,
                directory is null ? null : Allocate(directory, (int)clusters * ClusterSize / EntrySize - 2, depth + 1, fat)));
        }

        return nodes;
    }

    private int Chain(int count, byte[] fat)
    {
        int first = _nextFree;
        _nextFree += count;
        for (int cluster = first; cluster < _nextFree; cluster++)
        {
            SetNext(fat, cluster, cluster + 1 < _nextFree ? (ushort)(cluster + 1) : EndOfChain);
        }

        return first;
    }

    private void WriteDirectory(byte[] data, int index, List<Node> nodes, int ownCluster, string path)
    {
        foreach (Node node in nodes)
        {
            uint size = node.Children is null ? (uint)((FileInfo)node.Info).Length : 0;
            uint time = ToFatTime(node.Info.LastWriteTime);
            WriteEntry(data, index++, node.ShortName, node.Children is null ? ArchiveAttribute : DirectoryAttribute, node.FirstCluster, size, time);
            string childPath = GetPath(path, node.ShortName);
            _known[childPath] = new KnownFile(node.Info.FullName, node.FirstCluster, size, time);
            if (node.Children is not null)
            {
                int clusters = ((node.Children.Count + 2) * EntrySize + ClusterSize - 1) / ClusterSize;
                byte[] directory = new byte[clusters * ClusterSize];
                WriteEntry(directory, 0, ".          "u8, DirectoryAttribute, node.FirstCluster, 0, time);
                WriteEntry(directory, 1, "..         "u8, DirectoryAttribute, ownCluster, 0, time);
                WriteDirectory(directory, 2, node.Children, node.FirstCluster, childPath);
                Store(FindSector(node.FirstCluster), directory);
            }
        }
    }

    private static void WriteEntry(byte[] data, int index, ReadOnlySpan<byte> name, byte attributes, int cluster, uint size, uint time)
    {
        Span<byte> entry = data.AsSpan(index * EntrySize, EntrySize);
        name.CopyTo(entry);
        entry[11] = attributes;
        BinaryPrimitives.WriteUInt32LittleEndian(entry[22..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[26..], (ushort)cluster);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[28..], size);
    }

    private void WriteBootSectors()
    {
        int sectors = (int)(Size / SectorSize) - PartitionStart;
        byte[] table = new byte[SectorSize];
        Span<byte> partition = table.AsSpan(446, 16);
        new byte[] { 0x00, 0xfe, 0xff, 0xff, 0x06, 0xfe, 0xff, 0xff }.CopyTo(partition); // FAT16, addressed by sector
        BinaryPrimitives.WriteInt32LittleEndian(partition[8..], PartitionStart);
        BinaryPrimitives.WriteInt32LittleEndian(partition[12..], sectors);
        table[510] = 0x55;
        table[511] = 0xaa;
        _sectors[0] = table;

        byte[] boot = new byte[SectorSize];
        new byte[] { 0xeb, 0x3c, 0x90 }.CopyTo(boot, 0);
        "MSDOS5.0"u8.CopyTo(boot.AsSpan(3));
        Put16(11, SectorSize);
        boot[13] = (byte)_sectorsPerCluster;
        Put16(14, 1); // reserved sectors
        boot[16] = 2; // copies of the FAT
        Put16(17, RootEntries);
        boot[21] = 0xf8; // a hard disk
        Put16(22, _sectorsPerFat);
        Put16(24, 63);
        Put16(26, 255);
        BinaryPrimitives.WriteInt32LittleEndian(boot.AsSpan(28), PartitionStart);
        BinaryPrimitives.WriteInt32LittleEndian(boot.AsSpan(32), sectors);
        boot[36] = 0x80;
        boot[38] = 0x29;
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(39), 0x59415445);
        "YATE       FAT16   "u8.CopyTo(boot.AsSpan(43));
        boot[510] = 0x55;
        boot[511] = 0xaa;
        _sectors[PartitionStart] = boot;

        void Put16(int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(offset), (ushort)value);
    }

    private void Store(int firstSector, byte[] data)
    {
        for (int offset = 0; offset < data.Length; offset += SectorSize)
        {
            Span<byte> sector = data.AsSpan(offset, SectorSize);
            if (sector.ContainsAnyExcept((byte)0))
            {
                _sectors[firstSector + offset / SectorSize] = sector.ToArray();
            }
        }
    }

    // --- From the card to the folder ---

    private void WriteBackDirectory(IEnumerable<int> sectors, string path, string hostFolder, HashSet<int> visited, int depth)
    {
        byte[] data = new byte[SectorSize];
        foreach (int sector in sectors)
        {
            if (!ReadSector(sector, data))
            {
                return;
            }

            for (int offset = 0; offset < SectorSize; offset += EntrySize)
            {
                byte[] entry = data[offset..(offset + EntrySize)];
                if (entry[0] == 0)
                {
                    return;
                }

                if (entry[0] is 0xe5 or (byte)'.' || (entry[11] & VolumeAttribute) != 0) // deleted, or a long name or label
                {
                    continue;
                }

                string childPath = GetPath(path, entry.AsSpan(0, 11));
                try
                {
                    WriteBackEntry(entry, childPath, hostFolder, visited, depth);
                }
                catch (Exception e) when (IsFileError(e))
                {
                    Error = e.Message;
                    Forget(childPath);
                    _isDirty = true;
                }
            }
        }
    }

    private void WriteBackEntry(byte[] entry, string path, string hostFolder, HashSet<int> visited, int depth)
    {
        uint time = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(22));
        int first = BinaryPrimitives.ReadUInt16LittleEndian(entry.AsSpan(26));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(28));
        bool isKnown = _known.TryGetValue(path, out KnownFile known);
        if ((entry[11] & DirectoryAttribute) != 0)
        {
            if (first < 2 || depth == MaxDepth || !visited.Add(first))
            {
                return;
            }

            string folder = isKnown ? known.HostPath : Path.Combine(hostFolder, ToHostName(entry));
            Directory.CreateDirectory(folder);
            _known[path] = new KnownFile(folder, first, 0, time);
            WriteBackDirectory(GetChain(first).SelectMany(cluster => Enumerable.Range(FindSector(cluster), _sectorsPerCluster)),
                path, folder, visited, depth + 1);
            return;
        }

        List<int> chain = size == 0 ? [] : GetChain(first);
        if (known == new KnownFile(known.HostPath, first, size, time) && isKnown && !chain.Exists(_dirtyClusters.Contains))
        {
            return;
        }

        byte[]? contents = (long)chain.Count * ClusterSize < size ? null : ReadFile(chain, size);
        if (contents is null)
        {
            Forget(path); // the TVC has not finished it
            return;
        }

        string hostPath = isKnown ? known.HostPath : FindFreePath(Path.Combine(hostFolder, ToHostName(entry)));
        if (!File.Exists(hostPath) || !File.ReadAllBytes(hostPath).AsSpan().SequenceEqual(contents))
        {
            KeepContents(hostPath);
            File.WriteAllBytes(hostPath, contents);
        }

        _known[path] = new KnownFile(hostPath, first, size, time);
    }

    // The file is written at the next opportunity, to the same place if it has one.
    private void Forget(string path)
    {
        if (_known.TryGetValue(path, out KnownFile known))
        {
            _known[path] = known with { FirstCluster = -1 };
        }
    }

    // Other files of the card may still use the old contents, for example after a file was renamed.
    private void KeepContents(string hostPath)
    {
        if (_owners.FirstOrDefault(file => file?.Path == hostPath) is { Kept: null } file)
        {
            byte[] old = File.Exists(hostPath) ? File.ReadAllBytes(hostPath) : [];
            Array.Resize(ref old, (int)file.Length);
            file.Kept = old;
        }
    }

    private byte[]? ReadFile(List<int> chain, uint size)
    {
        byte[] contents = new byte[size];
        byte[] sector = new byte[SectorSize];
        for (int offset = 0; offset < contents.Length; offset += SectorSize)
        {
            if (!ReadSector(FindSector(chain[offset / ClusterSize]) + offset % ClusterSize / SectorSize, sector))
            {
                return null;
            }

            sector.AsSpan(0, Math.Min(SectorSize, contents.Length - offset)).CopyTo(contents.AsSpan(offset));
        }

        return contents;
    }

    private List<int> GetChain(int cluster)
    {
        var chain = new List<int>();
        byte[] sector = new byte[SectorSize];
        int loaded = -1;
        while (cluster >= 2 && cluster < _owners.Length && chain.Count < _clusterCount)
        {
            chain.Add(cluster);
            if (loaded != cluster / 256)
            {
                loaded = cluster / 256;
                ReadSector(_firstFat + loaded, sector);
            }

            cluster = BinaryPrimitives.ReadUInt16LittleEndian(sector.AsSpan(cluster % 256 * 2));
        }

        return chain;
    }

    // --- Names, positions and times ---

    private int FindCluster(int sector) => (sector - _firstData) / _sectorsPerCluster + 2;
    private int FindSector(int cluster) => _firstData + (cluster - 2) * _sectorsPerCluster;

    private static void SetNext(byte[] fat, int cluster, ushort next) =>
        BinaryPrimitives.WriteUInt16LittleEndian(fat.AsSpan(cluster * 2), next);

    private static string GetPath(string folder, ReadOnlySpan<byte> shortName) => folder + "/" + Encoding.Latin1.GetString(shortName);

    private static (string Name, string Extension, bool IsExact) MakeShortName(string hostName)
    {
        string upper = hostName.ToUpperInvariant();
        int dot = upper.LastIndexOf('.');
        string name = Clean(dot > 0 ? upper[..dot] : upper);
        string extension = dot > 0 ? Clean(upper[(dot + 1)..]) : string.Empty;
        bool isExact = name.Length is > 0 and <= 8 && extension.Length <= 3 &&
            upper == (extension.Length > 0 ? $"{name}.{extension}" : name);

        return (name.Length > 0 ? name : "_", extension[..Math.Min(3, extension.Length)], isExact);

        static string Clean(string text) =>
            string.Concat(text.Normalize(NormalizationForm.FormD)
                .Where(c => c is not ' ' and not '.' && char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                .Select(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'()-@^_`{}~".Contains(c) ? c : '_'));
    }

    private static byte[] FindFreeName(string hostName, HashSet<string> used)
    {
        (string name, string extension, bool isExact) = MakeShortName(hostName);
        for (int number = isExact ? 0 : 1; ; number++)
        {
            string tail = number == 0 ? string.Empty : $"~{number}";
            string candidate = (name[..Math.Min(name.Length, 8 - tail.Length)] + tail).PadRight(8) + extension.PadRight(3);
            if (used.Add(candidate))
            {
                return Encoding.ASCII.GetBytes(candidate);
            }
        }
    }

    /// <summary>The names come from the TVC, so they must not lead out of the folder or to a device.</summary>
    private static string ToHostName(byte[] entry)
    {
        string name = Clean(entry.AsSpan(0, 8));
        string extension = Clean(entry.AsSpan(8, 3));
        if (name is "" or "CON" or "PRN" or "AUX" or "NUL" || name.Length == 4 && name[..3] is "COM" or "LPT")
        {
            name = "_" + name;
        }

        return extension.Length > 0 ? $"{name}.{extension}" : name;

        static string Clean(ReadOnlySpan<byte> text) =>
            string.Concat(Encoding.Latin1.GetString(text).TrimEnd(' ').ToUpperInvariant()
                .Select(c => c is <= ' ' or >= (char)0x7f || "\"*+,./:;<=>?[\\]|".Contains(c) ? '_' : c));
    }

    // A file that somebody has put into the folder since the card was built is not replaced.
    private static string FindFreePath(string path)
    {
        string free = path;
        for (int number = 1; Path.Exists(free); number++)
        {
            free = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}~{number}{Path.GetExtension(path)}");
        }

        return free;
    }

    private static uint ToFatTime(DateTime time)
    {
        if (time.Year is < 1980 or > 2107)
        {
            return 0x00210000; // 1 January 1980
        }

        int date = (time.Year - 1980) << 9 | time.Month << 5 | time.Day;
        int clock = time.Hour << 11 | time.Minute << 5 | time.Second / 2;

        return (uint)date << 16 | (uint)clock;
    }

    private static FileSystemWatcher? Watch(string folder, Action changed)
    {
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Created += (_, _) => changed();
            watcher.Changed += (_, _) => changed();
            watcher.Deleted += (_, _) => changed();
            watcher.Renamed += (_, _) => changed();
            watcher.Error += (_, _) => changed();
            watcher.EnableRaisingEvents = true;

            return watcher;
        }
        catch (Exception e) when (IsFileError(e))
        {
            return null; // the card works without it
        }
    }

    private static bool IsFileError(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
