#nullable enable

using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;
using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation;

/// <summary>
/// Files of the host instead of a tape: it carries out the operating system's cassette functions (RST 30h) itself, so
/// LOAD, SAVE, OPEN, PRINT # and INPUT # of the ROM work at once and without a signal. A tape in the recorder comes first; then,
/// and when there is neither a <see cref="Folder"/> nor a <see cref="ProgramFile"/>, the ROM does its work.
/// After FreeTVC's host cassette and its notes on the ROM (GPL-3).
/// </summary>
public sealed partial class PortableTvcHostCassette : IPortableTvcState
{
    private sealed class OpenFile
    {
        public string Name = string.Empty;
        public bool IsBuffered;
        public bool IsProtected;
        public byte[] Data = [];
        public int Length;
        public int Position;
        public bool IsBlockDone;

        public void Add(byte value)
        {
            if (Length == Data.Length)
            {
                Array.Resize(ref Data, Math.Max(256, Length * 2));
            }

            Data[Length++] = value;
        }

        public void SyncState(StateArchive archive)
        {
            Name = archive.Sync(Name);
            archive.Sync(ref IsBuffered);
            archive.Sync(ref IsProtected);
            Data = archive.Sync(Data[..Length], MaxFileLength);
            Length = Data.Length;
            archive.Sync(ref Position, 0, MaxFileLength);
            archive.Sync(ref IsBlockDone);
        }
    }

    private enum Answer : byte
    {
        NotFound,
        Cas,
        Plain,
        Bad
    }

    private const int MaxFileLength = 1024 * 1024;
    private const int MaxNameLength = 16;
    private const string Extension = ".CAS";
    private const string HungarianLetters = "ÁÉÍÓÖŐÚÜŰ";

    // A CAS file: the header of the UPM system, then what the TVC sees. An unbuffered file starts with 16 bytes
    // that CHIN reads; its other bytes come in one block.
    private const int CasHeaderLength = 128;
    private const int ProgramHeaderLength = 16;
    private const byte Buffered = 0x01;
    private const byte Unbuffered = 0x11;

    private const uint CallTStates = 11;
    private const ushort OsEntry = 0x0030;
    private const ushort InputDevices = 0x0b00;
    private const ushort OutputDevices = 0x0b08;
    private const byte CassetteDevice = 5;
    private const byte OsPaging = 0x70; // U0, U1, U2 and the system ROM

    // The ROM's variables, the same in all versions.
    private const ushort InterruptFlag = 0x0b20;
    private const ushort BufferFlag = 0x0b6b;
    private const ushort ProtectFlag = 0x0b6d;
    private const ushort EndOfFileFlag = 0x0b6e;
    private const ushort Muddle = 0x0b6f;
    private const ushort ReadType = 0x0bf3; // the type byte of the open file, or 0; its name follows
    private const ushort WriteType = 0x0d14;

    private const byte ErrorProtected = 0xe6;
    private const byte ErrorInternal = 0xe7;
    private const byte ErrorVerify = 0xe8;
    private const byte ErrorNotOpen = 0xe9;
    private const byte ErrorAlreadyOpen = 0xeb;
    private const byte ErrorEndOfFile = 0xec;

    // The devices of the classes 0 to 6.
    private static readonly byte[] s_inputDefaults = [0xff, 1, 2, 0xff, 0xff, 5, 6];
    private static readonly byte[] s_outputDefaults = [0, 0xff, 2, 0xff, 4, 5, 6];

    private readonly PortableTvcCore _core;
    private OpenFile? _read;
    private OpenFile? _write;

    internal PortableTvcHostCassette(PortableTvcCore core)
    {
        _core = core;
    }

    /// <summary>Where SAVE writes to and LOAD looks first, or null.</summary>
    public string? Folder { get; set; }

    /// <summary>
    /// The program that was started, or null. LOAD without a name reads it, and it finds its other parts beside it: in the
    /// same folder, ZIP file or disk image. Nothing is written there.
    /// </summary>
    public string? ProgramFile { get; set; }

    /// <summary>What was opened or written and what went wrong. Raised by the thread that runs the machine.</summary>
    public event Action<string>? Message;

    /// <summary>The next instruction is a call that this class may carry out; it then returns at once, without a RET.</summary>
    internal bool IsAtCall => _core.Cpu.Registers.PC == OsEntry && FindFunction() is not null;

    internal void Reset()
    {
        _read = null;
        _write = null;
    }

