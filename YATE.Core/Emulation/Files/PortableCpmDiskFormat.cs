namespace YATE.Core.Emulation.Files;

public sealed record PortableCpmDiskFormat
{
    public const int DirectoryEntrySize = 32;
    public const int DirectoryAllocationMapLength = 16;
    public const byte DeletedUserNumber = 0xe5;

    public int LogicalSectorSize { get; init; } = 128;
    public int TotalSectorCount { get; init; }
    public int ReservedSectorCount { get; init; }
    public int DirectoryEntryCount { get; init; } = 128;
    public int BlockSize { get; init; } = 2048;

    public int DiskSize => TotalSectorCount * LogicalSectorSize;
    public int DirectoryOffset => ReservedSectorCount * LogicalSectorSize;
    public int DirectorySize => DirectoryEntryCount * DirectoryEntrySize;
    public int DataAreaOffset => DirectoryOffset + DirectorySize;
    public int NumberOfBlocks => (DiskSize - DirectoryOffset) / BlockSize;
    public int FirstDataBlockIndex => DirectorySize / BlockSize;
    public bool UsesWordBlockNumbers => NumberOfBlocks > 255;
    public int BlockAllocationEntryCount => UsesWordBlockNumbers ? DirectoryAllocationMapLength / 2 : DirectoryAllocationMapLength;
    public int FileDataBytesPerDirectoryEntry => BlockAllocationEntryCount * BlockSize;
    public int FileDataSectorsPerDirectoryEntry => FileDataBytesPerDirectoryEntry / LogicalSectorSize;

    public static PortableCpmDiskFormat Cpm720K { get; } = new()
    {
        LogicalSectorSize = 128,
        TotalSectorCount = 80 * 2 * 9 * 512 / 128,
        ReservedSectorCount = 2 * 2 * 9 * 512 / 128,
        DirectoryEntryCount = 128,
        BlockSize = 2048
    };

    public static PortableCpmDiskFormat Cpm360K { get; } = new()
    {
        LogicalSectorSize = 128,
        TotalSectorCount = 40 * 2 * 9 * 512 / 128,
        ReservedSectorCount = 2 * 2 * 9 * 512 / 128,
        DirectoryEntryCount = 128,
        BlockSize = 2048
    };

    public static PortableCpmDiskFormat Detect(byte[] image)
    {
        if (TryAutoDetect(image, out PortableCpmDiskFormat detectedFormat))
        {
            return detectedFormat;
        }

        if (image.Length == Cpm720K.DiskSize)
        {
            return Cpm720K;
        }

        if (image.Length == Cpm360K.DiskSize)
        {
            return Cpm360K;
        }

        int logicalSectorSize = 128;
        int totalSectors = image.Length / logicalSectorSize;
        int reservedSectors = image.Length >= Cpm720K.DiskSize ? Cpm720K.ReservedSectorCount : Math.Min(Cpm720K.ReservedSectorCount, totalSectors);

        return Cpm720K with
        {
            TotalSectorCount = totalSectors,
            ReservedSectorCount = reservedSectors
        };
    }

    [Obsolete("Use Cpm720K.")]
    public static PortableCpmDiskFormat Upm720K => Cpm720K;

    [Obsolete("Use Cpm360K.")]
    public static PortableCpmDiskFormat Upm360K => Cpm360K;

    public static bool TryAutoDetect(byte[] image, out PortableCpmDiskFormat format)
    {
        if (TryAutoDetect(image, out CpmDiskFormatDetectionResult result))
        {
            format = result.Format;
            return true;
        }

        format = DetectBySize(image);
        return false;
    }

    public static bool TryAutoDetect(byte[] image, out CpmDiskFormatDetectionResult result)
    {
        result = new CpmDiskFormatDetectionResult(DetectBySize(image), 0, 0, 0, 0);
        if (image.Length == 0 || IsBlankImage(image))
        {
            return false;
        }

        PortableCpmDiskFormat[] candidates = BuildAutoDetectCandidates(image);
        CpmDiskFormatDetectionResult bestResult = null;

        foreach (PortableCpmDiskFormat candidate in candidates)
        {
            if (!candidate.IsValidForImage(image))
            {
                continue;
            }

            CpmDiskFormatDetectionResult candidateResult = ScoreDirectoryLayout(image, candidate);
            if (bestResult is null || IsBetterDetection(candidateResult, bestResult))
            {
                bestResult = candidateResult;
            }
        }

        if (bestResult is null || !bestResult.IsPlausible)
        {
            return false;
        }

        result = bestResult;
        return true;
    }

    public bool IsValidForImage(byte[] image)
    {
        return LogicalSectorSize > 0 &&
               TotalSectorCount > 0 &&
               ReservedSectorCount >= 0 &&
               DirectoryEntryCount > 0 &&
               BlockSize > 0 &&
               DiskSize <= image.Length &&
               DirectoryOffset >= 0 &&
               DirectoryOffset < image.Length &&
               DirectoryOffset + DirectorySize <= image.Length;
    }

