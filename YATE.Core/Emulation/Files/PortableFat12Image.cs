namespace YATE.Core.Emulation.Files;

public sealed class PortableFat12Image
{
    private const int DirectoryEntryLength = 32;

    private ushort _bytesPerSector;
    private byte _sectorsPerCluster;
    private ushort _reservedSectors;
    private byte _numberOfFatTables;
    private ushort _numberOfRootEntries;
    private ushort _sectorsPerFat;
    private int _rootDirectoryOffset;
    private PortableFat12ClusterEntry[] _clusterMap = Array.Empty<PortableFat12ClusterEntry>();

    public IReadOnlyList<PortableFat12DirectoryEntry> RootDirectory { get; private set; } = Array.Empty<PortableFat12DirectoryEntry>();

    public static PortableFat12Image Read(Stream stream)
    {
        stream.Position = 0;
        var image = new PortableFat12Image();
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);

        reader.ReadBytes(11);
        image._bytesPerSector = reader.ReadUInt16();
        image._sectorsPerCluster = reader.ReadByte();
        image._reservedSectors = reader.ReadUInt16();
        image._numberOfFatTables = reader.ReadByte();
        image._numberOfRootEntries = reader.ReadUInt16();
        ushort totalSectors16 = reader.ReadUInt16();
        reader.ReadByte();
        image._sectorsPerFat = reader.ReadUInt16();
        reader.ReadBytes(8);
        uint totalSectors32 = reader.ReadUInt32();
        reader.ReadBytes(476);

        image.TotalSectors = totalSectors16 == 0 ? totalSectors32 : totalSectors16;
        stream.Position = image._reservedSectors * image._bytesPerSector;
        image._clusterMap = ReadFat(reader, image._bytesPerSector * image._sectorsPerFat);

        stream.Position += (image._numberOfFatTables - 1) * image._sectorsPerFat * image._bytesPerSector;
        image._rootDirectoryOffset = checked((int)stream.Position);
        image.RootDirectory = ReadRootDirectory(reader, image._numberOfRootEntries, image._rootDirectoryOffset);

