namespace YATE.Core.Emulation.Files;

public sealed class PortableFat12DiskFileSystem : IDiskImageFileSystem
{
    private static readonly char[] InvalidFatFileNameCharacters = ['"', '*', '+', ',', '/', ':', ';', '<', '=', '>', '?', '[', '\\', ']', '|'];
    private readonly PortableFat12Image _image;

    private PortableFat12DiskFileSystem(PortableFat12Image image)
    {
        _image = image;
    }

    public IReadOnlyList<DiskImageFileEntry> Files => _image.RootDirectory
        .Where(entry => entry.IsInUse && entry.IsFile)
        .Select(entry => new DiskImageFileEntry(
            entry,
            entry.FullName,
            0,
            checked((int)entry.FileSize),
            FormatAttributes(entry.Attributes),
            (entry.Attributes & 0x01) != 0,
            (entry.Attributes & 0x02) != 0,
            (entry.Attributes & 0x20) != 0))
        .ToArray();

    public DiskImageFreeSpace FreeSpace => new(
        _image.FreeClusterCount,
        _image.FreeClusterCount * _image.ClusterSize);

    public string FormatDescription =>
        $"FAT12: {_image.TotalSectors} x {_image.BytesPerSector}-byte sectors, {_image.SectorsPerCluster} sector(s)/cluster, {_image.NumberOfRootEntries} root entries";

    public static PortableFat12DiskFileSystem Read(byte[] image)
    {
        using MemoryStream stream = new(image, writable: false);
        return new PortableFat12DiskFileSystem(PortableFat12Image.Read(stream));
    }

    public string NormalizeFileName(string fileName)
    {
        return ShortFilenameHelper.ToUniqueShortName(fileName, Files.Select(file => file.FileName));
    }

    public byte[] ReadFile(byte[] image, DiskImageFileEntry entry)
    {
        if (entry.NativeEntry is not PortableFat12DirectoryEntry fatEntry)
        {
            return [];
        }

        using MemoryStream stream = new(image, writable: false);
        return _image.ReadFile(fatEntry, stream);
    }

    public bool WriteFile(byte[] image, DiskImageFileEntry entry, byte[] content, out string message)
    {
        if (entry.NativeEntry is not PortableFat12DirectoryEntry fatEntry)
        {
            message = "Write failed.";
            return false;
        }

        using MemoryStream stream = new(image, writable: true);
        return _image.WriteFile(fatEntry, stream, content, out message);
    }

    public bool AddFile(byte[] image, string hostFileName, byte[] content, out string message)
    {
        using MemoryStream stream = new(image, writable: true);
        return _image.AddFile(stream, Path.GetFileName(hostFileName), content, out message);
    }

    public bool RenameFile(byte[] image, DiskImageFileEntry entry, string newFileName, out string message)
    {
        if (entry.NativeEntry is not PortableFat12DirectoryEntry fatEntry)
        {
            message = "Rename failed.";
            return false;
        }

        string normalizedFileName = ShortFilenameHelper.ToShortName(newFileName);
        if (!IsValidFileName(normalizedFileName, out message))
        {
            return false;
        }

        using MemoryStream stream = new(image, writable: true);
        return _image.RenameFile(fatEntry, stream, normalizedFileName, out message);
    }

    public bool SetFileProperties(byte[] image, DiskImageFileEntry entry, int userArea, bool isReadOnly, bool isHidden, bool isArchive, out string message)
    {
        message = "Changing FAT12 file properties is not implemented yet.";
        return false;
    }

    public bool DeleteFile(byte[] image, DiskImageFileEntry entry, out string message)
    {
        if (entry.NativeEntry is not PortableFat12DirectoryEntry fatEntry)
        {
            message = "Delete failed.";
            return false;
        }

        using MemoryStream stream = new(image, writable: true);
        return _image.DeleteFile(fatEntry, stream, out message);
    }

    public bool IsValidFileName(string fileName, out string message)
    {
        string normalizedFileName = NormalizeFileName(fileName);
        string[] parts = normalizedFileName.Split('.', 2);
        if (parts[0].Length is < 1 or > 8 || (parts.Length > 1 && parts[1].Length > 3))
        {
            message = "Use FAT 8.3 file names.";
            return false;
        }

        if (parts.Any(part => part.Any(character => character <= ' ' || character > 0x7e || InvalidFatFileNameCharacters.Contains(character))))
        {
            message = "File name contains characters that are not valid in FAT12 8.3 names.";
            return false;
        }

        message = string.Empty;
        return true;
    }

    private static string FormatAttributes(byte attributes)
    {
        Span<char> text = stackalloc char[4];
        text[0] = (attributes & 0x01) != 0 ? 'R' : '-';
        text[1] = (attributes & 0x02) != 0 ? 'H' : '-';
        text[2] = (attributes & 0x04) != 0 ? 'S' : '-';
        text[3] = (attributes & 0x20) != 0 ? 'A' : '-';
        return new string(text);
    }
}
