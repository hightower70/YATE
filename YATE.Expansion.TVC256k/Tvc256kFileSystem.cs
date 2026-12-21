using System.IO;
using System.Linq;
using System.Text;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Functional emulation of the card's file-system co-processor (milestone M2).
///
/// The TVC-side IO ROM drives this through the <c>REG_USB_MSC_CMD</c> ($D6) register: it fills an
/// input parameter block in the card IO RAM at $D900, writes a command code to $D6, then polls $D6
/// until it reads 0 (done) or a value with bit 7 set (error = FatFS result | $80). Results are
/// written back to $DA00. The selected drive lives in the IO-RAM shadow at $D810.
///
/// Drives: 0 = USB (host folder, read/write), 1 = PSRAM (writable in-memory store),
/// 2 = Flash (host folder, read only), 3 = DSK (a mounted FAT12 .dsk image, read/write).
/// </summary>
internal sealed class Tvc256kFileSystem : IPortableTvcState
{
    // IO RAM absolute addresses ($D800..$DFFF); the shared array is indexed from $D800.
    private const int IoRamBaseAddress = 0xD800;
    private const int InputArea = 0xD900;
    private const int OutputArea = 0xDA00;
    private const int SelectedDriveAddress = 0xD810;
    private const int PsramFsValidAddress = 0xD824;

    // REG_FUNCTION_EXECUTE function codes
    private const byte FnCopyDirToPsram = 0x0F;
    private const byte FnCreatePsramDrive = 34;
    private const byte FnGetFirstUsablePsramPos = 35;
    private const byte FnDeletePsramDrive = 36;

    // MSC command codes (REG_USB_MSC_CMD)
    private const byte MscOpen = 0x01;
    private const byte MscClose = 0x02;
    private const byte MscRead = 0x03;
    private const byte MscWrite = 0x04;
    private const byte MscOpenDir = 0x05;
    private const byte MscCloseDir = 0x06;
    private const byte MscReadDir = 0x07;
    private const byte MscWriteSrc = 0x08;
    private const byte MscReadDst = 0x09;
    private const byte MscSeek = 0x0A;
    private const byte MscGetCwd = 0x0B;
    private const byte MscChdir = 0x0C;
    private const byte MscMkdir = 0x0D;
    private const byte MscDelete = 0x0E;
    private const byte MscRename = 0x0F;
    private const byte MscFstat = 0x10;
    private const byte MscFsync = 0x11;
    private const byte MscMountDsk = 0x12;
    private const byte MscUnmountDsk = 0x13;

    private const int DskDrive = 3;

    // FatFS FRESULT subset (0 = OK, everything else is an error the card ORs with $80).
    private const byte FrOk = 0;
    private const byte FrDiskErr = 1;
    private const byte FrIntErr = 2;
    private const byte FrNotReady = 3;
    private const byte FrNoFile = 4;
    private const byte FrNoPath = 5;
    private const byte FrDenied = 7;
    private const byte FrExist = 8;
    private const byte FrInvalidObject = 9;
    private const byte FrWriteProtected = 10;
    private const byte FrInvalidParameter = 19;

    // FatFS attribute flags
    private const byte AmRdo = 0x01;
    private const byte AmDir = 0x10;
    private const byte AmArc = 0x20;

    private const int MaxBlockRead = 1024;   // ROM reads/writes in <=1 KB blocks
    private const int DirEntrySize = 274;    // 256 name + 1 attrib + 4 size + 13 short name
    private const int CasHeaderLength = 128;
    private const int MaxMemoryFileLength = 32 * 1024 * 1024;
    private const byte UsbNothing = 0;
    private const byte UsbMouse = 1;
    private const byte UsbPendrive = 2;

    private sealed class DriveState
    {
        public string Root = string.Empty;
        public bool ReadOnly;
        public string CurrentDir = "/";

        /// <summary>The backing file system: the shared host FS for USB/Flash, the in-memory FS for
        /// PSRAM, or the FAT12 adapter for a mounted DSK image.</summary>
        public required IExpansionFileSystem FileSystem;

        /// <summary>True for the non-host drives (PSRAM, DSK), which use POSIX paths.</summary>
        public bool UsesPosixPaths;

        /// <summary>Non-host drives are ready only once created (PSRAM) or mounted (DSK).</summary>
        public bool Created = true;

        public bool Available => UsesPosixPaths ? Created : !string.IsNullOrEmpty(Root);
    }

    private sealed class OpenFileState
    {
        public required DriveState Drive;
        public required Stream Stream;
        public bool ForWrite;
        public bool IsCas;
        public byte CasType;
        public long DataOffset;
        public long BytesWritten;
    }

    private sealed class DirState
    {
        public required IReadOnlyList<ExpansionFileSystemEntry> Entries;
        public int Index;
    }

    private readonly byte[] _ioRam;
    private readonly Tvc256kMemory _memory;
    private readonly RecordedFileSystem _usbFiles;
    private readonly RecordedFileSystem _flashFiles;
    private readonly IExpansionFileSystem _hostFiles;
    private readonly Tvc256kUsbModeState _usbMode;
    private readonly Tvc256kGraphics _graphics;

    private readonly DriveState?[] _drives = new DriveState?[4];
    private readonly Tvc256kMemoryFileSystem _psramFileSystem = new();
    private readonly Dictionary<uint, OpenFileState> _openFiles = new();
    private readonly Dictionary<uint, DirState> _openDirs = new();

    private uint _nextHandle = 1;
    private byte _mscStatus;
    private byte _driveSelectRegister;
    private byte _paramStart;
    private byte _functionResult;
    // When a multi-execute chain runs, each chained function reads its parameters from this address
    // instead of the REG_FUNCTION_PARAM_START area.
    private int? _paramBaseOverride;

    // Mounted DSK image state: the drive it was read from and the path, for writing back on unmount.
    private int _dskSourceDrive = -1;
    private string _dskSourcePath = string.Empty;

    // Shared diagnostic log (milestone M2 debugging).
    private readonly Tvc256kLogger _logger;