        return image;
    }

    public ushort BytesPerSector => _bytesPerSector;
    public byte SectorsPerCluster => _sectorsPerCluster;
    public byte NumberOfFatTables => _numberOfFatTables;
    public ushort NumberOfRootEntries => _numberOfRootEntries;
    public ushort SectorsPerFat => _sectorsPerFat;
    public uint TotalSectors { get; private set; }
    public int ClusterSize => _bytesPerSector * _sectorsPerCluster;
    public int FreeClusterCount => _clusterMap.Count(entry => entry.Status == PortableFat12ClusterStatus.Empty);
    private int RootDirectoryByteLength => _numberOfRootEntries * DirectoryEntryLength;
    private int RootDirectorySectorLength => (RootDirectoryByteLength + _bytesPerSector - 1) / _bytesPerSector;

    public byte[] ReadFile(PortableFat12DirectoryEntry entry, Stream stream)
    {
        if (entry.FileSize == 0 || entry.FirstCluster < 2)
        {
            return [];
        }

        ushort[] chain = GetClusterChain(entry.FirstCluster);
        using MemoryStream output = new();
        byte[] buffer = new byte[ClusterSize];

        foreach (ushort cluster in chain)
        {
            stream.Position = CalculateClusterOffset(cluster);
            ReadExactly(stream, buffer, buffer.Length);
            output.Write(buffer, 0, buffer.Length);
        }

        return output.ToArray().Take((int)entry.FileSize).ToArray();
    }

    public bool WriteFile(PortableFat12DirectoryEntry entry, Stream stream, byte[] content, out string message)
    {
        if (content.Length != entry.FileSize)
        {
            message = "FAT12 editing currently keeps the original file length.";
            return false;
        }

        if (entry.FileSize == 0)
        {
            message = $"Updated {entry.FullName}.";
            return true;
        }

        if (entry.FirstCluster < 2)
        {
            message = "FAT12 file has no valid cluster chain.";
            return false;
        }

        ushort[] chain = GetClusterChain(entry.FirstCluster);
        int availableLength = chain.Length * ClusterSize;
        if (content.Length > availableLength)
        {
            message = "FAT12 file cluster chain is shorter than the directory entry size.";
            return false;
        }

        int sourceOffset = 0;
        foreach (ushort cluster in chain)
        {
            stream.Position = CalculateClusterOffset(cluster);
            int writeLength = Math.Min(ClusterSize, content.Length - sourceOffset);
            if (writeLength <= 0)
            {
                break;
            }

            stream.Write(content, sourceOffset, writeLength);
            sourceOffset += writeLength;
        }

        message = $"Updated {entry.FullName}.";
        return true;
    }

    public bool AddFile(Stream stream, string fileName, byte[] content, out string message)
    {
        string normalizedFileName = ShortFilenameHelper.ToUniqueShortName(
            fileName,
            RootDirectory.Where(entry => entry.IsInUse).Select(entry => entry.FullName));
        SplitFatFileName(normalizedFileName, out string name, out string extension);

        PortableFat12DirectoryEntry freeEntry = RootDirectory.FirstOrDefault(entry => entry.IsFree);
        if (freeEntry is null)
        {
            message = "FAT12 root directory is full.";
            return false;
        }

        int requiredClusters = content.Length == 0 ? 0 : (content.Length + ClusterSize - 1) / ClusterSize;
        List<ushort> freeClusters = _clusterMap
            .Select((entry, index) => new { Entry = entry, Index = index })
            .Where(item => item.Index >= 2 && item.Entry.Status == PortableFat12ClusterStatus.Empty)
            .Take(requiredClusters)
            .Select(item => checked((ushort)item.Index))
            .ToList();

        if (freeClusters.Count < requiredClusters)
        {
            message = $"{normalizedFileName} does not fit: {requiredClusters} free cluster(s) required.";
            return false;
        }

        for (int index = 0; index < freeClusters.Count; index++)
        {
            ushort value = index == freeClusters.Count - 1 ? (ushort)0xfff : freeClusters[index + 1];
            WriteFatEntry(stream, freeClusters[index], value);
            _clusterMap[freeClusters[index]] = new PortableFat12ClusterEntry(value);
        }

        WriteContentClusters(stream, freeClusters, content);
        WriteDirectoryEntry(stream, freeEntry.DirectoryOffset, name, extension, freeClusters.FirstOrDefault(), content.Length);
        Reload(stream);
        message = $"Added {normalizedFileName}.";
        return true;
    }

    public bool DeleteFile(PortableFat12DirectoryEntry entry, Stream stream, out string message)
    {
        if (!entry.IsInUse || !entry.IsFile)
        {
            message = "FAT12 entry is not a file.";
            return false;
        }

        if (entry.FirstCluster >= 2 && entry.FirstCluster < _clusterMap.Length)
        {
            foreach (ushort cluster in GetClusterChain(entry.FirstCluster))
            {
                if (cluster < 2 || cluster >= _clusterMap.Length)
                {
                    break;
                }

                WriteFatEntry(stream, cluster, 0);
                _clusterMap[cluster] = new PortableFat12ClusterEntry(0);
            }
        }

        stream.Position = entry.DirectoryOffset;
        stream.WriteByte(0xe5);

        Reload(stream);
        message = $"Deleted {entry.FullName}.";
        return true;
    }

    public bool RenameFile(PortableFat12DirectoryEntry entry, Stream stream, string newFileName, out string message)
    {
        if (!entry.IsInUse || !entry.IsFile)
        {
            message = "FAT12 entry is not a file.";
            return false;
        }

        SplitFatFileName(newFileName, out string name, out string extension);
        Span<byte> nameBytes = stackalloc byte[11];
        WritePaddedAscii(nameBytes[..8], name);
        WritePaddedAscii(nameBytes.Slice(8, 3), extension);

        stream.Position = entry.DirectoryOffset;
        stream.Write(nameBytes);

        Reload(stream);
        message = $"Renamed to {newFileName}.";
        return true;
    }

    private static void ReadExactly(Stream stream, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int readLength = stream.Read(buffer, offset, count - offset);
            if (readLength == 0)
            {
                throw new InvalidDataException("Invalid FAT12 image: cluster data is incomplete.");
            }

            offset += readLength;
        }
    }

    private int CalculateClusterOffset(ushort cluster)
    {
        return _reservedSectors * _bytesPerSector +
            _sectorsPerCluster * _bytesPerSector * (cluster - 2) +
            _numberOfFatTables * _sectorsPerFat * _bytesPerSector +
            RootDirectorySectorLength * _bytesPerSector;
    }

    private ushort[] GetClusterChain(ushort firstCluster)
    {
        List<ushort> chain = new();
        ushort current = firstCluster;

        while (current < _clusterMap.Length)
        {
            chain.Add(current);
            PortableFat12ClusterEntry entry = _clusterMap[current];
            if (entry.Status != PortableFat12ClusterStatus.Occupied)
            {
                break;
            }

            current = entry.RawValue;
        }

        return chain.ToArray();
    }

    private static PortableFat12ClusterEntry[] ReadFat(BinaryReader reader, int fatLength)
    {
        byte[] fat = reader.ReadBytes(fatLength);
        PortableFat12ClusterEntry[] clusterMap = new PortableFat12ClusterEntry[fatLength / 3 * 2];

        for (int i = 0, cluster = 0; i + 2 < fat.Length && cluster + 1 < clusterMap.Length; i += 3, cluster += 2)
        {
            ushort cluster1 = (ushort)(fat[i] | ((fat[i + 1] & 0x0f) << 8));
            ushort cluster2 = (ushort)((fat[i + 1] >> 4) | (fat[i + 2] << 4));
            clusterMap[cluster] = new PortableFat12ClusterEntry(cluster1);
            clusterMap[cluster + 1] = new PortableFat12ClusterEntry(cluster2);
        }

        if (clusterMap.Length > 1)
        {
            clusterMap[0].Status = PortableFat12ClusterStatus.Reserved;
            clusterMap[1].Status = PortableFat12ClusterStatus.Reserved;
        }

        return clusterMap;
    }

    private static IReadOnlyList<PortableFat12DirectoryEntry> ReadRootDirectory(BinaryReader reader, int entryCount, int rootDirectoryOffset)
    {
        List<PortableFat12DirectoryEntry> entries = new(entryCount);
        for (int i = 0; i < entryCount; i++)
        {
            byte[] raw = reader.ReadBytes(DirectoryEntryLength);
            if (raw.Length != DirectoryEntryLength)
            {
                break;
            }

            entries.Add(new PortableFat12DirectoryEntry(raw, rootDirectoryOffset + i * DirectoryEntryLength));
        }

        return entries;
    }

    private void WriteFatEntry(Stream stream, ushort cluster, ushort value)
    {
        int fatOffset = cluster + cluster / 2;
        for (int tableIndex = 0; tableIndex < _numberOfFatTables; tableIndex++)
        {
            stream.Position = _reservedSectors * _bytesPerSector + tableIndex * _sectorsPerFat * _bytesPerSector + fatOffset;
            int first = stream.ReadByte();
            int second = stream.ReadByte();
            if (first < 0 || second < 0)
            {
                throw new InvalidDataException("Invalid FAT12 image: FAT is incomplete.");
            }

            ushort pair = (ushort)(first | (second << 8));
            pair = cluster % 2 == 0
                ? (ushort)((pair & 0xf000) | (value & 0x0fff))
                : (ushort)((pair & 0x000f) | ((value & 0x0fff) << 4));

            stream.Position -= 2;
            stream.WriteByte((byte)(pair & 0xff));
            stream.WriteByte((byte)(pair >> 8));
        }
    }

    private void WriteContentClusters(Stream stream, IReadOnlyList<ushort> clusters, byte[] content)
    {
        int sourceOffset = 0;
        byte[] emptyTail = new byte[ClusterSize];
        foreach (ushort cluster in clusters)
        {
            stream.Position = CalculateClusterOffset(cluster);
            int writeLength = Math.Min(ClusterSize, content.Length - sourceOffset);
            if (writeLength > 0)
            {
                stream.Write(content, sourceOffset, writeLength);
                sourceOffset += writeLength;
            }

            if (writeLength < ClusterSize)
            {
                stream.Write(emptyTail, 0, ClusterSize - writeLength);
            }
        }
    }

    private static void WriteDirectoryEntry(Stream stream, int offset, string name, string extension, ushort firstCluster, int fileSize)
    {
        Span<byte> entry = stackalloc byte[DirectoryEntryLength];
        entry.Fill(0);
        WritePaddedAscii(entry[..8], name);
        WritePaddedAscii(entry.Slice(8, 3), extension);
        entry[11] = 0x20;
        BitConverter.TryWriteBytes(entry.Slice(26, 2), firstCluster);
        BitConverter.TryWriteBytes(entry.Slice(28, 4), fileSize);

        stream.Position = offset;
        stream.Write(entry);
    }

    private static void WritePaddedAscii(Span<byte> target, string value)
    {
        target.Fill(0x20);
        for (int index = 0; index < Math.Min(target.Length, value.Length); index++)
        {
            target[index] = (byte)value[index];
        }
    }

    private void Reload(Stream stream)
    {
        PortableFat12Image updated = Read(stream);
        _bytesPerSector = updated._bytesPerSector;
        _sectorsPerCluster = updated._sectorsPerCluster;
        _reservedSectors = updated._reservedSectors;
        _numberOfFatTables = updated._numberOfFatTables;
        _numberOfRootEntries = updated._numberOfRootEntries;
        _sectorsPerFat = updated._sectorsPerFat;
        _rootDirectoryOffset = updated._rootDirectoryOffset;
        _clusterMap = updated._clusterMap;
        RootDirectory = updated.RootDirectory;
        TotalSectors = updated.TotalSectors;
    }

    private static void SplitFatFileName(string fileName, out string name, out string extension)
    {
        string[] parts = fileName.Split('.', 2);
        name = parts[0];
        extension = parts.Length > 1 ? parts[1] : string.Empty;
    }
}