    public void SyncState(StateArchive archive)
    {
        _read = SyncFile(archive, _read);
        _write = SyncFile(archive, _write);
    }

    private static OpenFile? SyncFile(StateArchive archive, OpenFile? file)
    {
        if (!archive.Sync(file is not null))
        {
            return null;
        }

        file = archive.IsLoading ? new OpenFile() : file!;
        file.SyncState(archive);

        return file;
    }

    /// <summary>Carries out the call that is the next instruction. Returns its T-states, or 0 to leave it to the ROM.</summary>
    internal uint TryCall()
    {
        if (_core.Cpu.Registers.PC != OsEntry || FindFunction() is not { } function ||
            _core.Tape.Signal is not null || _core.Tape.IsRecording ||
            _core.HostInput.Read(() => (byte)(Folder is null && ProgramFile is null ? 0 : 1), expected: 1) == 0)
        {
            return 0;
        }

        bool isInput = (function & 0x80) != 0;
        int operation = function & 0x0f;
        _read = Peek(ReadType) == 0 ? null : _read; // closed by a reset or by the ROM
        _write = Peek(WriteType) == 0 ? null : _write;
        if (operation != 3 && (isInput ? Peek(ReadType) != 0 && _read is null : Peek(WriteType) != 0 && _write is null))
        {
            return 0; // the ROM opened it, from a real tape
        }

        byte paging = _core.Ports.GetLastWrittenValue(0x02);
        _core.Ports.Write(0x02, OsPaging);
        byte error = (isInput, operation) switch
        {
            (true, 1) => ReadCharacter(),
            (true, 2) => ReadBlock(),
            (true, 3) => Open(),
            (true, 4) => CloseRead(),
            (true, 5) => Verify(),
            (false, 1) => WriteCharacter(),
            (false, 2) => WriteBlock(),
            (false, 3) => Create(),
            _ => CloseWrite()
        };
        if (error != 0)
        {
            RestoreDevice(function);
        }

        _core.Ports.Write(0x02, paging);
        Return(error);

        return CallTStates;
    }

    /// <summary>The function byte behind an RST 30h, if the operating system would pass it to its cassette routines.</summary>
    private byte? FindFunction()
    {
        PortableTvcMemory memory = _core.Memory;
        if (memory.Peek(OsEntry) != 0xc3 || memory.PeekWord(OsEntry + 1) != 0x0b23)
        {
            return null;
        }

        byte function = memory.Peek(memory.PeekWord(_core.Cpu.Registers.SP));
        bool isInput = (function & 0x80) != 0;
        int deviceClass = function >> 4 & 7;
        int operation = function & 0x0f;
        byte device = Peek((ushort)((isInput ? InputDevices : OutputDevices) + deviceClass));
        if ((device & 0x80) != 0 || deviceClass == s_inputDefaults.Length)
        {
            return null; // a card has taken over, or there is no such class
        }

        // Characters and blocks go where the class is directed to, for example those of the editor after POKE 2818,5.
        return operation switch
        {
            1 or 2 when device == CassetteDevice => function,
            3 or 4 when deviceClass == CassetteDevice => function,
            5 when deviceClass == CassetteDevice && isInput => function,
            _ => null
        };
    }

    private void Return(byte error)
    {
        Z80Registers registers = _core.Cpu.Registers;
        int flags = error & 0xa8 | (error == 0 ? 0x40 : 0) | (int.IsEvenInteger(System.Numerics.BitOperations.PopCount(error)) ? 0x04 : 0);
        registers.AF = (ushort)(error << 8 | flags); // as after OR A
        registers.PC = (ushort)(_core.Memory.PeekWord(registers.SP) + 1);
        registers.SP += 2;
    }

    // --- Reading ------------------------------------------------------------------------------------

    private byte Open()
    {
        if (Peek(ReadType) != 0)
        {
            return ErrorAlreadyOpen;
        }

        string name = ReadName(_core.Cpu.Registers.DE);
        byte[] answer = _core.HostInput.Read(() => FindFile(name));
        var kind = (Answer)answer[0];
        if (kind is Answer.NotFound or Answer.Bad)
        {
            return kind == Answer.Bad ? ErrorInternal : ErrorEndOfFile;
        }

        int nameLength = answer[1];
        byte[] content = answer[(2 + nameLength)..];
        _read = new OpenFile
        {
            Name = Encoding.Latin1.GetString(answer, 2, nameLength),
            IsBuffered = kind == Answer.Plain || content[0] == Buffered,
            Data = kind == Answer.Plain ? content : content[CasHeaderLength..]
        };
        _read.Length = _read.Data.Length;
        byte type = _read.IsBuffered ? Buffered : Unbuffered;
        Poke(ReadType, type);
        Poke(BufferFlag, (byte)(type - Unbuffered));
        Poke(EndOfFileFlag, 0);
        StoreName(ReadType + 1, _read.Name);

        return 0;
    }

