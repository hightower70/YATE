#nullable enable

using System.Buffers.Binary;

namespace YATE.Core.Emulation.Files.TapeDecoding;

/// <summary>
/// A program from a tape: the name the tape gives it, the 16 bytes of its program header and its data. One whose
/// checksums did not match is kept, and marked.
/// </summary>
/// <param name="ProgramHeader">0, the type (1 a program, 0 ASCII text), the length, FF to start it, 10 zeroes, a version.</param>
/// <param name="Position">Where it begins in the recording, in seconds.</param>
public sealed record TapeProgram(
    string Name,
    byte[] ProgramHeader,
    byte[] Data,
    bool IsCopyProtected,
    bool HasChecksumError,
    double Position)
{
    public const int ProgramHeaderLength = 16;
    public const int MaxNameLength = 16;
    private const int UpmHeaderLength = 128;
    private const int UpmBlockLength = 128;
    private const byte Unbuffered = 0x11;

    /// <summary>1 for a program (BASIC, and machine code behind it), 0 for ASCII text; anything else as it was saved.</summary>
    public byte Type => ProgramHeader[1];

    /// <summary>The ROM starts the program when it is loaded.</summary>
    public bool IsAutoStart => ProgramHeader[4] == 0xff;

    public string TypeName => Type switch
    {
        0x01 => "Program",
        0x00 => "ASCII",
        _ => $"{Type:X2}h"
    };

    /// <summary>A name that can be given to a file: the characters that a file cannot have are left out.</summary>
    public string FileName
    {
        get
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string name = new(Name.Trim().Select(c => invalid.Contains(c) || c < ' ' ? '_' : c).ToArray());
            return name.Length == 0 ? "NONAME" : name;
        }
    }

    public static TapeProgram Create(string name, byte[] programHeader, byte[] data, bool isCopyProtected)
    {
        byte[] header = (byte[])programHeader.Clone();
        Array.Resize(ref header, ProgramHeaderLength);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)data.Length);

        return new TapeProgram(name, header, data, isCopyProtected, HasChecksumError: false, Position: 0);
    }

    /// <summary>
    /// A CAS file, as the TVC's UPM saves it: a header of 128 bytes, the program header, the data. The header counts
    /// the file's blocks of 128 bytes, itself too.
    /// </summary>
    public byte[] ToCas()
    {
        byte[] file = new byte[UpmHeaderLength + ProgramHeaderLength + Data.Length];
        file[0] = Unbuffered;
        file[1] = IsCopyProtected ? (byte)0xff : (byte)0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2), (ushort)(file.Length / UpmBlockLength));
        file[4] = (byte)(file.Length % UpmBlockLength);
        ProgramHeader.CopyTo(file, UpmHeaderLength);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(UpmHeaderLength + 2), (ushort)Data.Length);
        Data.CopyTo(file, UpmHeaderLength + ProgramHeaderLength);

        return file;
    }

    /// <summary>A program from a CAS file. Its name is the file's, cut to 16 characters.</summary>
    /// <exception cref="InvalidDataException">The file is not a CAS file of a program.</exception>
    public static TapeProgram FromCas(string name, byte[] file)
    {
        const int start = UpmHeaderLength + ProgramHeaderLength;
        if (file.Length < start || file[0] != Unbuffered)
        {
            throw new InvalidDataException("This is not a CAS file of a program.");
        }

        byte[] header = file[UpmHeaderLength..start];
        int length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)), file.Length - start);
        string tapeName = name.Trim() is var trimmed && trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : name.Trim();

        return Create(tapeName, header, file[start..(start + length)], file[1] != 0);
    }
}
