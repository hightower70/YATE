namespace YATE.Core.Emulation.Files;

public sealed class FileBackedFloppyDiskImageProvider : IFloppyDiskImageProvider
{
    private readonly Func<string, FileMode, FileAccess, FileShare, Stream> _openFile;
    private readonly FloppyDiskGeometryOptions _geometryOptions;
    private Stream _diskImage;
    private FloppyDiskGeometry _geometry;
    private bool _isDirty;

    public FileBackedFloppyDiskImageProvider(
        string path,
        Func<string, FileMode, FileAccess, FileShare, Stream> openFile,
        FloppyDiskGeometryOptions geometryOptions = null)
    {
        _openFile = openFile;
        _geometryOptions = geometryOptions ?? FloppyDiskGeometryOptions.Auto;
        Open(path);
    }

    public int TotalSectorCount => _geometry is null
        ? 0
        : _geometry.NumberOfTracks * _geometry.NumberOfSides * _geometry.SectorPerTrack;

    public int SectorSize => Geometry.SectorLength;
    public FloppyDiskGeometry Geometry => _geometry ?? new FloppyDiskGeometry();
    public bool IsDiskPresent => _diskImage is not null;
    public bool IsReadOnly => _diskImage is { CanWrite: false };
    public bool IsDirty => _isDirty;

    public void ReadSector(int linearSectorIndex, byte[] buffer)
    {
        if (_diskImage is null || _geometry is null)
        {
            return;
        }

        _diskImage.Seek(linearSectorIndex * _geometry.SectorLength, SeekOrigin.Begin);
        ReadFully(_diskImage, buffer);
    }

    public void WriteSector(int linearSectorIndex, byte[] buffer)
    {
        if (_diskImage is null || _geometry is null || IsReadOnly)
        {
            return;
        }

        _diskImage.Seek(linearSectorIndex * _geometry.SectorLength, SeekOrigin.Begin);
        _diskImage.Write(buffer, 0, buffer.Length);
        _diskImage.Flush();
        _isDirty = false;
    }

    public void Dispose()
    {
        _diskImage?.Dispose();
        _diskImage = null;
        _geometry = null;
        _isDirty = false;
    }

    private void Open(string path)
    {
        Dispose();

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            _diskImage = OpenImage(path);
            _isDirty = false;
            if (_diskImage.Length == 0)
            {
                _geometry = new FloppyDiskGeometry();
                byte[] sector = new byte[_geometry.SectorLength];
                Array.Fill<byte>(sector, 0xe5);
                for (int i = 0; i < TotalSectorCount; i++)
                {
                    _diskImage.Write(sector, 0, sector.Length);
                }

                _diskImage.Flush();
                _diskImage.Seek(0, SeekOrigin.Begin);
            }
            else
            {
                byte[] imageHeader = ReadHeader(_diskImage);
                if (_geometryOptions.UseManualGeometry)
                {
                    _geometry = _geometryOptions.ToGeometry();
                }
                else if (FloppyDiskGeometryDetector.TryDetectFat12(imageHeader, out FloppyDiskGeometry detectedGeometry))
                {
                    _geometry = detectedGeometry;
                }
                else
                {
                    _geometry = new FloppyDiskGeometry((int)_diskImage.Length);
                }
            }
        }
        catch
        {
            Dispose();
        }
    }

    private Stream OpenImage(string path)
    {
        try
        {
            return _openFile(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (UnauthorizedAccessException)
        {
            return _openFile(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // a file that must not be changed
        }
    }

    private static byte[] ReadHeader(Stream stream)
    {
        long length = stream.Length;
        byte[] header = new byte[Math.Min(512, (int)length)];
        if (header.Length > 0)
        {
            ReadFully(stream, header);
            stream.Seek(0, SeekOrigin.Begin);
        }

        return header;
    }

    private static void ReadFully(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0)
            {
                Array.Clear(buffer, offset, buffer.Length - offset);
                return;
            }

            offset += read;
        }
    }
}