    private byte ReadCharacter()
    {
        if (_read is not { } file)
        {
            return ErrorNotOpen;
        }

        if (file.Position >= (file.IsBuffered ? file.Length : ProgramHeaderLength))
        {
            return file.IsBuffered ? ErrorEndOfFile : ErrorInternal;
        }

        Z80Registers registers = _core.Cpu.Registers;
        registers.BC = (ushort)(registers.BC & 0xff00 | file.Data[file.Position++]);
        if (file.IsBuffered && file.Position == file.Length)
        {
            Poke(EndOfFileFlag, 0xff);
        }

        return 0;
    }

    private byte ReadBlock()
    {
        if (_read is not { } file)
        {
            return ErrorNotOpen;
        }

        if (!file.IsBuffered && !BeginBlock(file))
        {
            return ErrorEndOfFile;
        }

        Z80Registers registers = _core.Cpu.Registers;
        for (; registers.BC != 0 && file.Position < file.Length; registers.BC--)
        {
            Write(registers.DE++, file.Data[file.Position++]);
        }

        if (!file.IsBuffered || file.Position == file.Length)
        {
            Poke(EndOfFileFlag, 0xff);
        }

        return registers.BC == 0 ? (byte)0 : file.IsBuffered ? ErrorEndOfFile : ErrorInternal;
    }

    private byte Verify()
    {
        if (_read is not { } file)
        {
            return ErrorNotOpen;
        }

        if (!file.IsBuffered && !BeginBlock(file))
        {
            return ErrorEndOfFile;
        }

        Z80Registers registers = _core.Cpu.Registers;
        (ushort address, ushort count) = (registers.DE, registers.BC);
        while (count != 0 && file.Position < file.Length && Read(address) == file.Data[file.Position])
        {
            file.Position++;
            address++;
            count--;
        }

        if (file.IsBuffered)
        {
            (registers.DE, registers.BC) = (address, count); // the byte that differs

            return count == 0 ? (byte)0 : file.Position == file.Length ? ErrorEndOfFile : ErrorVerify;
        }

        Poke(EndOfFileFlag, 0xff);

        return count == 0 && file.Position == file.Length ? (byte)0 : ErrorVerify;
    }

    private static bool BeginBlock(OpenFile file)
    {
        bool isFirst = !file.IsBlockDone;
        file.IsBlockDone = true;
        file.Position = ProgramHeaderLength;

        return isFirst;
    }

    private byte CloseRead()
    {
        _read = null;
        CloseVariables(ReadType);

        return 0;
    }

    // --- Writing ------------------------------------------------------------------------------------

    private byte Create()
    {
        if (Peek(WriteType) != 0)
        {
            return ErrorAlreadyOpen;
        }

        string name = ReadName(_core.Cpu.Registers.DE);
        if (_core.HostInput.Read(() => CheckFolder(name), expected: 1) == 0)
        {
            return ErrorProtected;
        }

        _write = new OpenFile { Name = name, IsBuffered = Peek(BufferFlag) != 0, IsProtected = Peek(ProtectFlag) != 0 };
        Poke(ProtectFlag, 0);
        Poke(WriteType, _write.IsBuffered ? Buffered : Unbuffered);
        StoreName(WriteType + 1, name);

        return 0;
    }

    private byte WriteCharacter()
    {
        if (_write is not { } file)
        {
            return ErrorNotOpen;
        }

        if (file.IsBuffered ? file.Length >= MaxFileLength : file.IsBlockDone || file.Length >= ProgramHeaderLength)
        {
            return file.IsBuffered || file.IsBlockDone ? ErrorEndOfFile : ErrorInternal;
        }

        file.Add((byte)_core.Cpu.Registers.BC);

        return 0;
    }

