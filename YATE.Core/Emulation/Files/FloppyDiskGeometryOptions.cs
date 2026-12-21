namespace YATE.Core.Emulation.Files;

public sealed class FloppyDiskGeometryOptions
{
    public static FloppyDiskGeometryOptions Auto { get; } = new();

    public bool UseManualGeometry { get; init; }
    public int Tracks { get; init; } = 80;
    public int SectorsPerTrack { get; init; } = 9;
    public int Sides { get; init; } = 2;
    public int SectorSize { get; init; } = 512;

    public FloppyDiskGeometry ToGeometry()
    {
        return new FloppyDiskGeometry(Tracks, SectorsPerTrack, Sides, SectorSize);
    }
}