    public byte[] CreateEmptyImage()
    {
        byte[] image = new byte[DiskSize];
        Array.Fill(image, DeletedUserNumber);
        return image;
    }

    public int GetBlockOffset(int blockIndex)
    {
        return DirectoryOffset + BlockSize * blockIndex;
    }

    private static PortableCpmDiskFormat DetectBySize(byte[] image)
    {
        if (image.Length == Cpm720K.DiskSize)
        {
            return Cpm720K;
        }

        if (image.Length == Cpm360K.DiskSize)
        {
            return Cpm360K;
        }

        int logicalSectorSize = 128;
        int totalSectors = image.Length / logicalSectorSize;
        int reservedSectors = image.Length >= Cpm720K.DiskSize ? Cpm720K.ReservedSectorCount : Math.Min(Cpm720K.ReservedSectorCount, totalSectors);

        return Cpm720K with
        {
            TotalSectorCount = totalSectors,
            ReservedSectorCount = reservedSectors
        };
    }

    private static PortableCpmDiskFormat[] BuildAutoDetectCandidates(byte[] image)
    {
        int totalSectors = image.Length / 128;
        int maximumReservedSectors = Math.Min(totalSectors - 1, 256);
        int[] commonReservedSectors = [0, Cpm360K.ReservedSectorCount, Cpm720K.ReservedSectorCount, 18, 36, 72];
        int[] reservedSectors = Enumerable.Range(0, Math.Max(0, maximumReservedSectors + 1))
            .Concat(commonReservedSectors)
            .Distinct()
            .ToArray();
        int[] directoryEntries = [32, 64, 128, 256, 512];
        int[] blockSizes = [1024, 2048, 4096];

        return reservedSectors
            .Distinct()
            .SelectMany(reserved => directoryEntries, (reserved, entries) => new { reserved, entries })
            .SelectMany(value => blockSizes, (value, blockSize) => new PortableCpmDiskFormat
            {
                LogicalSectorSize = 128,
                TotalSectorCount = totalSectors,
                ReservedSectorCount = value.reserved,
                DirectoryEntryCount = value.entries,
                BlockSize = blockSize
            })
            .ToArray();
    }

    private static bool IsBlankImage(byte[] image)
    {
        return image.All(value => value is 0x00 or DeletedUserNumber);
    }

    private static CpmDiskFormatDetectionResult ScoreDirectoryLayout(byte[] image, PortableCpmDiskFormat format)
    {
        int score = 0;
        int activeEntries = 0;
        int invalidEntries = 0;
        int validAllocationReferences = 0;
        int invalidAllocationReferences = 0;
        int lastActiveEntryIndex = -1;
        int directoryEnd = Math.Min(format.DirectoryOffset + format.DirectorySize, image.Length);

        if (format.DirectorySize % format.BlockSize != 0 ||
            (format.DiskSize - format.DirectoryOffset) % format.BlockSize != 0 ||
            format.FirstDataBlockIndex >= format.NumberOfBlocks)
        {
            return new CpmDiskFormatDetectionResult(format, int.MinValue, 0, 0, 0);
        }

        for (int offset = format.DirectoryOffset; offset + DirectoryEntrySize <= directoryEnd; offset += DirectoryEntrySize)
        {
            byte userNumber = image[offset];
            if (userNumber == DeletedUserNumber)
            {
                continue;
            }

            if (!TryScoreDirectoryEntry(image, format, offset, out int entryScore, out int entryValidAllocations, out int entryInvalidAllocations))
            {
                invalidEntries++;
                score -= 40;
                continue;
            }

            activeEntries++;
            validAllocationReferences += entryValidAllocations;
            invalidAllocationReferences += entryInvalidAllocations;
            lastActiveEntryIndex = (offset - format.DirectoryOffset) / DirectoryEntrySize;
            score += entryScore;
        }

        if (activeEntries == 0)
        {
            return new CpmDiskFormatDetectionResult(format, invalidEntries == 0 ? 1 : -20, 0, invalidEntries, 0);
        }

        score += activeEntries * 100;
        score += validAllocationReferences * 8;
        score -= invalidAllocationReferences * 35;
        score -= invalidEntries * 80;
        score -= Math.Abs(format.DirectoryEntryCount - GetPreferredDirectoryEntryCount(image)) / 8;

        if (lastActiveEntryIndex >= 0 && lastActiveEntryIndex >= format.DirectoryEntryCount)
        {
            score -= 1000;
        }

        return new CpmDiskFormatDetectionResult(format, score, activeEntries, invalidEntries, validAllocationReferences);
    }

