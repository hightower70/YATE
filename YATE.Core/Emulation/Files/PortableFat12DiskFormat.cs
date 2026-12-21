namespace YATE.Core.Emulation.Files;

public sealed class PortableFat12DiskFormat
{
    private const int TvcVolumeMarkerOffset = 0x40;
    private const int TvcDiskCleanFlagOffset = 0x46;
    private const int TvcDiskIdOffset = 0x47;

    public static PortableFat12DiskFormat Fat720K { get; } = new(
        "720K FAT12 disk image (80 tracks, 2 sides, 9 sectors/track)",
        new FloppyDiskGeometry(80, 9, 2, 512),
        2,
        1,
        2,
        112,
        0xf9,
        3);

    public static PortableFat12DiskFormat Fat360K { get; } = new(
        "360K FAT12 disk image (40 tracks, 2 sides, 9 sectors/track)",
        new FloppyDiskGeometry(40, 9, 2, 512),
        2,
        1,
        2,
        112,
        0xfd,
        2);

    private PortableFat12DiskFormat(
        string displayName,
        FloppyDiskGeometry geometry,
        byte sectorsPerCluster,
        ushort reservedSectors,
        byte fatCount,
        ushort rootEntries,
        byte mediaDescriptor,
        ushort sectorsPerFat)
    {
        DisplayName = displayName;
        Geometry = geometry;
        SectorsPerCluster = sectorsPerCluster;
        ReservedSectors = reservedSectors;
        FatCount = fatCount;
        RootEntries = rootEntries;
        MediaDescriptor = mediaDescriptor;
        SectorsPerFat = sectorsPerFat;
    }

    public string DisplayName { get; }
    public FloppyDiskGeometry Geometry { get; }
    public byte SectorsPerCluster { get; }
    public ushort ReservedSectors { get; }
    public byte FatCount { get; }
    public ushort RootEntries { get; }
    public byte MediaDescriptor { get; }
    public ushort SectorsPerFat { get; }
    public ushort TotalSectors => checked((ushort)(Geometry.DiskSizeInBytes / Geometry.SectorLength));

    public byte[] CreateEmptyImage()
    {
        byte[] image = new byte[Geometry.DiskSizeInBytes];

        image[0] = 0xeb;
        image[1] = 0x3c;
        image[2] = 0x90;
        WriteAscii(image, 3, "YATE    ", 8);
        WriteUInt16(image, 11, checked((ushort)Geometry.SectorLength));
        image[13] = SectorsPerCluster;
        WriteUInt16(image, 14, ReservedSectors);
        image[16] = FatCount;
        WriteUInt16(image, 17, RootEntries);
        WriteUInt16(image, 19, TotalSectors);
        image[21] = MediaDescriptor;
        WriteUInt16(image, 22, SectorsPerFat);
        WriteUInt16(image, 24, checked((ushort)Geometry.SectorPerTrack));
        WriteUInt16(image, 26, checked((ushort)Geometry.NumberOfSides));
        WriteAscii(image, TvcVolumeMarkerOffset, "VOL-ID", 6);
        image[TvcDiskCleanFlagOffset] = 0;
        WriteUInt32(image, TvcDiskIdOffset, CreateDiskChangeId());
        image[510] = 0x55;
        image[511] = 0xaa;

        for (int fatIndex = 0; fatIndex < FatCount; fatIndex++)
        {
            int fatOffset = (ReservedSectors + fatIndex * SectorsPerFat) * Geometry.SectorLength;
            image[fatOffset] = MediaDescriptor;
            image[fatOffset + 1] = 0xff;
            image[fatOffset + 2] = 0xff;
        }

        return image;
    }

    private static void WriteAscii(byte[] image, int offset, string value, int length)
    {
        for (int index = 0; index < length; index++)
        {
            image[offset + index] = index < value.Length ? (byte)value[index] : (byte)0x20;
        }
    }

    private static void WriteUInt16(byte[] image, int offset, ushort value)
    {
        image[offset] = (byte)(value & 0xff);
        image[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteUInt32(byte[] image, int offset, uint value)
    {
        image[offset] = (byte)(value & 0xff);
        image[offset + 1] = (byte)((value >> 8) & 0xff);
        image[offset + 2] = (byte)((value >> 16) & 0xff);
        image[offset + 3] = (byte)((value >> 24) & 0xff);
    }

    private static uint CreateDiskChangeId()
    {
        Span<byte> bytes = stackalloc byte[4];
        Random.Shared.NextBytes(bytes);
        uint value = BitConverter.ToUInt32(bytes);
        return value == 0 ? 1 : value;
    }
}
