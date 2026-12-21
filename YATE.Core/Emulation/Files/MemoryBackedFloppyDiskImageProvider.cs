namespace YATE.Core.Emulation.Files;

public sealed class MemoryBackedFloppyDiskImageProvider : IFloppyDiskImageProvider
{
    private readonly byte[] _image;
    private readonly FloppyDiskGeometry _geometry;
    private bool _isDirty;

    public MemoryBackedFloppyDiskImageProvider(byte[] image, FloppyDiskGeometry geometry, bool isReadOnly = false)
    {
        _image = image;
        _geometry = geometry;
        IsReadOnly = isReadOnly;
    }

    public int SectorSize => _geometry.SectorLength;
    public int TotalSectorCount => _geometry.NumberOfTracks * _geometry.NumberOfSides * _geometry.SectorPerTrack;
    public FloppyDiskGeometry Geometry => _geometry;
    public bool IsDiskPresent => _image.Length > 0;
    public bool IsReadOnly { get; }
    public bool IsDirty => _isDirty;
    public ReadOnlyMemory<byte> Image => _image;

    public void ReadSector(int linearSectorIndex, byte[] buffer)
    {
        int offset = linearSectorIndex * _geometry.SectorLength;
        if (offset < 0 || offset >= _image.Length)
        {
            Array.Clear(buffer, 0, buffer.Length);
            return;
        }

        int length = Math.Min(buffer.Length, _image.Length - offset);
        Array.Copy(_image, offset, buffer, 0, length);
        if (length < buffer.Length)
        {
            Array.Clear(buffer, length, buffer.Length - length);
        }
    }

    public void WriteSector(int linearSectorIndex, byte[] buffer)
    {
        if (IsReadOnly)
        {
            return;
        }

        int offset = linearSectorIndex * _geometry.SectorLength;
        if (offset < 0 || offset >= _image.Length)
        {
            return;
        }

        Array.Copy(buffer, 0, _image, offset, Math.Min(buffer.Length, _image.Length - offset));
        _isDirty = true;
    }

    public void MarkClean()
    {
        _isDirty = false;
    }

    public void MarkDirty()
    {
        if (!IsReadOnly)
        {
            _isDirty = true;
        }
    }

    public byte[] ToArray()
    {
        byte[] copy = new byte[_image.Length];
        Array.Copy(_image, copy, copy.Length);
        return copy;
    }

    public void Dispose()
    {
    }
}