    public Tvc256kFileSystem(
        Tvc256kRegisterFile registers,
        byte[] ioRam,
        Tvc256kMemory memory,
        IExpansionFileSystem fileSystem,
        Tvc256kCardConfig config,
        Tvc256kUsbModeState usbMode,
        Tvc256kGraphics graphics,
        Tvc256kLogger logger)
    {
        _ioRam = ioRam;
        _memory = memory;
        _usbFiles = new RecordedFileSystem(fileSystem, config.UsbFolder ?? string.Empty);
        _flashFiles = new RecordedFileSystem(fileSystem, config.FlashFolder ?? string.Empty);
        _hostFiles = fileSystem;
        _usbMode = usbMode;
        _graphics = graphics;
        _logger = logger;

        _drives[0] = new DriveState { Root = config.UsbFolder ?? string.Empty, ReadOnly = false, FileSystem = _usbFiles };
        // PSRAM (slow-RAM) drive: a writable in-memory store, empty until created/populated.
        _drives[1] = new DriveState { ReadOnly = false, FileSystem = _psramFileSystem, UsesPosixPaths = true, Created = false };
        _drives[2] = new DriveState { Root = config.FlashFolder ?? string.Empty, ReadOnly = true, FileSystem = _flashFiles };
        // DSK drive: a FAT12 .dsk image mounted at run time. The placeholder FS is unused until mounted.
        _drives[3] = new DriveState { ReadOnly = false, FileSystem = new Tvc256kMemoryFileSystem(), UsesPosixPaths = true, Created = false };

        registers.Map(Tvc256kRegisters.REG_FUNCTION_EXECUTE, ReadFunctionExecute, WriteFunctionExecute);
        registers.Map(Tvc256kRegisters.REG_FUNCTION_MULTI_EXECUTE, ReadFunctionExecute, WriteMultiExecute);
        registers.Map(Tvc256kRegisters.REG_FUNCTION_PARAM_START, _ => _paramStart, (_, value) => _paramStart = value);
        registers.MapReadOnly(Tvc256kRegisters.REG_FUNCTION_RESULT, _ => _functionResult);
        registers.MapReadOnly(Tvc256kRegisters.REG_USB_DETECTED, ReadUsbDetected);
        registers.Map(Tvc256kRegisters.REG_USB_MSC_CMD, ReadMscCommand, WriteMscCommand);
        registers.Map(Tvc256kRegisters.REG_DRIVE_SELECT, ReadDriveSelect, WriteDriveSelect);

        _logger.Log($"file system init: usbFolder='{_drives[0]!.Root}' flashFolder='{_drives[2]!.Root}'");
    }

    /// <summary>Set it while the card is installed: the USB and flash drives and the USB port belong to the host.</summary>
    public PortableTvcHostInput? HostInput
    {
        get => _usbFiles.HostInput;
        set
        {
            _usbFiles.HostInput = value;
            _flashFiles.HostInput = value;
        }
    }

    private void Log(string message) => _logger.Log(message);

    /// <summary>Human-readable description of the currently selected drive (for the status pane).</summary>
    public string DescribeActiveDrive()
    {
        byte selected = ReadByte(SelectedDriveAddress);
        return selected switch
        {
            0 => $"USB '{_drives[0]?.Root}'",
            1 => _drives[1]?.Created == true ? "PSRAM" : "PSRAM (empty)",
            2 => $"Flash '{_drives[2]?.Root}'",
            3 => _drives[3]?.Created == true ? "DSK (mounted)" : "DSK (none)",
            _ => $"#{selected}"
        };
    }

    /// <summary>Closes any open files/directories (called when the card is removed).</summary>
    public void CloseAll()
    {
        foreach (OpenFileState file in OpenFilesInOrder)
        {
            try
            {
                file.Stream.Dispose();
            }
            catch
            {
                // ignore errors while tearing down
            }
        }

        _openFiles.Clear();
        _openDirs.Clear();
    }

    /// <summary>
    /// Restores the file subsystem to its power-on state: all open files/dirs closed, the transient
    /// function/command registers cleared, and the active drive back to the default. Drive contents
    /// (the PSRAM cache, a mounted DSK) are left intact, as on the real card.
    /// </summary>
    public void Reset()
    {
        CloseAll();
        _nextHandle = 1;
        _mscStatus = 0;
        _paramStart = 0;
        _functionResult = 0;
        _paramBaseOverride = null;
        _driveSelectRegister = 0;
        WriteByte(SelectedDriveAddress, 0);
    }

    // A closed file gets into its drive, so the order of closing them counts.
    private IEnumerable<OpenFileState> OpenFilesInOrder => _openFiles.OrderBy(file => file.Key).Select(file => file.Value);

    /// <summary>
    /// The drives in memory are part of the state with their contents. Of the drives in host folders, it has the open
    /// files and their positions.
    /// </summary>
    public void SyncState(StateArchive archive)
    {
        foreach (DriveState? drive in _drives)
        {
            drive!.CurrentDir = archive.Sync(drive.CurrentDir);
        }

        archive.Sync(ref _drives[1]!.Created);
        _psramFileSystem.SyncState(archive);
        SyncDsk(archive);
        archive.Sync(ref _nextHandle);
        archive.Sync(ref _mscStatus);
        archive.Sync(ref _driveSelectRegister);
        archive.Sync(ref _paramStart);
        archive.Sync(ref _functionResult);
        SyncOpenFiles(archive);
        SyncOpenDirectories(archive);
    }

    private void SyncDsk(StateArchive archive)
    {
        DriveState drive = _drives[DskDrive]!;
        archive.Sync(ref drive.Created);
        archive.Sync(ref drive.ReadOnly);
        archive.Sync(ref _dskSourceDrive, -1, _drives.Length - 1);
        _dskSourcePath = _dskSourceDrive >= 0 && _drives[_dskSourceDrive]!.FileSystem is RecordedFileSystem files
            ? files.SyncPath(archive, _dskSourcePath)
            : archive.Sync(_dskSourcePath);
        if (drive.Created)
        {
            byte[] image = archive.Sync((drive.FileSystem as Tvc256kDskFileSystem)?.Image ?? [], MaxMemoryFileLength);
            if (archive.IsLoading)
            {
                drive.FileSystem = new Tvc256kDskFileSystem(image);
            }
        }
        else if (archive.IsLoading)
        {
            drive.FileSystem = new Tvc256kMemoryFileSystem();
        }
    }

    private void SyncOpenFiles(StateArchive archive)
    {
        uint[] handles = [.. _openFiles.Keys.Order()];
        int count = archive.Sync(handles.Length);
        if (archive.IsLoading)
        {
            foreach (OpenFileState file in _openFiles.Values)
            {
                RecordedFileSystem.Release(file.Stream);
            }

            _openFiles.Clear();
        }

        for (int i = 0; i < count; i++)
        {
            uint handle = archive.Sync(archive.IsLoading ? 0 : handles[i]);
            OpenFileState? file = archive.IsLoading ? null : _openFiles[handle];
            int driveIndex = Array.IndexOf(_drives, file?.Drive);
            archive.Sync(ref driveIndex, 0, _drives.Length - 1);
            DriveState drive = _drives[driveIndex]!;
            Stream stream = (drive.FileSystem is RecordedFileSystem files
                ? files.SyncStream(archive, file?.Stream)
                : SyncMemoryStream(archive, drive, file?.Stream as Tvc256kMemoryStream))
                ?? throw new InvalidDataException("The saved state has an open file without a name.");
            file ??= new OpenFileState { Drive = drive, Stream = stream };
            archive.Sync(ref file.ForWrite);
            archive.Sync(ref file.IsCas);
            archive.Sync(ref file.CasType);
            archive.Sync(ref file.DataOffset);
            archive.Sync(ref file.BytesWritten);
            _openFiles[handle] = file;
        }
    }

    private static Tvc256kMemoryStream SyncMemoryStream(StateArchive archive, DriveState drive, Tvc256kMemoryStream? stream)
    {
        bool isWritten = archive.Sync(stream?.CanWrite ?? false);
        bool isMounted = archive.Sync(stream?.Drive == drive.FileSystem);
        string path = archive.Sync(stream?.FilePath ?? "");
        byte[] content = archive.Sync(stream?.ToArray() ?? [], MaxMemoryFileLength);
        int position = (int)(stream?.Position ?? 0);
        archive.Sync(ref position, 0, int.MaxValue);
        if (stream is null)
        {
            stream = isWritten ? new Tvc256kMemoryStream(isMounted ? drive.FileSystem : null, path) : new Tvc256kMemoryStream(content);
            if (isWritten)
            {
                stream.Write(content);
            }

            stream.Position = position;
        }

        return stream;
    }