    private byte WriteBlock()
    {
        if (_write is not { } file)
        {
            return ErrorNotOpen;
        }

        Z80Registers registers = _core.Cpu.Registers;
        if (file.Length + registers.BC > MaxFileLength)
        {
            return ErrorEndOfFile;
        }

        FillHeader(file);
        for (; registers.BC != 0; registers.BC--)
        {
            file.Add(Read(registers.DE++));
        }

        return file.IsBuffered ? (byte)0 : CloseWrite(); // as the ROM does after the only block
    }

    private byte CloseWrite()
    {
        OpenFile? file = _write;
        _write = null;
        CloseVariables(WriteType);
        if (file is null)
        {
            return 0;
        }

        FillHeader(file);
        int length = CasHeaderLength + file.Length;
        byte[] cas = new byte[length];
        cas[0] = file.IsBuffered ? Buffered : Unbuffered;
        cas[1] = file.IsProtected ? (byte)0xff : (byte)0;
        cas[2] = (byte)(length / 128);
        cas[3] = (byte)(length / 128 >> 8);
        cas[4] = (byte)(length % 128);
        file.Data.AsSpan(0, file.Length).CopyTo(cas.AsSpan(CasHeaderLength));

        return _core.HostInput.Read(() => WriteFile(file.Name, cas), expected: 1) == 0 ? ErrorProtected : (byte)0;
    }

    private static void FillHeader(OpenFile file)
    {
        while (!file.IsBuffered && file.Length < ProgramHeaderLength)
        {
            file.Add(0);
        }
    }

    // --- The ROM's memory ---------------------------------------------------------------------------

    // The program's data goes the CPU's way, so watchpoints see it. The ROM's variables do not.
    private byte Read(ushort address) => _core.Cpu.m_memory.Read(address);
    private void Write(ushort address, byte value) => _core.Cpu.m_memory.Write(address, value);
    private byte Peek(ushort address) => _core.Memory.Peek(address);
    private void Poke(int address, byte value) => _core.Memory.Write((ushort)address, value);

    private void CloseVariables(ushort type)
    {
        Poke(type, 0);
        Poke(Muddle, 0);
        Poke(Muddle + 1, 0);
    }

    /// <summary>After an error the ROM gives the class its usual device back.</summary>
    private void RestoreDevice(byte function)
    {
        int deviceClass = function >> 4 & 7;
        bool isInput = (function & 0x80) != 0;
        if (Peek(InterruptFlag) != 0xff)
        {
            Poke((isInput ? InputDevices : OutputDevices) + deviceClass, (isInput ? s_inputDefaults : s_outputDefaults)[deviceClass]);
        }
    }

    private string ReadName(ushort address)
    {
        int length = Math.Min(Peek(address), (byte)MaxNameLength);
        var name = new StringBuilder(length);
        for (int i = 1; i <= length; i++)
        {
            byte code = Peek((ushort)(address + i));
            name.Append((char)(code switch
            {
                >= (byte)'a' and <= (byte)'z' => code - 0x20,
                >= 0x90 and <= 0x98 => code - 0x10,
                _ => code
            }));
        }

        return name.ToString();
    }

    /// <summary>The ROM returns the address of the name it has stored.</summary>
    private void StoreName(ushort address, string name)
    {
        Poke(address, (byte)name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            Poke(address + 1 + i, (byte)name[i]);
        }

        _core.Cpu.Registers.DE = address;
    }

    // --- The host's files; called only when the machine is not repeating its past -----------------------

    private byte[] FindFile(string name)
    {
        string hostName = ToHostName(name);
        try
        {
            foreach ((string fileName, Func<byte[]> read) in FindFiles(name.Length == 0))
            {
                bool isCas = Path.GetExtension(fileName).Equals(Extension, StringComparison.OrdinalIgnoreCase);
                string shortName = isCas ? Path.GetFileNameWithoutExtension(fileName) : fileName;
                if (name.Length > 0 && !IsSame(shortName, hostName) && !IsSame(fileName, hostName))
                {
                    continue;
                }

                byte[] content = read();
                if (content.Length > MaxFileLength || isCas && content.Length < CasHeaderLength + (content is [Buffered, ..] ? 0 : ProgramHeaderLength))
                {
                    Message?.Invoke($"Cassette: {fileName} is not a TVC file");

                    return [(byte)Answer.Bad];
                }

                Message?.Invoke($"Cassette: reading {fileName}");
                byte[] tvcName = ToTvcName(shortName);

                return [(byte)(isCas ? Answer.Cas : Answer.Plain), (byte)tvcName.Length, .. tvcName, .. content];
            }
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Message?.Invoke($"Cassette: {ex.Message}");

            return [(byte)Answer.Bad];
        }

        Message?.Invoke($"Cassette: there is no \"{hostName}\"");

        return [(byte)Answer.NotFound];
    }

