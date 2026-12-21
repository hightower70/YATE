namespace YATE.Core.Emulation.Files;

public interface IDiskImageFileSystem
{
    IReadOnlyList<DiskImageFileEntry> Files { get; }
    DiskImageFreeSpace FreeSpace { get; }
    string FormatDescription { get; }
    string NormalizeFileName(string fileName);
    byte[] ReadFile(byte[] image, DiskImageFileEntry entry);
    bool WriteFile(byte[] image, DiskImageFileEntry entry, byte[] content, out string message);
    bool AddFile(byte[] image, string hostFileName, byte[] content, out string message);
    bool RenameFile(byte[] image, DiskImageFileEntry entry, string newFileName, out string message);
    bool SetFileProperties(byte[] image, DiskImageFileEntry entry, int userArea, bool isReadOnly, bool isHidden, bool isArchive, out string message);
    bool DeleteFile(byte[] image, DiskImageFileEntry entry, out string message);
    bool IsValidFileName(string fileName, out string message);
}

public sealed record DiskImageFileEntry(
    object NativeEntry,
    string FileName,
    int UserArea,
    int Size,
    string Attributes,
    bool IsReadOnly,
    bool IsHidden,
    bool IsArchive);

public sealed record DiskImageFreeSpace(int Blocks, int Bytes);