    private static bool TryScoreDirectoryEntry(
        byte[] image,
        PortableCpmDiskFormat format,
        int offset,
        out int score,
        out int validAllocationReferences,
        out int invalidAllocationReferences)
    {
        score = 0;
        validAllocationReferences = 0;
        invalidAllocationReferences = 0;

        byte userNumber = image[offset];
        if (userNumber > 15 ||
            !IsPlausibleName(image, offset + 1, 8, requireAnyCharacter: true) ||
            !IsPlausibleName(image, offset + 9, 3, requireAnyCharacter: false) ||
            image[offset + 12] > 31 ||
            image[offset + 15] > 128)
        {
            return false;
        }

        score = 40;
        if (image[offset + 13] != 0)
        {
            score -= 5;
        }

        int nonZeroAllocationReferences = 0;
        for (int allocationEntryIndex = 0; allocationEntryIndex < format.BlockAllocationEntryCount; allocationEntryIndex++)
        {
            int blockIndex = ReadBlockAllocationEntry(image, format, offset + 16, allocationEntryIndex);
            if (blockIndex == 0)
            {
                continue;
            }

            nonZeroAllocationReferences++;
            if (blockIndex >= format.FirstDataBlockIndex && blockIndex < format.NumberOfBlocks)
            {
                validAllocationReferences++;
            }
            else
            {
                invalidAllocationReferences++;
            }
        }

        if (image[offset + 15] > 0 && nonZeroAllocationReferences == 0)
        {
            score -= 60;
        }

        return invalidAllocationReferences == 0 || validAllocationReferences > invalidAllocationReferences;
    }

    private static bool IsBetterDetection(CpmDiskFormatDetectionResult candidate, CpmDiskFormatDetectionResult current)
    {
        if (candidate.Score != current.Score)
        {
            return candidate.Score > current.Score;
        }

        bool candidateStandard = IsStandardFormat(candidate.Format);
        bool currentStandard = IsStandardFormat(current.Format);
        if (candidateStandard != currentStandard)
        {
            return candidateStandard;
        }

        if (candidate.ActiveDirectoryEntryCount != current.ActiveDirectoryEntryCount)
        {
            return candidate.ActiveDirectoryEntryCount > current.ActiveDirectoryEntryCount;
        }

        if (candidate.InvalidDirectoryEntryCount != current.InvalidDirectoryEntryCount)
        {
            return candidate.InvalidDirectoryEntryCount < current.InvalidDirectoryEntryCount;
        }

        int preferredDirectoryEntryCount = GetPreferredDirectoryEntryCount(candidate.Format.DiskSize);
        int candidateDistance = Math.Abs(candidate.Format.DirectoryEntryCount - preferredDirectoryEntryCount);
        int currentDistance = Math.Abs(current.Format.DirectoryEntryCount - preferredDirectoryEntryCount);
        if (candidateDistance != currentDistance)
        {
            return candidateDistance < currentDistance;
        }

        return candidate.Format.ReservedSectorCount < current.Format.ReservedSectorCount;
    }

    private static bool IsPlausibleName(byte[] image, int offset, int length, bool requireAnyCharacter)
    {
        bool hasCharacter = false;
        for (int i = 0; i < length; i++)
        {
            byte value = (byte)(image[offset + i] & 0x7f);
            if (value == ' ')
            {
                continue;
            }

            if (value <= ' ' || value >= 0x7f || "<>.,;:=?*[]".Contains((char)value))
            {
                return false;
            }

            hasCharacter = true;
        }

        return !requireAnyCharacter || hasCharacter;
    }

    private static int ReadBlockAllocationEntry(byte[] image, PortableCpmDiskFormat format, int allocationMapOffset, int allocationEntryIndex)
    {
        if (format.UsesWordBlockNumbers)
        {
            int offset = allocationMapOffset + allocationEntryIndex * 2;
            return image[offset] | (image[offset + 1] << 8);
        }

        return image[allocationMapOffset + allocationEntryIndex];
    }

    private static bool IsStandardFormat(PortableCpmDiskFormat format)
    {
        return IsSameFormat(format, Cpm720K) || IsSameFormat(format, Cpm360K);
    }

    private static bool IsSameFormat(PortableCpmDiskFormat left, PortableCpmDiskFormat right)
    {
        return left.LogicalSectorSize == right.LogicalSectorSize &&
               left.TotalSectorCount == right.TotalSectorCount &&
               left.ReservedSectorCount == right.ReservedSectorCount &&
               left.DirectoryEntryCount == right.DirectoryEntryCount &&
               left.BlockSize == right.BlockSize;
    }

    private static int GetPreferredDirectoryEntryCount(byte[] image)
    {
        return GetPreferredDirectoryEntryCount(image.Length);
    }

    private static int GetPreferredDirectoryEntryCount(int imageSize)
    {
        return imageSize == Cpm720K.DiskSize || imageSize == Cpm360K.DiskSize ? 128 : 128;
    }
}

public sealed record CpmDiskFormatDetectionResult(
    PortableCpmDiskFormat Format,
    int Score,
    int ActiveDirectoryEntryCount,
    int InvalidDirectoryEntryCount,
    int AllocationReferenceCount)
{
    public bool IsPlausible => ActiveDirectoryEntryCount > 0 && Score > 0 && InvalidDirectoryEntryCount <= Math.Max(4, ActiveDirectoryEntryCount / 2);
}
