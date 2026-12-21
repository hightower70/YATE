namespace YATE.Core.Emulation.Files;

public static class FloppyDiskGeometryDetector
{
    public static FloppyDiskGeometry Detect(byte[] image, FloppyDiskGeometryOptions geometryOptions = null)
    {
        if (geometryOptions != null && geometryOptions.UseManualGeometry)
        {
            return geometryOptions.ToGeometry();
        }

        if (TryDetectFat12(image, out FloppyDiskGeometry geometry))
        {
            return geometry;
        }

        return new FloppyDiskGeometry(image.Length);
    }

    public static bool TryDetectFat12(byte[] image, out FloppyDiskGeometry geometry)
    {
        if (image.Length >= 512 && IsValidFat12BootSector(image))
        {
            geometry = new FloppyDiskGeometry(image[21]);
            return true;
        }

        geometry = null;
        return false;
    }

    private static bool IsValidFat12BootSector(byte[] buffer)
    {
        ushort bytesPerSector = ReadUInt16(buffer, 11);
        byte sectorsPerCluster = buffer[13];
        ushort reservedSectors = ReadUInt16(buffer, 14);
        byte numberOfFatTables = buffer[16];
        ushort numberOfSectors = ReadUInt16(buffer, 19);
        byte mediaType = buffer[21];
        ushort sectorsPerTrack = ReadUInt16(buffer, 24);
        ushort numberOfHeads = ReadUInt16(buffer, 26);
        ushort hiddenSectors = ReadUInt16(buffer, 28);

        if ((bytesPerSector != 512 && bytesPerSector != 1024 && bytesPerSector != 2048 && bytesPerSector != 4096) ||
            (sectorsPerCluster != 1 && sectorsPerCluster != 2 && sectorsPerCluster != 4 && sectorsPerCluster != 8 &&
             sectorsPerCluster != 16 && sectorsPerCluster != 32 && sectorsPerCluster != 64 && sectorsPerCluster != 128) ||
            reservedSectors != 1 ||
            numberOfFatTables != 2 ||
            (sectorsPerTrack != 8 && sectorsPerTrack != 9) ||
            (numberOfHeads != 1 && numberOfHeads != 2) ||
            hiddenSectors != 0)
        {
            return false;
        }

        int expectedSectors = mediaType switch
        {
            0xf8 => numberOfHeads == 1 && sectorsPerTrack == 9 ? 80 * 9 * 1 : 0,
            0xf9 => numberOfHeads == 2 && sectorsPerTrack == 9 ? 80 * 9 * 2 : 0,
            0xfa => numberOfHeads == 1 && sectorsPerTrack == 8 ? 80 * 8 * 1 : 0,
            0xfb => numberOfHeads == 2 && sectorsPerTrack == 8 ? 80 * 8 * 2 : 0,
            0xfc => numberOfHeads == 1 && sectorsPerTrack == 9 ? 40 * 9 * 1 : 0,
            0xfd => numberOfHeads == 2 && sectorsPerTrack == 9 ? 40 * 9 * 2 : 0,
            0xfe => numberOfHeads == 1 && sectorsPerTrack == 8 ? 40 * 8 * 1 : 0,
            0xff => numberOfHeads == 2 && sectorsPerTrack == 8 ? 40 * 8 * 2 : 0,
            _ => 0
        };

        return expectedSectors == numberOfSectors;
    }

    private static ushort ReadUInt16(byte[] buffer, int offset)
    {
        return (ushort)(buffer[offset] | (buffer[offset + 1] << 8));
    }
}
