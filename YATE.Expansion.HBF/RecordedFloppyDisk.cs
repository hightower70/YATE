using System.Runtime.InteropServices;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.HBF;

/// <summary>
/// A disk of the host, as the card sees it. When the machine goes through its past, it gets the sectors it has read then,
/// and writes nothing. Going back does not undo what was written to the disk, as with a real one.
/// </summary>
internal sealed class RecordedFloppyDisk : IFloppyDiskImageProvider, IPortableTvcState
{
    private readonly IFloppyDiskImageProvider _disk;
    private readonly Func<byte[]> _findGeometryChange;
    private readonly int[] _geometry; // tracks, sectors, sides and the sector length

    public RecordedFloppyDisk(IFloppyDiskImageProvider disk)
    {
        _disk = disk;
        _geometry = Describe(disk.Geometry);
        _findGeometryChange = FindGeometryChange;
    }

    /// <summary>Set it while the card is installed.</summary>
    public PortableTvcHostInput? HostInput { get; set; }

    /// <summary>The user does not let the TVC write to the disk.</summary>
    public bool IsProtected { get; set; }

    /// <summary>For the menu: whether the host has the disk, and whether it can be written at all.</summary>
    public bool IsAvailable => _disk.IsDiskPresent;
    public bool IsWritable => !_disk.IsReadOnly;

    public int SectorSize => Geometry.SectorLength;
    public int TotalSectorCount => _disk.TotalSectorCount;
    public bool IsDirty => _disk.IsDirty;
    public bool IsDiskPresent => Ask(() => _disk.IsDiskPresent, expected: true);
    public bool IsReadOnly => Ask(() => IsProtected || _disk.IsReadOnly, expected: false);

    /// <summary>The user can replace the image in the disk editor by one of another kind.</summary>
    public FloppyDiskGeometry Geometry
    {
        get
        {
            byte[] change = HostInput?.Read(_findGeometryChange) ?? _findGeometryChange();
            if (change.Length > 0)
            {
                MemoryMarshal.Cast<byte, int>(change).CopyTo(_geometry);
            }

            return new FloppyDiskGeometry(_geometry[0], _geometry[1], _geometry[2], _geometry[3]);
        }
    }

    public void ReadSector(int linearSectorIndex, byte[] buffer)
    {
        byte[] sector = HostInput?.Read(Read) ?? Read();
        sector.CopyTo(buffer, 0);

        byte[] Read()
        {
            byte[] copy = (byte[])buffer.Clone();
            _disk.ReadSector(linearSectorIndex, copy);

            return copy;
        }
    }

    public void WriteSector(int linearSectorIndex, byte[] buffer)
    {
        _ = HostInput?.Read(Write) ?? Write();

        byte[] Write()
        {
            _disk.WriteSector(linearSectorIndex, buffer);

            return [];
        }
    }

    public void SyncState(StateArchive archive) => archive.Sync(_geometry);

    public void Dispose() => _disk.Dispose();

    private bool Ask(Func<bool> ask, bool expected)
    {
        return (HostInput?.Read(Answer, (byte)(expected ? 1 : 0)) ?? Answer()) != 0;

        byte Answer() => (byte)(ask() ? 1 : 0);
    }

    private byte[] FindGeometryChange()
    {
        int[] geometry = Describe(_disk.Geometry);

        return geometry.AsSpan().SequenceEqual(_geometry) ? [] : MemoryMarshal.AsBytes(geometry.AsSpan()).ToArray();
    }

    private static int[] Describe(FloppyDiskGeometry geometry) =>
        [geometry.NumberOfTracks, geometry.SectorPerTrack, geometry.NumberOfSides, geometry.SectorLength];
}
