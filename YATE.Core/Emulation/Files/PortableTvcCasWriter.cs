using System;

namespace YATE.Core.Emulation.Files;

/// <summary>
/// Wraps a raw Z80 binary into a Videoton TVC <c>.CAS</c> file (the OS-loadable cassette format).
/// The inverse of <see cref="PortableTvcProgramFileLoader"/>'s CAS reader; layout matches the
/// hightower70/tvc-tape CASFile format: 128-byte UPM header + 16-byte program header + program bytes.
/// </summary>
public static class PortableTvcCasWriter
{
    private const int UpmHeaderLength = 128;
    private const int ProgramHeaderLength = 16;
    private const byte UpmUnbuffered = 0x11;

    /// <summary>Maximum program size the CAS program header (16-bit length) can describe.</summary>
    public const int MaxProgramLength = 0xFFFF;

    public static byte[] Wrap(byte[] program, bool autoStart = true)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (program.Length > MaxProgramLength)
        {
            throw new ArgumentException(
                $"Program is {program.Length} bytes, exceeds the {MaxProgramLength}-byte CAS limit.", nameof(program));
        }

        int dataLength = program.Length;
        int casLength = dataLength + UpmHeaderLength + ProgramHeaderLength;
        var result = new byte[casLength];

        // UPM header (128 bytes)
        result[0] = UpmUnbuffered;                    // file type
        result[1] = 0x00;                             // copy protect off
        result[2] = (byte)((casLength / 128) & 0xFF); // block count, low
        result[3] = (byte)((casLength / 128) >> 8);   // block count, high
        result[4] = (byte)(casLength % 128);          // bytes in the last block

        // Program header (16 bytes) at 0x80
        int header = UpmHeaderLength;
        result[header + 0] = 0x00;
        result[header + 1] = 0x01;                        // a program; LOAD refuses anything else as "Bad file"
        result[header + 2] = (byte)(dataLength & 0xFF);   // file length, low
        result[header + 3] = (byte)(dataLength >> 8);     // file length, high
        result[header + 4] = (byte)(autoStart ? 0xFF : 0x00);
        result[header + 15] = 0x00;                       // version

        Array.Copy(program, 0, result, UpmHeaderLength + ProgramHeaderLength, dataLength);
        return result;
    }
}
