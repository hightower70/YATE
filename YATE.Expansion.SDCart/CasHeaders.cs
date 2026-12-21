using System.IO;

namespace YATE.Expansion.SDCart;

/// <summary>
/// Byte-accurate serialization of the TVC CAS file headers.
/// Replaces the marshaled YATECommon.Files.TVCFileTypes structs so the port has
/// no dependency on the legacy WPF assemblies.
/// </summary>
/// <remarks>
/// UPM header layout (128 bytes, Pack = 1):
///   [0]   FileType        (0x11 = non-buffered)
///   [1]   CopyProtect
///   [2-3] BlockNumber     (little-endian, number of 128-byte blocks)
///   [4]   LastBlockBytes
///   [5-127] zero padding
///
/// Program header layout (16 bytes, Pack = 1):
///   [0]   Zero
///   [1]   FileType        (0x00 = binary, 0x01 = ASCII)
///   [2-3] FileLength      (little-endian)
///   [4]   Autorun         (0xff = autostart)
///   [5-14] zero padding
///   [15]  Version
/// </remarks>
internal static class CasHeaders
{
    public const int UpmHeaderLength = 128;
    public const int ProgramHeaderLength = 16;
    public const byte CasBlockHeaderFileUnbuffered = 0x11;

    public static byte[] CreateUpmHeader(byte fileType, byte copyProtect, ushort blockNumber, byte lastBlockBytes)
    {
        byte[] header = new byte[UpmHeaderLength];
        header[0] = fileType;
        header[1] = copyProtect;
        header[2] = (byte)(blockNumber & 0xff);
        header[3] = (byte)(blockNumber >> 8);
        header[4] = lastBlockBytes;
        return header;
    }

    public static byte[] CreateProgramHeader(byte fileType, ushort fileLength, byte autorun)
    {
        byte[] header = new byte[ProgramHeaderLength];
        header[0] = 0;
        header[1] = fileType;
        header[2] = (byte)(fileLength & 0xff);
        header[3] = (byte)(fileLength >> 8);
        header[4] = autorun;
        return header;
    }

    /// <summary>
    /// Reads the program header's FileLength field from the given stream at its current position.
    /// </summary>
    public static ushort ReadProgramFileLength(Stream stream)
    {
        byte[] header = new byte[ProgramHeaderLength];
        int offset = 0;
        while (offset < header.Length)
        {
            int read = stream.Read(header, offset, header.Length - offset);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return (ushort)(header[2] | (header[3] << 8));
    }
}