    private void SyncOpenDirectories(StateArchive archive)
    {
        uint[] handles = [.. _openDirs.Keys.Order()];
        int count = archive.Sync(handles.Length);
        if (archive.IsLoading)
        {
            _openDirs.Clear();
        }

        for (int i = 0; i < count; i++)
        {
            uint handle = archive.Sync(archive.IsLoading ? 0 : handles[i]);
            DirState? directory = archive.IsLoading ? null : _openDirs[handle];
            IReadOnlyList<ExpansionFileSystemEntry> entries = RecordedFileSystem.SyncEntries(archive, directory?.Entries ?? []);
            int index = directory?.Index ?? 0;
            archive.Sync(ref index, 0, entries.Count);
            if (archive.IsLoading)
            {
                _openDirs[handle] = new DirState { Entries = entries, Index = index };
            }
        }
    }

    // --- Register handlers ---

    private byte ReadUsbDetected(byte register)
    {
        // 0 = nothing, 1 = mouse, 2 = pendrive. The single USB port is shared: in Mouse mode the
        // pendrive is disconnected and a mouse is reported instead.
        byte value = HostInput?.Read(FindUsbDevice, UsbPendrive) ?? FindUsbDevice();

        Log($"read $D0 usb-detected -> {value}");
        return value;
    }

    private byte FindUsbDevice()
    {
        if (_usbMode.Mode == Tvc256kUsbMode.Mouse)
        {
            return UsbMouse;
        }

        return _drives[0] is { Available: true } usb && _hostFiles.DirectoryExists(usb.Root) ? UsbPendrive : UsbNothing;
    }

    private byte ReadMscCommand(byte register) => _mscStatus;

    private void WriteMscCommand(byte register, byte command)
    {
        // We execute synchronously, so the status is final by the time the ROM polls it.
        byte drive = ReadByte(SelectedDriveAddress);
        try
        {
            byte result = Dispatch(command);
            _mscStatus = result == FrOk ? (byte)0 : (byte)(result | 0x80);
        }
        catch (Exception ex)
        {
            _mscStatus = FrDiskErr | 0x80;
            Log($"cmd ${command:X2} drive={drive} EXCEPTION {ex.GetType().Name}: {ex.Message}");
        }

        Log($"cmd ${command:X2} drive={drive} -> status=${_mscStatus:X2}");
    }

    private byte ReadDriveSelect(byte register) => _driveSelectRegister;

    private void WriteDriveSelect(byte register, byte value)
    {
        // This firmware tracks the active drive in the $D810 IO-RAM shadow, but keep the register
        // consistent too in case a user program uses it directly.
        _driveSelectRegister = value;
        WriteByte(SelectedDriveAddress, value);
    }

    // --- REG_FUNCTION_EXECUTE ($C0) path ---

    private byte ReadFunctionExecute(byte register) => 0xFF; // synchronous, so always "done"

    private void WriteFunctionExecute(byte register, byte code)
    {
        try
        {
            _functionResult = ExecuteFunction(code);
        }
        catch (Exception ex)
        {
            _functionResult = 0x80;
            Log($"func ${code:X2} EXCEPTION {ex.GetType().Name}: {ex.Message}");
        }

        Log($"func ${code:X2} paramStart={_paramStart} -> result=${_functionResult:X2}");
    }

    private byte ExecuteFunction(byte code)
    {
        // Graphics drawing primitives ($C0 functions) are handled by the graphics engine.
        if (_graphics.TryExecute(code, ParamBase(), out byte graphicsResult))
        {
            return graphicsResult;
        }

        // $81-$93 are the file functions (128 + MSC command): the direct file API for programs that
        // want multiple open files. They pass parameters through the mapped buffer instead of IO RAM.
        if (code is >= 0x81 and <= 0x93)
        {
            return ExecuteFileFunction(code);
        }

        return code switch
        {
            FnCopyDirToPsram => CopyDirToPsram(),
            FnCreatePsramDrive => CreatePsramDrive(),
            FnGetFirstUsablePsramPos => GetFirstUsablePsramPos(),
            FnDeletePsramDrive => DeletePsramDrive(),
            _ => 0x80 // not implemented yet -> error (bit 7 set)
        };
    }

    /// <summary>TVC address of the mapped parameter buffer selected by REG_FUNCTION_PARAM_START.</summary>
    private int ParamBase()
    {
        if (_paramBaseOverride is int overrideBase)
        {
            return overrideBase;
        }

        return _paramStart < 128
            ? 0x8000 + (_paramStart * 128)
            : 0xC000 + ((_paramStart - 128) * 128);
    }

    // --- REG_FUNCTION_MULTI_EXECUTE ($C6) path ---

    private const byte ParamSizeUnregistered = 0xFF; // marks a function code the card does not know

    // Parameter-block length per function code, from the reference firmware's init_routines(). Values
    // with bit 7 set are variable-length markers resolved by GetVariableParamSize (matches the
    // firmware's getFunctionParamSize). 0xFF = the code is not a registered function.
    private static readonly byte[] FunctionParamSize = BuildFunctionParamSizeTable();

    private static byte[] BuildFunctionParamSizeTable()
    {
        var table = new byte[256];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = ParamSizeUnregistered;
        }

        // Graphics / memory / text primitives (codes 0-36).
        byte[] baseSizes =
        {
            0, 0, 1, 1, 2, 0x80, 0x80, 0, 1, 0,    // 0-9
            2, 7, 9, 9, 9, 0x81, 8, 12, 12, 6,     // 10-19
            6, 0, 1, 2, 2, 8, 6, 6, 0x82, 2,       // 20-29
            6, 6, 9, 18, 2, 0, 0                    // 30-36
        };
        for (int i = 0; i < baseSizes.Length; i++)
        {
            table[i] = baseSizes[i];
        }

