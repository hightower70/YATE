namespace YATE.Core.Emulation.Files;

public interface IFloppyDiskImageProvider : IDisposable
{
    int SectorSize { get; }
    int TotalSectorCount { get; }
    FloppyDiskGeometry Geometry { get; }
    bool IsDiskPresent { get; }
    bool IsReadOnly { get; }
    bool IsDirty { get; }
    void ReadSector(int linearSectorIndex, byte[] buffer);
    void WriteSector(int linearSectorIndex, byte[] buffer);
}
