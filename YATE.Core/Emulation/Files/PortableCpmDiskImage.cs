using System.Text;

namespace YATE.Core.Emulation.Files;

public sealed class PortableCpmDiskImage
{
    public PortableCpmDiskFormat Format { get; private init; } = PortableCpmDiskFormat.Cpm720K;
    public IReadOnlyList<PortableCpmFileEntry> Files { get; private set; } = Array.Empty<PortableCpmFileEntry>();
    public PortableCpmDiskFreeSpace FreeSpace { get; private set; } = new(0, 0);

    public static PortableCpmDiskImage Read(byte[] image, PortableCpmDiskFormat format = null)
    {
        var disk = new PortableCpmDiskImage
        {
            Format = format ?? PortableCpmDiskFormat.Detect(image)
        };

        disk.Refresh(image);
        return disk;
    }

    private void Refresh(byte[] image)
    {
        Files = ReadFiles(image);
        FreeSpace = CalculateFreeSpace(image);
    }

    private IReadOnlyList<PortableCpmFileEntry> ReadFiles(byte[] image)
    {
        if (!Format.IsValidForImage(image))
        {
            return Array.Empty<PortableCpmFileEntry>();
        }

        Dictionary<string, PortableCpmFileBuilder> files = new(StringComparer.OrdinalIgnoreCase);
        int directoryBytes = Math.Min(Format.DirectorySize, image.Length - Format.DirectoryOffset);
        for (int offset = Format.DirectoryOffset; offset + PortableCpmDiskFormat.DirectoryEntrySize <= Format.DirectoryOffset + directoryBytes; offset += PortableCpmDiskFormat.DirectoryEntrySize)
        {
            byte userNumber = image[offset];
            if (userNumber == PortableCpmDiskFormat.DeletedUserNumber || userNumber > 15)
            {
                continue;
            }

            string name = ReadName(image, offset + 1, 8);
            string extension = ReadName(image, offset + 9, 3);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            string fileName = string.IsNullOrWhiteSpace(extension) ? name : $"{name}.{extension}";
            string key = GetFileKey(userNumber, fileName);
            if (!files.TryGetValue(key, out PortableCpmFileBuilder builder))
            {
                builder = new PortableCpmFileBuilder(fileName, userNumber, image[offset + 9], image[offset + 10], image[offset + 11]);
                files.Add(key, builder);
            }

            int recordCount = image[offset + 15];
            builder.Size += recordCount == 128 ? Format.FileDataBytesPerDirectoryEntry : recordCount * Format.LogicalSectorSize;
        }

        return files.Values
            .Select(builder => builder.ToEntry())
            .OrderBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public bool RenameFile(byte[] image, PortableCpmFileEntry entry, string newFileName)
    {
        if (!TrySplitCpmFileName(entry.FileName, out string oldName, out string oldExtension) ||
            !TrySplitCpmFileName(newFileName, out string newName, out string newExtension))
        {
            return false;
        }

        if (!Format.IsValidForImage(image))
        {
            return false;
        }

        bool renamed = false;
        int directoryBytes = Math.Min(Format.DirectorySize, image.Length - Format.DirectoryOffset);
        for (int offset = Format.DirectoryOffset; offset + PortableCpmDiskFormat.DirectoryEntrySize <= Format.DirectoryOffset + directoryBytes; offset += PortableCpmDiskFormat.DirectoryEntrySize)
        {
            byte userNumber = image[offset];
            if (userNumber == PortableCpmDiskFormat.DeletedUserNumber || userNumber > 15 || userNumber != entry.UserArea)
            {
                continue;
            }

            string name = ReadName(image, offset + 1, 8);
            string extension = ReadName(image, offset + 9, 3);
            if (!string.Equals(name, oldName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(extension, oldExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            WritePaddedName(image, offset + 1, 8, newName, preserveHighBits: false);
            WritePaddedName(image, offset + 9, 3, newExtension, preserveHighBits: true);
            renamed = true;
        }

        if (renamed)
        {
            Refresh(image);
        }

        return renamed;
    }

    public bool DeleteFile(byte[] image, PortableCpmFileEntry entry)
    {
        if (!Format.IsValidForImage(image) ||
            !TrySplitCpmFileName(entry.FileName, out string name, out string extension))
        {
            return false;
        }

        bool deleted = false;
        foreach (PortableCpmDirectoryEntryReference directoryEntry in ReadMatchingDirectoryEntries(image, entry.UserArea, name, extension))
        {
            image[directoryEntry.Offset] = PortableCpmDiskFormat.DeletedUserNumber;
            deleted = true;
        }

        if (deleted)
        {
            Refresh(image);
        }

        return deleted;
    }

    public bool SetFileProperties(byte[] image, PortableCpmFileEntry entry, int userArea, bool isReadOnly, bool isHidden, bool isArchive, out string message)
    {
        message = string.Empty;
        if (!Format.IsValidForImage(image) ||
            !TrySplitCpmFileName(entry.FileName, out string name, out string extension))
        {
            message = "Property update failed.";
            return false;
        }

        if (userArea is < 0 or > 15)
        {
            message = "User area must be between 0 and 15.";
            return false;
        }

        if (userArea != entry.UserArea && ReadMatchingDirectoryEntries(image, userArea, name, extension).Any())
        {
            message = $"File already exists in user area {userArea}.";
            return false;
        }

        bool updated = false;
        foreach (PortableCpmDirectoryEntryReference directoryEntry in ReadMatchingDirectoryEntries(image, entry.UserArea, name, extension))
        {
            image[directoryEntry.Offset] = (byte)userArea;
            SetAttributeBit(image, directoryEntry.Offset + 9, isReadOnly);
            SetAttributeBit(image, directoryEntry.Offset + 10, isHidden);
            SetAttributeBit(image, directoryEntry.Offset + 11, isArchive);
            updated = true;
        }

        if (!updated)
        {
            message = "Property update failed.";
            return false;
        }

        Refresh(image);
        message = $"Updated {entry.FileName} properties.";
        return true;
    }

    public byte[] ReadFile(byte[] image, PortableCpmFileEntry entry)
    {
        if (!Format.IsValidForImage(image) ||
            !TrySplitCpmFileName(entry.FileName, out string wantedName, out string wantedExtension))
        {
            return Array.Empty<byte>();
        }

        List<PortableCpmDirectoryEntryReference> directoryEntries = ReadMatchingDirectoryEntries(image, entry.UserArea, wantedName, wantedExtension)
            .OrderBy(directoryEntry => directoryEntry.ExtentIndex)
            .ToList();

        using MemoryStream stream = new();
        foreach (PortableCpmDirectoryEntryReference directoryEntry in directoryEntries)
        {
            int remainingBytes = directoryEntry.RecordCount == 128
                ? Format.FileDataBytesPerDirectoryEntry
                : directoryEntry.RecordCount * Format.LogicalSectorSize;

            for (int allocationEntryIndex = 0; allocationEntryIndex < Format.BlockAllocationEntryCount && remainingBytes > 0; allocationEntryIndex++)
            {
                int blockIndex = ReadBlockAllocationEntry(image, directoryEntry.AllocationMapOffset, allocationEntryIndex);
                if (blockIndex < Format.FirstDataBlockIndex || blockIndex >= Format.NumberOfBlocks)
                {
                    continue;
                }

                int blockOffset = Format.GetBlockOffset(blockIndex);
                int bytesToCopy = Math.Min(Format.BlockSize, remainingBytes);
                if (blockOffset < 0 || blockOffset + bytesToCopy > image.Length)
                {
                    break;
                }

                stream.Write(image, blockOffset, bytesToCopy);
                remainingBytes -= bytesToCopy;
            }
        }

        byte[] content = stream.ToArray();
        if (content.Length <= entry.Size)
        {
            return content;
        }

        byte[] trimmed = new byte[entry.Size];
        Array.Copy(content, trimmed, trimmed.Length);
        return trimmed;
    }

    public bool WriteFile(byte[] image, PortableCpmFileEntry entry, byte[] content, out string message)
    {
        message = string.Empty;
        if (!Format.IsValidForImage(image) ||
            !TrySplitCpmFileName(entry.FileName, out string wantedName, out string wantedExtension))
        {
            message = "Write failed.";
            return false;
        }

        if (content.Length != entry.Size)
        {
            message = "The first hex editor version can only overwrite files without changing their size.";
            return false;
        }

        List<PortableCpmDirectoryEntryReference> directoryEntries = ReadMatchingDirectoryEntries(image, entry.UserArea, wantedName, wantedExtension)
            .OrderBy(directoryEntry => directoryEntry.ExtentIndex)
            .ToList();
        if (directoryEntries.Count == 0)
        {
            message = "Write failed: file entry was not found.";
            return false;
        }

        int sourceOffset = 0;
        foreach (PortableCpmDirectoryEntryReference directoryEntry in directoryEntries)
        {
            int remainingBytes = directoryEntry.RecordCount == 128
                ? Format.FileDataBytesPerDirectoryEntry
                : directoryEntry.RecordCount * Format.LogicalSectorSize;

            for (int allocationEntryIndex = 0; allocationEntryIndex < Format.BlockAllocationEntryCount && remainingBytes > 0 && sourceOffset < content.Length; allocationEntryIndex++)
            {
                int blockIndex = ReadBlockAllocationEntry(image, directoryEntry.AllocationMapOffset, allocationEntryIndex);
                if (blockIndex < Format.FirstDataBlockIndex || blockIndex >= Format.NumberOfBlocks)
                {
                    continue;
                }

                int blockOffset = Format.GetBlockOffset(blockIndex);
                int bytesToCopy = Math.Min(Format.BlockSize, Math.Min(remainingBytes, content.Length - sourceOffset));
                if (blockOffset < 0 || blockOffset + bytesToCopy > image.Length)
                {
                    message = "Write failed: file allocation points outside the disk image.";
                    return false;
                }

                Array.Copy(content, sourceOffset, image, blockOffset, bytesToCopy);
                sourceOffset += bytesToCopy;
                remainingBytes -= bytesToCopy;
            }
        }

        if (sourceOffset != content.Length)
        {
            message = "Write failed: file allocation is shorter than the file size.";
            return false;
        }

        Refresh(image);
        message = $"Updated {entry.FileName}.";
        return true;
    }

    public bool AddFile(byte[] image, string hostFileName, byte[] content, out string message)
    {
        message = string.Empty;
        if (!Format.IsValidForImage(image))
        {
            message = "Invalid UPM image format.";
            return false;
        }

        string cpmFileName = Path.GetFileName(hostFileName).ToUpperInvariant();
        if (!TrySplitCpmFileName(cpmFileName, out string name, out string extension))
        {
            message = $"{Path.GetFileName(hostFileName)} is not a valid CP/M 8.3 file name.";
            return false;
        }

        const int userArea = 0;
        if (ReadMatchingDirectoryEntries(image, userArea, name, extension).Any())
        {
            message = $"{cpmFileName} already exists.";
            return false;
        }

        int requiredBlocks = Math.Max(1, (content.Length + Format.BlockSize - 1) / Format.BlockSize);
        int requiredDirectoryEntries = Math.Max(1, (requiredBlocks + Format.BlockAllocationEntryCount - 1) / Format.BlockAllocationEntryCount);
        List<int> freeBlocks = GetFreeBlocks(image).Take(requiredBlocks).ToList();
        List<int> freeDirectoryEntryOffsets = GetFreeDirectoryEntryOffsets(image).Take(requiredDirectoryEntries).ToList();

        if (freeBlocks.Count < requiredBlocks)
        {
            message = $"{cpmFileName} does not fit: {requiredBlocks} free block(s) required.";
            return false;
        }

        if (freeDirectoryEntryOffsets.Count < requiredDirectoryEntries)
        {
            message = $"{cpmFileName} does not fit: {requiredDirectoryEntries} directory entrie(s) required.";
            return false;
        }

        WriteFileContent(image, content, freeBlocks);
        WriteDirectoryEntries(image, userArea, name, extension, content.Length, freeBlocks, freeDirectoryEntryOffsets);
        Refresh(image);
        message = $"Added {cpmFileName}.";
        return true;
    }

    private PortableCpmDiskFreeSpace CalculateFreeSpace(byte[] image)
    {
        if (!Format.IsValidForImage(image))
        {
            return new PortableCpmDiskFreeSpace(0, 0);
        }

        bool[] allocatedBlocks = GetAllocatedBlockMap(image);
        int freeBlocks = 0;
        for (int blockIndex = Format.FirstDataBlockIndex; blockIndex < allocatedBlocks.Length; blockIndex++)
        {
            if (!allocatedBlocks[blockIndex])
            {
                freeBlocks++;
            }
        }

        return new PortableCpmDiskFreeSpace(freeBlocks, freeBlocks * Format.BlockSize);
    }

    private List<PortableCpmDirectoryEntryReference> ReadMatchingDirectoryEntries(byte[] image, int userArea, string wantedName, string wantedExtension)
    {
        List<PortableCpmDirectoryEntryReference> entries = new();
        int directoryBytes = Math.Min(Format.DirectorySize, image.Length - Format.DirectoryOffset);
        for (int offset = Format.DirectoryOffset; offset + PortableCpmDiskFormat.DirectoryEntrySize <= Format.DirectoryOffset + directoryBytes; offset += PortableCpmDiskFormat.DirectoryEntrySize)
        {
            byte userNumber = image[offset];
            if (userNumber == PortableCpmDiskFormat.DeletedUserNumber || userNumber > 15 || userNumber != userArea)
            {
                continue;
            }

            string name = ReadName(image, offset + 1, 8);
            string extension = ReadName(image, offset + 9, 3);
            if (!string.Equals(name, wantedName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(extension, wantedExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            entries.Add(new PortableCpmDirectoryEntryReference(
                offset,
                image[offset + 12] + 32 * image[offset + 14],
                image[offset + 15],
                offset + 16));
        }

        return entries;
    }

    private bool[] GetAllocatedBlockMap(byte[] image)
    {
        bool[] allocatedBlocks = new bool[Format.NumberOfBlocks];
        for (int blockIndex = 0; blockIndex < Math.Min(Format.FirstDataBlockIndex, allocatedBlocks.Length); blockIndex++)
        {
            allocatedBlocks[blockIndex] = true;
        }

        int directoryBytes = Math.Min(Format.DirectorySize, image.Length - Format.DirectoryOffset);
        for (int offset = Format.DirectoryOffset; offset + PortableCpmDiskFormat.DirectoryEntrySize <= Format.DirectoryOffset + directoryBytes; offset += PortableCpmDiskFormat.DirectoryEntrySize)
        {
            byte userNumber = image[offset];
            if (userNumber == PortableCpmDiskFormat.DeletedUserNumber || userNumber > 15)
            {
                continue;
            }

            for (int allocationEntryIndex = 0; allocationEntryIndex < Format.BlockAllocationEntryCount; allocationEntryIndex++)
            {
                int blockIndex = ReadBlockAllocationEntry(image, offset + 16, allocationEntryIndex);
                if (blockIndex >= Format.FirstDataBlockIndex && blockIndex < allocatedBlocks.Length)
                {
                    allocatedBlocks[blockIndex] = true;
                }
            }
        }

        return allocatedBlocks;
    }

    private IEnumerable<int> GetFreeBlocks(byte[] image)
    {
        bool[] allocatedBlocks = GetAllocatedBlockMap(image);
        for (int blockIndex = Format.FirstDataBlockIndex; blockIndex < allocatedBlocks.Length; blockIndex++)
        {
            if (!allocatedBlocks[blockIndex])
            {
                yield return blockIndex;
            }
        }
    }

    private IEnumerable<int> GetFreeDirectoryEntryOffsets(byte[] image)
    {
        int directoryBytes = Math.Min(Format.DirectorySize, image.Length - Format.DirectoryOffset);
        for (int offset = Format.DirectoryOffset; offset + PortableCpmDiskFormat.DirectoryEntrySize <= Format.DirectoryOffset + directoryBytes; offset += PortableCpmDiskFormat.DirectoryEntrySize)
        {
            if (image[offset] == PortableCpmDiskFormat.DeletedUserNumber)
            {
                yield return offset;
            }
        }
    }

    private void WriteFileContent(byte[] image, byte[] content, IReadOnlyList<int> blocks)
    {
        int sourceOffset = 0;
        foreach (int blockIndex in blocks)
        {
            int blockOffset = Format.GetBlockOffset(blockIndex);
            if (blockOffset < 0 || blockOffset + Format.BlockSize > image.Length)
            {
                break;
            }

            Array.Fill(image, (byte)0x1a, blockOffset, Format.BlockSize);
            int bytesToCopy = Math.Min(Format.BlockSize, content.Length - sourceOffset);
            if (bytesToCopy > 0)
            {
                Array.Copy(content, sourceOffset, image, blockOffset, bytesToCopy);
                sourceOffset += bytesToCopy;
            }
        }
    }

    private void WriteDirectoryEntries(byte[] image, int userArea, string name, string extension, int contentLength, IReadOnlyList<int> blocks, IReadOnlyList<int> directoryEntryOffsets)
    {
        int blockIndex = 0;
        for (int extent = 0; extent < directoryEntryOffsets.Count; extent++)
        {
            int offset = directoryEntryOffsets[extent];
            Array.Fill(image, (byte)0, offset, PortableCpmDiskFormat.DirectoryEntrySize);
            image[offset] = (byte)userArea;
            WritePaddedName(image, offset + 1, 8, name, preserveHighBits: false);
            WritePaddedName(image, offset + 9, 3, extension, preserveHighBits: false);
            image[offset + 12] = (byte)(extent % 32);
            image[offset + 13] = 0;
            image[offset + 14] = (byte)(extent / 32);

            int extentStartByte = extent * Format.FileDataBytesPerDirectoryEntry;
            int extentBytes = Math.Max(0, Math.Min(Format.FileDataBytesPerDirectoryEntry, contentLength - extentStartByte));
            image[offset + 15] = (byte)Math.Min(128, (extentBytes + Format.LogicalSectorSize - 1) / Format.LogicalSectorSize);

            for (int allocationEntryIndex = 0; allocationEntryIndex < Format.BlockAllocationEntryCount && blockIndex < blocks.Count; allocationEntryIndex++)
            {
                WriteBlockAllocationEntry(image, offset + 16, allocationEntryIndex, blocks[blockIndex]);
                blockIndex++;
            }
        }
    }

    private static string ReadName(byte[] image, int offset, int length)
    {
        byte[] clean = new byte[length];
        for (int i = 0; i < length; i++)
        {
            clean[i] = (byte)(image[offset + i] & 0x7f);
        }

        return Encoding.ASCII.GetString(clean).TrimEnd();
    }

    private static void WritePaddedName(byte[] image, int offset, int length, string value, bool preserveHighBits)
    {
        for (int i = 0; i < length; i++)
        {
            byte highBit = preserveHighBits ? (byte)(image[offset + i] & 0x80) : (byte)0;
            byte character = i < value.Length ? (byte)value[i] : (byte)' ';
            image[offset + i] = (byte)(highBit | character);
        }
    }

    private static void SetAttributeBit(byte[] image, int offset, bool isSet)
    {
        image[offset] = isSet
            ? (byte)(image[offset] | 0x80)
            : (byte)(image[offset] & 0x7f);
    }

    private int ReadBlockAllocationEntry(byte[] image, int allocationMapOffset, int allocationEntryIndex)
    {
        if (Format.UsesWordBlockNumbers)
        {
            int offset = allocationMapOffset + allocationEntryIndex * 2;
            return image[offset] | (image[offset + 1] << 8);
        }

        return image[allocationMapOffset + allocationEntryIndex];
    }

    private void WriteBlockAllocationEntry(byte[] image, int allocationMapOffset, int allocationEntryIndex, int blockIndex)
    {
        if (Format.UsesWordBlockNumbers)
        {
            int offset = allocationMapOffset + allocationEntryIndex * 2;
            image[offset] = (byte)(blockIndex & 0xff);
            image[offset + 1] = (byte)(blockIndex >> 8);
            return;
        }

        image[allocationMapOffset + allocationEntryIndex] = (byte)blockIndex;
    }

    private static bool TrySplitCpmFileName(string fileName, out string name, out string extension)
    {
        string[] parts = fileName.Split('.');
        if (parts.Length is < 1 or > 2)
        {
            name = string.Empty;
            extension = string.Empty;
            return false;
        }

        name = parts[0].Trim().ToUpperInvariant();
        extension = parts.Length == 2 ? parts[1].Trim().ToUpperInvariant() : string.Empty;
        return name.Length is > 0 and <= 8 && extension.Length <= 3;
    }

    private static string GetFileKey(int userArea, string fileName)
    {
        return $"{userArea}:{fileName}";
    }

    private sealed class PortableCpmFileBuilder
    {
        private readonly byte _extension1;
        private readonly byte _extension2;
        private readonly byte _extension3;

        public PortableCpmFileBuilder(string fileName, int userArea, byte extension1, byte extension2, byte extension3)
        {
            FileName = fileName;
            UserArea = userArea;
            _extension1 = extension1;
            _extension2 = extension2;
            _extension3 = extension3;
        }

        public string FileName { get; }
        public int UserArea { get; }
        public int Size { get; set; }

        public PortableCpmFileEntry ToEntry()
        {
            return new PortableCpmFileEntry(
                FileName,
                UserArea,
                Size,
                (_extension1 & 0x80) != 0,
                (_extension2 & 0x80) != 0,
                (_extension3 & 0x80) != 0);
        }
    }

    private sealed record PortableCpmDirectoryEntryReference(
        int Offset,
        int ExtentIndex,
        int RecordCount,
        int AllocationMapOffset);
}

public sealed record PortableCpmFileEntry(
    string FileName,
    int UserArea,
    int Size,
    bool ReadOnly,
    bool Hidden,
    bool Archive)
{
    public string Attributes => $"{(ReadOnly ? "R" : "-")}{(Hidden ? "H" : "-")}{(Archive ? "A" : "-")}";
}

public sealed record PortableCpmDiskFreeSpace(int Blocks, int Bytes);
