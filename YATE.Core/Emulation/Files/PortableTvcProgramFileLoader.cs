using System.IO.Compression;

namespace YATE.Core.Emulation.Files;

public static class PortableTvcProgramFileLoader
{
    private const int CasUpmHeaderLength = 128;
    private const int CasProgramHeaderLength = 16;
    private const byte CasBlockHeaderFileUnbuffered = 0x11;

    public static PortableProgramStorage Load(string fileName)
    {
        var storage = new PortableProgramStorage();
        string extension = Path.GetExtension(fileName);

        if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            LoadZip(fileName, storage);
        }
        else if (extension.Equals(".cas", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream stream = File.Open(fileName, FileMode.Open, FileAccess.Read, FileShare.Read);
            LoadCas(stream, storage);
        }
        else if (extension.Equals(".dsk", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".img", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream stream = File.Open(fileName, FileMode.Open, FileAccess.Read, FileShare.Read);
            LoadDsk(stream, storage);
        }
        else
        {
            throw new InvalidDataException($"Unsupported TVC program file extension: {extension}");
        }

        return storage;
    }

    private static void LoadZip(string fileName, PortableProgramStorage storage)
    {
        using ZipArchive archive = ZipFile.Open(fileName, ZipArchiveMode.Read);
        ZipArchiveEntry entry = archive
            .Entries
            .FirstOrDefault(item => Path.GetExtension(item.Name).Equals(".cas", StringComparison.OrdinalIgnoreCase));

        if (entry is not null)
        {
            using Stream stream = entry.Open();
            LoadCas(stream, storage);
            return;
        }

        entry = archive
            .Entries
            .FirstOrDefault(item => Path.GetExtension(item.Name).Equals(".dsk", StringComparison.OrdinalIgnoreCase));

        if (entry is not null)
        {
            using Stream stream = entry.Open();
            using MemoryStream memoryStream = new();
            stream.CopyTo(memoryStream);
            memoryStream.Position = 0;
            LoadDsk(memoryStream, storage);
            return;
        }

        throw new InvalidDataException("The ZIP file does not contain a CAS or DSK file.");
    }

    private static void LoadDsk(Stream stream, PortableProgramStorage storage)
    {
        PortableFat12Image image = PortableFat12Image.Read(stream);
        PortableFat12DirectoryEntry casEntry = image
            .RootDirectory
            .FirstOrDefault(entry =>
                entry.IsInUse &&
                entry.IsFile &&
                entry.Extension.Equals("cas", StringComparison.OrdinalIgnoreCase));

        if (casEntry is null)
        {
            throw new InvalidDataException("The disk image does not contain a CAS file in its FAT12 root directory.");
        }

        byte[] casFile = image.ReadFile(casEntry, stream);
        using MemoryStream casStream = new(casFile, writable: false);
        LoadCas(casStream, storage);
    }

    private static void LoadCas(Stream stream, PortableProgramStorage storage)
    {
        using BinaryReader reader = new(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        byte[] upmHeader = reader.ReadBytes(CasUpmHeaderLength);
        byte[] programHeader = reader.ReadBytes(CasProgramHeaderLength);

        if (upmHeader.Length != CasUpmHeaderLength || programHeader.Length != CasProgramHeaderLength)
        {
            throw new InvalidDataException("Invalid CAS file: header is incomplete.");
        }

        byte upmFileType = upmHeader[0];
        byte copyProtect = upmHeader[1];
        byte zero = programHeader[0];
        byte fileType = programHeader[1];
        ushort fileLength = BitConverter.ToUInt16(programHeader, 2);
        byte autorun = programHeader[4];

        if (upmFileType != CasBlockHeaderFileUnbuffered)
        {
            throw new InvalidDataException("Invalid CAS file: unsupported UPM header.");
        }

        if (zero != 0 || (fileType != 0x00 && fileType != 0x01))
        {
            throw new InvalidDataException("Invalid CAS file: unsupported program header.");
        }

        ReadExactly(reader, storage.Data, fileLength);

        storage.Length = fileLength;
        storage.CopyProtect = copyProtect != 0;
        storage.AutoStart = autorun != 0;
        storage.SetFileTypeByte(fileType);
    }

    private static void ReadExactly(BinaryReader reader, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int readLength = reader.Read(buffer, offset, count - offset);
            if (readLength == 0)
            {
                throw new InvalidDataException("Invalid CAS file: program data is incomplete.");
            }

            offset += readLength;
        }
    }
}
