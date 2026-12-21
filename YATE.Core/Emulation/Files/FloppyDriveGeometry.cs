namespace YATE.Core.Emulation.Files;

public class FloppyDriveGeometry
{
    public int NumberOfTracks { get; set; }
    public int NumberOfSides { get; set; }

    public FloppyDriveGeometry(int numberOfTracks, int numberOfSides)
    {
        NumberOfTracks = numberOfTracks;
        NumberOfSides = numberOfSides;
    }
}