        // File functions ($81-$93 = 128 + MSC command).
        table[128 + MscOpen] = 0x83;
        table[128 + MscClose] = 4;
        table[128 + MscRead] = 6;
        table[128 + MscWrite] = 0x84;
        table[128 + MscOpenDir] = 0x81;
        table[128 + MscCloseDir] = 4;
        table[128 + MscReadDir] = 4;
        table[128 + MscWriteSrc] = 10;
        table[128 + MscReadDst] = 10;
        table[128 + MscSeek] = 8;
        table[128 + MscGetCwd] = 0;
        table[128 + MscChdir] = 0x81;
        table[128 + MscMkdir] = 0x81;
        table[128 + MscDelete] = 0x81;
        table[128 + MscRename] = 0x85;
        table[128 + MscFstat] = 0x81;
        table[128 + MscFsync] = 4;
        table[128 + MscMountDsk] = 0x81;
        table[128 + MscUnmountDsk] = 0;
        return table;
    }

    /// <summary>
    /// Executes a chain of <paramref name="count"/> function calls packed in the parameter area: each is
    /// a function code followed by its parameter block. A call runs only if the previous returned 0; the
    /// chain stops at the first failure. Mirrors the reference firmware's multi_execute.
    /// </summary>
    private void WriteMultiExecute(byte register, byte count)
    {
        int pointer = ParamBase();
        byte result = 0;

        try
        {
            for (int index = 1; index <= count; index++)
            {
                byte code = _memory.ReadMappedByte(pointer);
                pointer++;

                byte paramSize = FunctionParamSize[code];
                if (paramSize == ParamSizeUnregistered)
                {
                    result = (byte)(0x80 + index); // unknown function code
                    break;
                }

                int actualSize = ResolveParamSize(pointer, paramSize);

                _paramBaseOverride = pointer;
                byte callResult;
                try
                {
                    callResult = ExecuteFunction(code);
                }
                finally
                {
                    _paramBaseOverride = null;
                }

                if (callResult != 0)
                {
                    // The failing call's error code is written to the start of the parameter area.
                    _memory.WriteMappedByte(ParamBase(), callResult);
                    result = (byte)index;
                    break;
                }

                pointer += actualSize;
            }
        }
        catch (Exception ex)
        {
            _paramBaseOverride = null;
            result = 0x80;
            Log($"multi $C6 count={count} EXCEPTION {ex.GetType().Name}: {ex.Message}");
        }

        _functionResult = result;
        Log($"multi $C6 count={count} -> result=${result:X2}");
    }

    /// <summary>Resolves a variable-length parameter block size (firmware getFunctionParamSize).</summary>
    private int ResolveParamSize(int bufAddress, byte paramSize)
    {
        if ((paramSize & 0x80) == 0)
        {
            return paramSize;
        }

        switch (paramSize)
        {
            case 0x80: // C string, NUL terminated
            {
                const int lastAddress = 0xFFFF;
                for (int end = bufAddress; end <= lastAddress; end++)
                {
                    if (_memory.ReadMappedByte(end) == 0)
                    {
                        return end - bufAddress + 1;
                    }
                }

                throw new InvalidDataException("The text of a chained call has no end.");
            }

            case 0x81: // TVC (Pascal) string: length byte + characters
                return _memory.ReadMappedByte(bufAddress) + 1;

            case 0x82: // draw multi-line: pointCount * 4
                return _memory.ReadMappedByte(bufAddress) * 4;

            case 0x83: // open file: name length at offset 3, + 3 header bytes
                return _memory.ReadMappedByte(bufAddress + 3) + 3;

            case 0x84: // write file: 4 + 2 + 16-bit data length at offset 4
                return 4 + 2 + (_memory.ReadMappedByte(bufAddress + 4) | (_memory.ReadMappedByte(bufAddress + 5) << 8));

            case 0x85: // rename / delete: two Pascal strings back to back
            {
                int size = _memory.ReadMappedByte(bufAddress) + 1;
                size += _memory.ReadMappedByte(bufAddress + size) + 1;
                return size;
            }

            default:
                return 1;
        }
    }

    private int InputIndex => InputArea - IoRamBaseAddress;
    private int OutputIndex => OutputArea - IoRamBaseAddress;

    private void CopyMappedToInput(int paramBase, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ioRam[InputIndex + i] = _memory.ReadMappedByte(paramBase + i);
        }
    }

    private void CopyOutputToMapped(int paramBase, int mappedOffset, int outputOffset, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _memory.WriteMappedByte(paramBase + mappedOffset + i, _ioRam[OutputIndex + outputOffset + i]);
        }
    }

    /// <summary>
    /// Executes a $C0 file function ($81-$93 = 128 + MSC command). Each one marshals its parameters
    /// from the mapped buffer into the shared IO-RAM input area, runs the same command as the MSC
    /// ($D6) path, then copies the results back into the mapped buffer (per the reference tvcfunc_*).
    /// </summary>
    private byte ExecuteFileFunction(byte code)
    {
        int pb = ParamBase();
        switch (code)
        {
            case 0x81: // open_file: [0]mode [1]type [2]namelen [3..]name -> [0]handle(4) [4]size(4) [8]namelen [9..]name
            {
                int nameLen = _memory.ReadMappedByte(pb + 2);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 3 + nameLen);
                DriveState? drive = RequireSelectedDrive(out byte error);
                if (drive is null)
                {
                    return error;
                }

                byte result = CmdOpen(drive);
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 0, 0, 9 + _ioRam[OutputIndex + 8]);
                }

                return result;
            }

            case 0x82: // close_file: [0]handle(4)
                CopyMappedToInput(pb, 4);
                return CmdClose();

            case 0x83: // read_file: [0]handle(4) [4]len(2) -> [4]read(2) [6..]data
            {
                CopyMappedToInput(pb, 6);
                byte result = CmdRead();
                if (result == FrOk)
                {
                    int readBytes = _ioRam[OutputIndex] | (_ioRam[OutputIndex + 1] << 8);
                    CopyOutputToMapped(pb, 4, 0, 2);         // bytes read -> [4]
                    CopyOutputToMapped(pb, 6, 2, readBytes); // data -> [6..]
                }

                return result;
            }

            case 0x84: // write_file: [0]handle(4) [4]len(2) [6..]data -> [4]written(2)
            {
                int length = _memory.ReadMappedByte(pb + 4) | (_memory.ReadMappedByte(pb + 5) << 8);
                CopyMappedToInput(pb, 6 + length);
                byte result = CmdWrite();
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 4, 0, 2);
                }

                return result;
            }

            case 0x85: // open_dir: [0]namelen [1..]name -> [0]handle(4)
            {
                int nameLen = _memory.ReadMappedByte(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                DriveState? drive = RequireSelectedDrive(out byte error);
                if (drive is null)
                {
                    return error;
                }

                byte result = CmdOpenDir(drive);
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 0, 0, 4);
                }

                return result;
            }

            case 0x86: // close_dir: [0]handle(4)
                CopyMappedToInput(pb, 4);
                return CmdCloseDir();

            case 0x87: // read_dir: [0]handle(4) -> [4]dir entry (274 bytes)
            {
                CopyMappedToInput(pb, 4);
                byte result = CmdReadDir();
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 4, 0, DirEntrySize);
                }

                return result;
            }

            case 0x88: // write_file_source: [0]handle(4) [4]len(3) [7]src(3) -> [4]written(3)
            {
                CopyMappedToInput(pb, 10);
                byte result = CmdWriteSource();
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 4, 0, 3);
                }

                return result;
            }

            case 0x89: // read_file_dest: [0]handle(4) [4]len(3) [7]dst(3) -> [4]read(3)
            {
                CopyMappedToInput(pb, 10);
                byte result = CmdReadDest();
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 4, 0, 3);
                }

                return result;
            }

            case 0x8A: // file_seek: [0]handle(4) [4]position(4)
                CopyMappedToInput(pb, 8);
                return CmdSeek();

            case 0x8B: // getcwd: -> [0]cwd (pascal string)
            {
                DriveState? drive = RequireSelectedDrive(out byte error);
                if (drive is null)
                {
                    return error;
                }

                byte result = CmdGetCwd(drive);
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 0, 0, 1 + _ioRam[OutputIndex]);
                }

                return result;
            }

            case 0x8C: // chdir: [0]namelen [1..]name
            {
                int nameLen = _memory.ReadMappedByte(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                DriveState? drive = RequireSelectedDrive(out byte error);
                return drive is null ? error : CmdChdir(drive);
            }

            case 0x8D: // mkdir: [0]namelen [1..]name
            {
                int nameLen = _memory.ReadMappedByte(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                DriveState? drive = RequireSelectedDrive(out byte error);
                return drive is null ? error : CmdMkdir(drive);
            }

            case 0x8E: // delete: [0]namelen [1..]name
            {
                int nameLen = _memory.ReadMappedByte(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                DriveState? drive = RequireSelectedDrive(out byte error);
                return drive is null ? error : CmdDelete(drive);
            }

            case 0x8F: // rename: [0]fromlen [1..]from [fromlen+1]tolen [..]to
            {
                int fromLen = _memory.ReadMappedByte(pb);
                int toLen = _memory.ReadMappedByte(pb + 1 + fromLen);
                CopyMappedToInput(pb, fromLen + toLen + 2);
                DriveState? drive = RequireSelectedDrive(out byte error);
                return drive is null ? error : CmdRename(drive);
            }

            case 0x90: // fstat: [0]namelen [1..]name -> [0]name(pascal) [0x100]size(4) [0x104]attrib(1)
            {
                int nameLen = _memory.ReadMappedByte(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                DriveState? drive = RequireSelectedDrive(out byte error);
                if (drive is null)
                {
                    return error;
                }

                byte result = CmdGetStat(drive);
                if (result == FrOk)
                {
                    CopyOutputToMapped(pb, 0, 0, 1 + _ioRam[OutputIndex]); // name (pascal)
                    CopyOutputToMapped(pb, 0x100, 257, 4);                 // size
                    CopyOutputToMapped(pb, 0x104, 256, 1);                 // attributes
                }

                return result;
            }

            case 0x91: // sync
                return CmdSync();

            case 0x92: // mount_dsk: [0]namelen [1..]name
            {
                int nameLen = _memory.ReadMappedByte(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                return CmdMountDsk();
            }

            case 0x93: // unmount_dsk
                return CmdUnmountDsk();

            default:
                return 0x80;
        }
    }

    private DriveState? RequireSelectedDrive(out byte error)
    {
        DriveState? drive = GetSelectedDrive();
        if (drive is null || !drive.Available)
        {
            error = FrNotReady;
            return null;
        }

        error = FrOk;
        return drive;
    }

    /// <summary>
    /// Function $0F: copies the files of a USB directory into the read-only PSRAM (slow-RAM) cache
    /// drive, then switches the active drive to it. The directory name is a TVC pascal string in the
    /// param area (mapped U2/U3 RAM at REG_FUNCTION_PARAM_START); an empty name means the current dir.
    /// </summary>
    private byte CopyDirToPsram()
    {
        DriveState usb = _drives[0]!;
        if (!usb.Available)
        {
            return FrNotReady | 0x80;
        }

        int paramBase = ParamBase();

        int length = _memory.ReadMappedByte(paramBase);
        var nameBuilder = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            nameBuilder.Append((char)_memory.ReadMappedByte(paramBase + 1 + i));
        }

        string tvcPath = length == 0 ? usb.CurrentDir : nameBuilder.ToString();
        (string hostPath, string _) = ResolvePath(usb, tvcPath);
        if (!_usbFiles.DirectoryExists(hostPath))
        {
            Log($"  copy_dir_to_psram path='{tvcPath}' host='{hostPath}' -> NO PATH");
            return FrNoPath | 0x80;
        }

        _psramFileSystem.Clear();
        int count = 0;
        foreach (ExpansionFileSystemEntry entry in _usbFiles.EnumerateEntries(hostPath))
        {
            if (entry.IsDirectory)
            {
                continue;
            }

            _psramFileSystem.WriteAllBytes("/" + entry.Name.ToLowerInvariant(), _usbFiles.ReadAllBytes(entry.FullPath));
            count++;
        }

        DriveState psram = _drives[1]!;
        psram.Created = true;
        psram.CurrentDir = "/";

        WriteByte(SelectedDriveAddress, 1); // switch active drive to PSRAM ($D810)
        WriteByte(PsramFsValidAddress, 1);  // mark the PSRAM file system valid ($D824)

        Log($"  copy_dir_to_psram path='{tvcPath}' host='{hostPath}' -> loaded {count} files");
        return FrOk;
    }

    /// <summary>Function $22 (34): creates an empty writable PSRAM drive.</summary>
    private byte CreatePsramDrive()
    {
        int blocks = _memory.ReadMappedByte(ParamBase()) | (_memory.ReadMappedByte(ParamBase() + 1) << 8);
        if (blocks > 2048)
        {
            return 255; // more than the 8 MB PSRAM can hold
        }

        _psramFileSystem.Clear();
        DriveState psram = _drives[1]!;
        psram.Created = true;
        psram.CurrentDir = "/";
        WriteByte(PsramFsValidAddress, 1);
        return FrOk;
    }

    /// <summary>Function $23 (35): returns the first usable PSRAM position (0 - the whole area is free).</summary>
    private byte GetFirstUsablePsramPos()
    {
        int paramBase = ParamBase();
        _memory.WriteMappedByte(paramBase, 0);
        _memory.WriteMappedByte(paramBase + 1, 0);
        _memory.WriteMappedByte(paramBase + 2, 0);
        return FrOk;
    }

    /// <summary>Function $24 (36): destroys the PSRAM drive and frees the area.</summary>
    private byte DeletePsramDrive()
    {
        _psramFileSystem.Clear();
        DriveState psram = _drives[1]!;
        psram.Created = false;
        psram.CurrentDir = "/";
        WriteByte(PsramFsValidAddress, 0);
        return FrOk;
    }

    // --- Command dispatch ---

    private byte Dispatch(byte command)
    {
        // Mount/unmount operate on the DSK drive using the currently selected drive as the source, so
        // they are handled before the normal "selected drive must be available" check.
        if (command == MscMountDsk)
        {
            return CmdMountDsk();
        }

        if (command == MscUnmountDsk)
        {
            return CmdUnmountDsk();
        }

        DriveState? drive = GetSelectedDrive();
        if (drive is null || !drive.Available)
        {
            return FrNotReady;
        }

        return command switch
        {
            MscOpen => CmdOpen(drive),
            MscClose => CmdClose(),
            MscRead => CmdRead(),
            MscWrite => CmdWrite(),
            MscOpenDir => CmdOpenDir(drive),
            MscCloseDir => CmdCloseDir(),
            MscReadDir => CmdReadDir(),
            MscSeek => CmdSeek(),
            MscGetCwd => CmdGetCwd(drive),
            MscChdir => CmdChdir(drive),
            MscMkdir => CmdMkdir(drive),
            MscDelete => CmdDelete(drive),
            MscRename => CmdRename(drive),
            MscReadDst => CmdReadDest(),
            MscWriteSrc => CmdWriteSource(),
            MscFstat => CmdGetStat(drive),
            MscFsync => CmdSync(),
            _ => FrInvalidParameter
        };
    }

    private DriveState? GetSelectedDrive()
    {
        byte selected = ReadByte(SelectedDriveAddress);
        return selected < _drives.Length ? _drives[selected] : null;
    }

    // --- File commands ---

    private byte CmdOpen(DriveState drive)
    {
        byte mode = ReadByte(InputArea);
        byte type = ReadByte(InputArea + 1);
        string name = ReadPascalString(InputArea + 2);

        bool forWrite = (mode & 0x1E) != 0; // any of WRITE/CREATE_NEW/CREATE_ALWAYS/OPEN_ALWAYS/APPEND
        Log($"  open mode=${mode:X2} type=${type:X2} name='{name}' write={forWrite} root='{drive.Root}'");
        return forWrite ? OpenForWrite(drive, mode, type, name) : OpenForRead(drive, name);
    }

    private byte OpenForRead(DriveState drive, string name)
    {
        (string hostPath, string foundName)? found = FindReadFile(drive, name);
        if (found is null)
        {
            return FrNoFile;
        }

        Stream stream = drive.FileSystem.OpenFile(found.Value.hostPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long dataOffset = 0;
        if (HasCasExtension(found.Value.hostPath))
        {
            dataOffset = Math.Min(CasHeaderLength, stream.Length);
            stream.Seek(dataOffset, SeekOrigin.Begin);
        }

        uint handle = RegisterFile(new OpenFileState
        {
            Drive = drive,
            Stream = stream,
            ForWrite = false,
            IsCas = HasCasExtension(found.Value.hostPath),
            DataOffset = dataOffset
        });

        WriteUInt32(OutputArea, handle);
        WriteUInt32(OutputArea + 4, (uint)(stream.Length - dataOffset));
        WriteResultFileName(OutputArea + 8, found.Value.foundName);
        return FrOk;
    }

    private byte OpenForWrite(DriveState drive, byte mode, byte type, string name)
    {
        if (drive.ReadOnly)
        {
            return FrWriteProtected;
        }

        if (name.Length == 0)
        {
            name = "NONAME.CAS";
        }

        string relative = EnsureCasExtensionIfNone(name);
        (string hostPath, string _) = ResolvePath(drive, relative);

        bool exists = drive.FileSystem.FileExists(hostPath);
        bool createNew = (mode & 0x04) != 0;
        if (createNew && exists)
        {
            return FrExist;
        }

        Stream stream = drive.FileSystem.OpenFile(hostPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);

        bool isCas = HasCasExtension(hostPath) && (type == 0x01 || type == 0x11);
        long bytesWritten = 0;
        if (isCas)
        {
            byte[] header = new byte[CasHeaderLength];
            header[0] = type;
            stream.Write(header, 0, header.Length);
            bytesWritten = CasHeaderLength;
        }

        uint handle = RegisterFile(new OpenFileState
        {
            Drive = drive,
            Stream = stream,
            ForWrite = true,
            IsCas = isCas,
            CasType = type,
            BytesWritten = bytesWritten
        });

        WriteUInt32(OutputArea, handle);
        return FrOk;
    }

    private byte CmdRead()
    {
        uint handle = ReadUInt32(InputArea);
        int size = Math.Min((int)ReadUInt16(InputArea + 4), MaxBlockRead);

        if (!_openFiles.TryGetValue(handle, out OpenFileState? file) || file.ForWrite)
        {
            return FrInvalidObject;
        }

        if (size == 0)
        {
            size = MaxBlockRead;
        }

        byte[] buffer = new byte[size];
        int read = ReadExactlyAvailable(file.Stream, buffer, size);

        WriteUInt16(OutputArea, (ushort)read);
        Array.Copy(buffer, 0, _ioRam, OutputArea + 2 - IoRamBaseAddress, read);
        return FrOk;
    }

    private byte CmdWrite()
    {
        uint handle = ReadUInt32(InputArea);
        int size = ReadUInt16(InputArea + 4);

        if (!_openFiles.TryGetValue(handle, out OpenFileState? file) || !file.ForWrite)
        {
            return FrInvalidObject;
        }

        file.Stream.Write(_ioRam, InputArea + 6 - IoRamBaseAddress, size);
        file.BytesWritten += size;

        WriteUInt16(OutputArea, (ushort)size);
        return FrOk;
    }

    private byte CmdClose()
    {
        uint handle = ReadUInt32(InputArea);
        if (!_openFiles.TryGetValue(handle, out OpenFileState? file))
        {
            return FrInvalidObject;
        }

        if (file.ForWrite && file.IsCas)
        {
            // Update the CAS UPM header block counters.
            long dataLength = file.BytesWritten;
            file.Stream.Seek(2, SeekOrigin.Begin);
            file.Stream.WriteByte((byte)((dataLength / 128) % 256));
            file.Stream.WriteByte((byte)((dataLength / 128) / 256));
            file.Stream.WriteByte((byte)(dataLength % 128));
        }

        file.Stream.Flush();
        file.Stream.Dispose();
        _openFiles.Remove(handle);
        return FrOk;
    }

    private byte CmdSeek()
    {
        uint handle = ReadUInt32(InputArea);
        uint position = ReadUInt32(InputArea + 4);
        if (!_openFiles.TryGetValue(handle, out OpenFileState? file))
        {
            return FrInvalidObject;
        }

        file.Stream.Seek(file.DataOffset + position, SeekOrigin.Begin);
        return FrOk;
    }

    private byte CmdReadDest()
    {
        uint handle = ReadUInt32(InputArea);
        int size = (int)(ReadUInt32(InputArea + 4) & 0x00FFFFFF);
        int destination = (int)(ReadUInt32(InputArea + 7) & 0x00FFFFFF);

        if (!_openFiles.TryGetValue(handle, out OpenFileState? file) || file.ForWrite)
        {
            return FrInvalidObject;
        }

        byte[] fastRam = _memory.FastRam;
        if (destination < 0 || destination + size > fastRam.Length)
        {
            return FrInvalidParameter;
        }

        int read = ReadExactlyAvailable(file.Stream, fastRam, size, destination);
        WriteUInt24(OutputArea, read);
        Log($"  read_dest dst=${destination:X6} size={size} -> {read}");
        return FrOk;
    }

    private byte CmdWriteSource()
    {
        uint handle = ReadUInt32(InputArea);
        int size = (int)(ReadUInt32(InputArea + 4) & 0x00FFFFFF);
        int source = (int)(ReadUInt32(InputArea + 7) & 0x00FFFFFF);

        if (!_openFiles.TryGetValue(handle, out OpenFileState? file) || !file.ForWrite)
        {
            return FrInvalidObject;
        }

        byte[] fastRam = _memory.FastRam;
        if (source < 0 || source + size > fastRam.Length)
        {
            return FrInvalidParameter;
        }

        file.Stream.Write(fastRam, source, size);
        file.BytesWritten += size;
        WriteUInt24(OutputArea, size);
        return FrOk;
    }

    // --- Directory commands ---

    private byte CmdOpenDir(DriveState drive)
    {
        string name = ReadPascalString(InputArea);

        (string hostPath, string _) = ResolvePath(drive, name);
        if (!drive.FileSystem.DirectoryExists(hostPath))
        {
            Log($"  opendir name='{name}' host='{hostPath}' -> NO PATH");
            return FrNoPath;
        }

        IReadOnlyList<ExpansionFileSystemEntry> entries = drive.FileSystem.EnumerateEntries(hostPath);

        uint handle = _nextHandle++;
        _openDirs[handle] = new DirState { Entries = entries };
        WriteUInt32(OutputArea, handle);
        Log($"  opendir name='{name}' host='{hostPath}' -> handle={handle} entries={entries.Count}");
        return FrOk;
    }

    private byte CmdReadDir()
    {
        uint handle = ReadUInt32(InputArea);
        if (!_openDirs.TryGetValue(handle, out DirState? dir))
        {
            return FrInvalidObject;
        }

        int outputIndex = OutputArea - IoRamBaseAddress;
        Array.Clear(_ioRam, outputIndex, DirEntrySize);

        if (dir.Index >= dir.Entries.Count)
        {
            // End of listing: zero-length name signals the ROM to stop.
            WriteByte(OutputArea, 0);
            return FrOk;
        }

        ExpansionFileSystemEntry entry = dir.Entries[dir.Index++];
        WriteResultFileName(OutputArea, entry.Name);
        WriteByte(OutputArea + 256, entry.IsDirectory ? AmDir : AmArc);
        WriteUInt32(OutputArea + 257, (uint)entry.Length);

        if (entry.Name.Length > 12)
        {
            WriteResultFileName(OutputArea + 261, ShortFilenameHelper.ToShortName(entry.Name), 12);
        }

        return FrOk;
    }

    private byte CmdCloseDir()
    {
        uint handle = ReadUInt32(InputArea);
        _openDirs.Remove(handle);
        return FrOk;
    }

    private byte CmdGetCwd(DriveState drive)
    {
        WriteResultFileName(OutputArea, drive.CurrentDir);
        return FrOk;
    }

    private byte CmdChdir(DriveState drive)
    {
        string name = ReadPascalString(InputArea);
        (string hostPath, string posixAbsolute) = ResolvePath(drive, name);
        if (!drive.FileSystem.DirectoryExists(hostPath))
        {
            return FrNoPath;
        }

        drive.CurrentDir = posixAbsolute;
        return FrOk;
    }

    private byte CmdMkdir(DriveState drive)
    {
        if (drive.ReadOnly)
        {
            return FrWriteProtected;
        }

        string name = ReadPascalString(InputArea);
        (string hostPath, string _) = ResolvePath(drive, name);
        if (drive.FileSystem.DirectoryExists(hostPath))
        {
            return FrExist;
        }

        drive.FileSystem.CreateDirectory(hostPath);
        return FrOk;
    }

    private byte CmdDelete(DriveState drive)
    {
        if (drive.ReadOnly)
        {
            return FrWriteProtected;
        }

        string name = ReadPascalString(InputArea);
        (string hostPath, string _) = ResolvePath(drive, name);

        if (drive.FileSystem.FileExists(hostPath))
        {
            drive.FileSystem.DeleteFile(hostPath);
            return FrOk;
        }

        if (drive.FileSystem.DirectoryExists(hostPath))
        {
            drive.FileSystem.DeleteDirectory(hostPath);
            return FrOk;
        }

        return FrNoFile;
    }

    private byte CmdRename(DriveState drive)
    {
        if (drive.ReadOnly)
        {
            return FrWriteProtected;
        }

        int fromLength = ReadByte(InputArea);
        string from = ReadPascalString(InputArea);
        string to = ReadPascalString(InputArea + 1 + fromLength);

        (string fromHost, string _) = ResolvePath(drive, from);
        (string toHost, string _) = ResolvePath(drive, to);

        if (drive.UsesPosixPaths)
        {
            if (!drive.FileSystem.FileExists(fromHost) && !drive.FileSystem.DirectoryExists(fromHost))
            {
                return FrNoFile;
            }

            switch (drive.FileSystem)
            {
                case Tvc256kMemoryFileSystem memory:
                    memory.Rename(fromHost, toHost);
                    break;
                case Tvc256kDskFileSystem dsk:
                    dsk.Rename(fromHost, toHost);
                    break;
            }

            return FrOk;
        }

        return ((RecordedFileSystem)drive.FileSystem).Move(fromHost, toHost) ? FrOk : FrNoFile;
    }

    private byte CmdGetStat(DriveState drive)
    {
        string name = ReadPascalString(InputArea);
        (string hostPath, string _) = ResolvePath(drive, name);

        int outputIndex = OutputArea - IoRamBaseAddress;
        Array.Clear(_ioRam, outputIndex, DirEntrySize);

        if (drive.FileSystem.FileExists(hostPath))
        {
            using Stream file = drive.FileSystem.OpenFile(hostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            WriteResultFileName(OutputArea, GetLeafName(hostPath));
            WriteByte(OutputArea + 256, AmArc);
            WriteUInt32(OutputArea + 257, (uint)file.Length);
            return FrOk;
        }

        if (drive.FileSystem.DirectoryExists(hostPath))
        {
            WriteResultFileName(OutputArea, GetLeafName(name));
            WriteByte(OutputArea + 256, AmDir);
            return FrOk;
        }

        return FrNoFile;
    }

    private byte CmdSync()
    {
        foreach (OpenFileState file in OpenFilesInOrder)
        {
            if (file.ForWrite)
            {
                file.Stream.Flush();
            }
        }

        return FrOk;
    }

    // --- DSK mount / unmount ($12 / $13) ---

    private byte CmdMountDsk()
    {
        string name = ReadPascalString(InputArea);
        if (name.Length == 0)
        {
            return FrInvalidParameter;
        }

        int sourceIndex = ReadByte(SelectedDriveAddress);
        if (sourceIndex == DskDrive || sourceIndex >= _drives.Length)
        {
            return FrInvalidParameter;
        }

        DriveState? source = _drives[sourceIndex];
        if (source is null || !source.Available)
        {
            return FrNotReady;
        }

        (string hostPath, string _) = ResolvePath(source, name);
        if (!source.FileSystem.FileExists(hostPath))
        {
            Log($"  mount dsk name='{name}' host='{hostPath}' -> NO FILE");
            return FrNoFile;
        }

        Tvc256kDskFileSystem dsk;
        try
        {
            dsk = new Tvc256kDskFileSystem(source.FileSystem.ReadAllBytes(hostPath));
        }
        catch (Exception ex)
        {
            Log($"  mount dsk name='{name}' -> not a valid FAT12 image: {ex.Message}");
            return FrDiskErr;
        }

        DriveState dskDrive = _drives[DskDrive]!;
        dskDrive.FileSystem = dsk;
        dskDrive.ReadOnly = source.ReadOnly; // a .dsk on a read-only drive stays read-only
        dskDrive.Created = true;
        dskDrive.CurrentDir = "/";
        _dskSourceDrive = sourceIndex;
        _dskSourcePath = hostPath;

        Log($"  mount dsk name='{name}' source-drive={sourceIndex} -> mounted");
        return FrOk;
    }

    private byte CmdUnmountDsk()
    {
        DriveState dskDrive = _drives[DskDrive]!;
        if (!dskDrive.Created)
        {
            return FrDiskErr; // nothing mounted
        }

        // Write the (possibly modified) image back to the source .dsk, unless the source is read-only.
        if (dskDrive.FileSystem is Tvc256kDskFileSystem dsk &&
            _dskSourceDrive >= 0 && _dskSourceDrive < _drives.Length &&
            _drives[_dskSourceDrive] is { ReadOnly: false } source)
        {
            try
            {
                source.FileSystem.WriteAllBytes(_dskSourcePath, dsk.Image);
            }
            catch (Exception ex)
            {
                Log($"  unmount dsk write-back failed: {ex.Message}");
            }
        }

        dskDrive.Created = false;
        dskDrive.FileSystem = new Tvc256kMemoryFileSystem(); // placeholder until the next mount
        dskDrive.CurrentDir = "/";

        // Per the 2026-08-07 doc: only if the DSK drive was the active drive, switch the active drive
        // back to the one the .dsk was mounted from.
        if (ReadByte(SelectedDriveAddress) == DskDrive && _dskSourceDrive >= 0)
        {
            WriteByte(SelectedDriveAddress, (byte)_dskSourceDrive);
        }

        Log($"  unmount dsk -> ok (source drive {_dskSourceDrive})");
        _dskSourceDrive = -1;
        _dskSourcePath = string.Empty;
        return FrOk;
    }

    // --- Path resolution ---

    private (string hostPath, string foundName)? FindReadFile(DriveState drive, string name)
    {
        string leaf = GetLeafName(name);
        string directoryPart = name.Length > leaf.Length ? name[..^leaf.Length] : string.Empty;
        (string dirHost, string _) = ResolvePath(drive, directoryPart.Length == 0 ? "." : directoryPart);

        // Empty name -> first .cas file in the directory.
        if (leaf.Length == 0)
        {
            return FindFirstMatch(drive.FileSystem, dirHost, string.Empty, requireCas: true);
        }

        // Wildcard -> first file whose name starts with the prefix.
        if (leaf.EndsWith("*", StringComparison.Ordinal))
        {
            return FindFirstMatch(drive.FileSystem, dirHost, leaf[..^1], requireCas: false);
        }

        string exact = CombineHost(dirHost, leaf);
        if (drive.FileSystem.FileExists(exact))
        {
            return (exact, leaf);
        }

        if (!Path.HasExtension(leaf))
        {
            string withCas = CombineHost(dirHost, leaf + ".CAS");
            if (drive.FileSystem.FileExists(withCas))
            {
                return (withCas, leaf + ".CAS");
            }
        }

        return null;
    }

    private static (string hostPath, string foundName)? FindFirstMatch(IExpansionFileSystem fileSystem, string dirHost, string prefix, bool requireCas)
    {
        foreach (ExpansionFileSystemEntry entry in fileSystem.EnumerateEntries(dirHost))
        {
            if (entry.IsDirectory)
            {
                continue;
            }

            if (requireCas && !HasCasExtension(entry.Name))
            {
                continue;
            }

            if (prefix.Length == 0 || entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (entry.FullPath, entry.Name);
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a TVC path (absolute "/..." or relative to the drive's current directory) into a
    /// host path and its normalized POSIX absolute form, clamping ".." at the drive root.
    /// </summary>
    private (string hostPath, string posixAbsolute) ResolvePath(DriveState drive, string tvcPath)
    {
        var parts = new List<string>();
        string combined = tvcPath.StartsWith("/", StringComparison.Ordinal)
            ? tvcPath
            : drive.CurrentDir + "/" + tvcPath;

        foreach (string segment in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }

                continue;
            }

            parts.Add(segment);
        }

        string posixAbsolute = "/" + string.Join("/", parts);
        if (drive.UsesPosixPaths)
        {
            // The PSRAM/DSK file systems are keyed by POSIX absolute paths.
            return (posixAbsolute, posixAbsolute);
        }

        string hostPath = parts.Count == 0 ? drive.Root : CombineHost(drive.Root, string.Join("/", parts));
        return (hostPath, posixAbsolute);
    }

    private static string CombineHost(string root, string relative)
    {
        // Path.Combine tolerates forward-slash separators on every platform.
        return string.IsNullOrEmpty(relative) ? root : Path.Combine(root, relative);
    }

    private static string GetLeafName(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static bool HasCasExtension(string path)
    {
        return Path.GetExtension(path).Equals(".cas", StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureCasExtensionIfNone(string name)
    {
        return Path.HasExtension(name) ? name : name + ".CAS";
    }

    private uint RegisterFile(OpenFileState state)
    {
        uint handle = _nextHandle++;
        _openFiles[handle] = state;
        return handle;
    }

    private static int ReadExactlyAvailable(Stream stream, byte[] buffer, int count, int offset = 0)
    {
        int total = 0;
        while (total < count)
        {
            int read = stream.Read(buffer, offset + total, count - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    // --- IO RAM helpers (absolute $Dxxx addresses) ---

    private byte ReadByte(int address) => _ioRam[address - IoRamBaseAddress];

    private void WriteByte(int address, byte value) => _ioRam[address - IoRamBaseAddress] = value;

    private ushort ReadUInt16(int address) => (ushort)(ReadByte(address) | (ReadByte(address + 1) << 8));

    private uint ReadUInt32(int address) =>
        (uint)(ReadByte(address) | (ReadByte(address + 1) << 8) | (ReadByte(address + 2) << 16) | (ReadByte(address + 3) << 24));

    private void WriteUInt16(int address, ushort value)
    {
        WriteByte(address, (byte)value);
        WriteByte(address + 1, (byte)(value >> 8));
    }

    private void WriteUInt24(int address, int value)
    {
        WriteByte(address, (byte)value);
        WriteByte(address + 1, (byte)(value >> 8));
        WriteByte(address + 2, (byte)(value >> 16));
    }

    private void WriteUInt32(int address, uint value)
    {
        WriteByte(address, (byte)value);
        WriteByte(address + 1, (byte)(value >> 8));
        WriteByte(address + 2, (byte)(value >> 16));
        WriteByte(address + 3, (byte)(value >> 24));
    }

    private string ReadPascalString(int address)
    {
        int length = ReadByte(address);
        var builder = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            builder.Append((char)ReadByte(address + 1 + i));
        }

        return builder.ToString();
    }

    private void WriteResultFileName(int address, string name, int maxLength = 255)
    {
        int length = Math.Min(name.Length, maxLength);
        WriteByte(address, (byte)length);
        for (int i = 0; i < length; i++)
        {
            WriteByte(address + 1 + i, (byte)name[i]);
        }

        // The ROM prints some of these names as null-terminated C strings (OPEN result, GETCWD).
        // A terminator right after the characters is safe: callers that follow with a fixed-offset
        // field (dir entries) write that field after this call and overwrite the terminator.
        WriteByte(address + 1 + length, 0);
    }
}