    /// <param name="onlyProgram">Only the program that was started.</param>
    private IEnumerable<(string Name, Func<byte[]> Read)> FindFiles(bool onlyProgram)
    {
        IEnumerable<(string, Func<byte[]>)> files = onlyProgram || Folder is null ? [] : ListFolder(Folder);
        if (ProgramFile is not { } program)
        {
            return files;
        }

        return files.Concat(Path.GetExtension(program).ToLowerInvariant() switch
        {
            ".zip" => ListZip(program).Where(file => !onlyProgram || IsCas(file.Item1)),
            ".dsk" or ".img" => ListDisk(program).Where(file => !onlyProgram || IsCas(file.Item1)),
            _ when onlyProgram => IsCas(program) ? [(Path.GetFileName(program), () => File.ReadAllBytes(program))] : [],
            _ => ListFolder(Path.GetDirectoryName(program)!)
        });
    }

    private static bool IsCas(string name) => name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string, Func<byte[]>)> ListFolder(string folder) =>
        Directory.EnumerateFiles(folder).Select(file => (Path.GetFileName(file), (Func<byte[]>)(() => ReadStart(File.OpenRead(file)))));

    private static IEnumerable<(string, Func<byte[]>)> ListZip(string file)
    {
        using ZipArchive archive = ZipFile.OpenRead(file);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            yield return (entry.Name, () => ReadStart(entry.Open()));
        }
    }

    private static IEnumerable<(string, Func<byte[]>)> ListDisk(string file)
    {
        using FileStream stream = File.OpenRead(file);
        PortableFat12Image image = PortableFat12Image.Read(stream);
        foreach (PortableFat12DirectoryEntry entry in image.RootDirectory.Where(entry => entry.IsInUse && entry.IsFile))
        {
            yield return (entry.FullName, () => image.ReadFile(entry, stream));
        }
    }

    /// <summary>One byte more than allowed is enough to see that a file is too long.</summary>
    private static byte[] ReadStart(Stream stream)
    {
        using (stream)
        {
            byte[] content = new byte[MaxFileLength + 1];

            return content[..stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false)];
        }
    }

    private byte CheckFolder(string name)
    {
        if (Folder is not null)
        {
            return 1;
        }

        Message?.Invoke($"Cassette: \"{ToHostName(name)}\" not saved. Choose a folder for LOAD and SAVE, or record on a tape");

        return 0;
    }

    private byte WriteFile(string name, byte[] cas)
    {
        try
        {
            string fileName = ToFileName(ToHostName(name));
            File.WriteAllBytes(Path.Combine(Folder ?? throw new IOException("The folder is no longer in use."), fileName), cas);
            Message?.Invoke($"Cassette: {fileName} saved");

            return 1;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Message?.Invoke($"Cassette: {ex.Message}");

            return 0;
        }
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException;

    /// <summary>The ROM cuts names after 16 characters.</summary>
    private static bool IsSame(string fileName, string hostName) =>
        fileName.AsSpan(0, Math.Min(fileName.Length, MaxNameLength)).Equals(hostName, StringComparison.OrdinalIgnoreCase);

    private static string ToHostName(string name) =>
        string.Concat(name.Select(c => c is >= '\x80' and <= '\x88' ? HungarianLetters[c - 0x80] : c is >= ' ' and < '\x7f' ? c : '_'));

    private static byte[] ToTvcName(string hostName) => hostName.ToUpperInvariant().Take(MaxNameLength)
        .Select(c => HungarianLetters.IndexOf(c) is var letter and >= 0 ? (byte)(0x80 + letter) : c is >= ' ' and < '\x7f' ? (byte)c : (byte)'?').ToArray();

    /// <summary>A program chooses the name, so it must not lead out of the folder or to a device of Windows.</summary>
    private static string ToFileName(string hostName)
    {
        string name = InvalidCharacters().Replace(IsCas(hostName) ? hostName[..^Extension.Length] : hostName, "_").Trim(' ', '.');
        if (name.Length == 0 || DeviceNames().IsMatch(name))
        {
            name = $"_{name}";
        }

        return name + Extension;
    }

    [GeneratedRegex("""[\\/:*?"<>|]""")]
    private static partial Regex InvalidCharacters();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceNames();
}
