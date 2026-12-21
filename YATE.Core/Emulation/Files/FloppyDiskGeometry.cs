namespace YATE.Core.Emulation.Files;

public class FloppyDiskGeometry
{
    public int NumberOfTracks { get; set; }
    public int SectorPerTrack { get; set; }
    public int NumberOfSides { get; set; }
    public int SectorLength { get; set; }

    public int DiskSizeInBytes => NumberOfTracks * SectorPerTrack * NumberOfSides * SectorLength;

    public FloppyDiskGeometry(int numberOfTracks, int sectorsPerTrack, int numberOfSides, int sectorLength = 512)
    {
        NumberOfTracks = numberOfTracks;
        SectorPerTrack = sectorsPerTrack;
        NumberOfSides = numberOfSides;
        SectorLength = sectorLength;
    }

    public FloppyDiskGeometry(int totalSizeInBytes)
    {
        SectorLength = 512;
        SectorPerTrack = 9;
        NumberOfSides = 2;

        int sectorCount = totalSizeInBytes / SectorLength;
        NumberOfTracks = sectorCount / NumberOfSides / SectorPerTrack;
    }

    public FloppyDiskGeometry()
    {
        NumberOfTracks = 80;
        SectorPerTrack = 9;
        NumberOfSides = 2;
        SectorLength = 512;
    }

    public FloppyDiskGeometry(byte mediaDescriptor)
    {
        switch (mediaDescriptor)
        {
            case 0xf8:
                NumberOfTracks = 80;
                SectorPerTrack = 9;
                NumberOfSides = 1;
                break;
            case 0xf9:
                NumberOfTracks = 80;
                SectorPerTrack = 9;
                NumberOfSides = 2;
                break;
            case 0xfa:
                NumberOfTracks = 80;
                SectorPerTrack = 8;
                NumberOfSides = 1;
                break;
            case 0xfb:
                NumberOfTracks = 80;
                SectorPerTrack = 8;
                NumberOfSides = 2;
                break;
            case 0xfc:
                NumberOfTracks = 40;
                SectorPerTrack = 9;
                NumberOfSides = 1;
                break;
            case 0xfd:
                NumberOfTracks = 40;
                SectorPerTrack = 9;
                NumberOfSides = 2;
                break;
            case 0xfe:
                NumberOfTracks = 40;
                SectorPerTrack = 8;
                NumberOfSides = 1;
                break;
            case 0xff:
                NumberOfTracks = 40;
                SectorPerTrack = 8;
                NumberOfSides = 2;
                break;
        }

        SectorLength = 512;
    }
}