public sealed class PortableFat12DirectoryEntry
{
    public PortableFat12DirectoryEntry(byte[] raw, int directoryOffset)
    {
        DirectoryOffset = directoryOffset;
        FirstByte = raw.Length > 0 ? raw[0] : (byte)0;
        FileName = System.Text.Encoding.ASCII.GetString(raw, 0, 8).TrimEnd();
        Extension = System.Text.Encoding.ASCII.GetString(raw, 8, 3).TrimEnd();
        Attributes = raw[11];
        FirstCluster = BitConverter.ToUInt16(raw, 26);
        FileSize = BitConverter.ToUInt32(raw, 28);
    }

    public int DirectoryOffset { get; }
    public byte FirstByte { get; }
    public string FileName { get; }
    public string Extension { get; }
    public string FullName => string.IsNullOrWhiteSpace(Extension) ? FileName : $"{FileName}.{Extension}";
    public byte Attributes { get; }
    public ushort FirstCluster { get; }
    public uint FileSize { get; }
    public bool IsInUse => FirstByte != 0x00 && FirstByte != 0xe5 && !string.IsNullOrEmpty(FileName) && FileName[0] != '.';
    public bool IsFree => FirstByte == 0x00 || FirstByte == 0xe5;
    public bool IsFile => (Attributes & 0x18) == 0;
}

public struct PortableFat12ClusterEntry
{
    public PortableFat12ClusterEntry(ushort rawValue)
    {
        RawValue = rawValue;
        Status = GetStatus(rawValue);
    }

    public ushort RawValue { get; }
    public PortableFat12ClusterStatus Status { get; set; }

    private static PortableFat12ClusterStatus GetStatus(ushort value)
    {
        if (value == 0)
        {
            return PortableFat12ClusterStatus.Empty;
        }

        if (value == 1 || value == 0xff6)
        {
            return PortableFat12ClusterStatus.Reserved;
        }

        if (value <= 0xfef || value == 0xff0)
        {
            return PortableFat12ClusterStatus.Occupied;
        }

        return value == 0xff7 ? PortableFat12ClusterStatus.Damaged : PortableFat12ClusterStatus.EndOfFile;
    }
}

public enum PortableFat12ClusterStatus
{
    Empty,
    Reserved,
    Occupied,
    Damaged,
    EndOfFile
}
