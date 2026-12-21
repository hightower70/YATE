namespace YATE.Core.Emulation.Files;

public sealed class PortableCpmDiskFileSystem : IDiskImageFileSystem
{
    private static readonly char[] InvalidCpmFileNameCharacters = ['<', '>', '.', ',', ';', ':', '=', '?', '*', '[', ']'];
    private PortableCpmDiskImage _image;

    private PortableCpmDiskFileSystem(PortableCpmDiskImage image)
    {
        _image = image;
    }

    public IReadOnlyList<DiskImageFileEntry> Files => _image.Files
        .Select(entry => new DiskImageFileEntry(entry, entry.FileName, entry.UserArea, entry.Size, entry.Attributes, entry.ReadOnly, entry.Hidden, entry.Archive))
        .ToArray();

    public DiskImageFreeSpace FreeSpace => new(_image.FreeSpace.Blocks, _image.FreeSpace.Bytes);

    public string FormatDescription
    {
        get
        {
            PortableCpmDiskFormat format = _image.Format;
            return $"CP/M: {format.TotalSectorCount} x {format.LogicalSectorSize}-byte sectors, {format.ReservedSectorCount} reserved, {format.DirectoryEntryCount} directory entries, {format.BlockSize}-byte blocks";
        }
    }

    public static PortableCpmDiskFileSystem Read(byte[] image)
    {
        return new PortableCpmDiskFileSystem(PortableCpmDiskImage.Read(image));
    }

    public static PortableCpmDiskFileSystem Read(byte[] image, PortableCpmDiskFormat format)
    {
        return new PortableCpmDiskFileSystem(PortableCpmDiskImage.Read(image, format));
    }

    public string NormalizeFileName(string fileName)
    {
        return ShortFilenameHelper.ToUniqueShortName(fileName, Files.Select(file => file.FileName));
    }

    public byte[] ReadFile(byte[] image, DiskImageFileEntry entry)
    {
        return entry.NativeEntry is PortableCpmFileEntry cpmEntry
            ? _image.ReadFile(image, cpmEntry)
            : Array.Empty<byte>();
    }

    public bool WriteFile(byte[] image, DiskImageFileEntry entry, byte[] content, out string message)
    {
        if (entry.NativeEntry is not PortableCpmFileEntry cpmEntry)
        {
            message = "Write failed.";
            return false;
        }

        return _image.WriteFile(image, cpmEntry, content, out message);
    }

    public bool AddFile(byte[] image, string hostFileName, byte[] content, out string message)
    {
        string cpmFileName = NormalizeFileName(Path.GetFileName(hostFileName));
        bool result = _image.AddFile(image, cpmFileName, content, out message);
        return result;
    }

    public bool RenameFile(byte[] image, DiskImageFileEntry entry, string newFileName, out string message)
    {
        message = string.Empty;
        if (entry.NativeEntry is not PortableCpmFileEntry cpmEntry)
        {
            message = "Rename failed.";
            return false;
        }

        string normalizedFileName = NormalizeCpmFileName(newFileName);
        if (!IsValidFileName(normalizedFileName, out message))
        {
            return false;
        }

        if (!_image.RenameFile(image, cpmEntry, normalizedFileName))
        {
            message = "Rename failed.";
            return false;
        }

        message = $"Renamed to {normalizedFileName}.";
        return true;
    }

    public bool DeleteFile(byte[] image, DiskImageFileEntry entry, out string message)
    {
        if (entry.NativeEntry is not PortableCpmFileEntry cpmEntry)
        {
            message = "Delete failed.";
            return false;
        }

        if (!_image.DeleteFile(image, cpmEntry))
        {
            message = $"Delete failed: {entry.FileName}.";
            return false;
        }

        message = $"Deleted {entry.FileName}.";
        return true;
    }

    public bool SetFileProperties(byte[] image, DiskImageFileEntry entry, int userArea, bool isReadOnly, bool isHidden, bool isArchive, out string message)
    {
        if (entry.NativeEntry is not PortableCpmFileEntry cpmEntry)
        {
            message = "Property update failed.";
            return false;
        }

        if (userArea is < 0 or > 15)
        {
            message = "User area must be between 0 and 15.";
            return false;
        }

        if (!_image.SetFileProperties(image, cpmEntry, userArea, isReadOnly, isHidden, isArchive, out message))
        {
            return false;
        }

        return true;
    }

    public bool IsValidFileName(string fileName, out string message)
    {
        string[] parts = NormalizeCpmFileName(fileName).Split('.');
        if (parts.Length is < 1 or > 2)
        {
            message = "Use CP/M 8.3 file names with at most one dot.";
            return false;
        }

        if (!IsValidNamePart(parts[0], 1, 8) || (parts.Length == 2 && !IsValidNamePart(parts[1], 0, 3)))
        {
            message = "Use CP/M 8.3 file names: 1-8 name characters and 0-3 extension characters.";
            return false;
        }

        message = string.Empty;
        return true;
    }

    private static string NormalizeCpmFileName(string fileName)
    {
        return fileName.Trim().ToUpperInvariant();
    }

    private static bool IsValidNamePart(string value, int minLength, int maxLength)
    {
        if (value.Length < minLength || value.Length > maxLength)
        {
            return false;
        }

        return value.All(character => character > ' ' && character < 0x7f && !InvalidCpmFileNameCharacters.Contains(character));
    }
}
