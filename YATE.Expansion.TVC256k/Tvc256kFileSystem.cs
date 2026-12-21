using System.IO;
using System.Linq;
using System.Text;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Functional emulation of the card's file-system co-processor, as in firmware v0.25.
///
/// The TVC-side IO ROM drives this through the <c>REG_USB_MSC_CMD</c> ($D6) register: it fills an
/// input parameter block in the card IO RAM at $D900, writes a command code to $D6, then polls $D6
/// until it reads 0 (done) or a value with bit 7 set (error = FatFS result | $80). Results are
/// written back to $DA00. The selected drive lives in the IO-RAM shadow at $D810.
///
/// Drives: 0 = USB (host folder, read/write), 1 = PSRAM (writable in-memory store),
/// 2 = Flash (host folder, read only), 3 = DSK (a mounted FAT12 .dsk image, read/write).
/// The drives 0 and 3 are FAT drives on the card, 1 and 2 are LittleFS drives. Each kind has its own handles.
/// </summary>
internal sealed class Tvc256kFileSystem : IPortableTvcState
{
    // IO RAM absolute addresses ($D800..$DFFF); the shared array is indexed from $D800.
    private const int IoRamBaseAddress = 0xD800;
    private const int InputArea = 0xD900;
    private const int OutputArea = 0xDA00;
    private const int SelectedDriveAddress = 0xD810;
    private const int PsramFsValidAddress = 0xD824;
    private const int DskValidAddress = 0xD825;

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

    private const int UsbDrive = 0;
    private const int PsramDrive = 1;
    private const int FlashDrive = 2;
    private const int DskDrive = 3;
    private const int PsramBlockSize = 4096;
    private const int PsramBlockCount = Tvc256kMemory.PsramSize / PsramBlockSize;
    private const int MinCacheDriveSize = 512 * 1024;

    // How to open a file: the mode bits of FatFS.
    private const byte ModeRead = 0x01;
    private const byte ModeWrite = 0x02;
    private const byte ModeCreateNew = 0x04;
    private const byte ModeCreateAlways = 0x08;
    private const byte ModeOpenAlways = 0x10;
    private const byte ModeAppend = 0x20;
    private const byte ModeUnknown = 0xC0;

    // FatFS FRESULT subset (0 = OK, everything else is an error the card ORs with $80).
    private const byte FrOk = 0;
    private const byte FrDiskErr = 1;
    private const byte FrNotReady = 3;
    private const byte FrNoFile = 4;
    private const byte FrNoPath = 5;
    private const byte FrInvalidName = 6;
    private const byte FrDenied = 7;
    private const byte FrExist = 8;
    private const byte FrInvalidObject = 9;
    private const byte FrWriteProtected = 10;
    private const byte FrNoFileSystem = 13;
    private const byte FrTooManyOpenFiles = 18;
    private const byte FrInvalidParameter = 19;

    // Errors of the card itself.
    private const byte InvalidHandle = 20;
    private const byte NoCasFile = 21;
    private const byte EmptyCasFile = 22;
    private const byte FlashIsReadOnly = 40;
    private const byte NoFunction = 0xFF;

    // FatFS attribute flags
    private const byte AmDir = 0x10;
    private const byte AmArc = 0x20;

    private const int MaxReadLength = 0x600 - 2;
    private const int MaxWriteLength = 0x700 - 6;
    private const int MaxOpenCount = 4;
    private const int SlowRamBit = 0x800000; // in the address of a transfer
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

        public required bool IsFat;

        public bool Available => UsesPosixPaths ? Created : !string.IsNullOrEmpty(Root);
    }

    private sealed class OpenFileState
    {
        public required DriveState Drive;
        public required Stream Stream;
        public bool CanRead;
        public bool CanWrite;

        /// <summary>The file was created with an empty header, which gets the length of the program at the end.</summary>
        public bool HasNewHeader;
    }

    private sealed class DirState
    {
        public required DriveState Drive;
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
    private byte _usbDebugRegister;
    private int _psramDriveBlocks;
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

        _drives[0] = new DriveState { Root = config.UsbFolder ?? string.Empty, ReadOnly = false, FileSystem = _usbFiles, IsFat = true };
        // PSRAM (slow-RAM) drive: a writable in-memory store, empty until created/populated.
        _drives[1] = new DriveState { ReadOnly = false, FileSystem = _psramFileSystem, IsFat = false, UsesPosixPaths = true, Created = false };
        _drives[2] = new DriveState { Root = config.FlashFolder ?? string.Empty, ReadOnly = true, FileSystem = _flashFiles, IsFat = false };
        // DSK drive: a FAT12 .dsk image mounted at run time. The placeholder FS is unused until mounted.
        _drives[3] = new DriveState { ReadOnly = false, FileSystem = new Tvc256kMemoryFileSystem(), IsFat = true, UsesPosixPaths = true, Created = false };

        registers.Map(Tvc256kRegisters.REG_FUNCTION_EXECUTE, ReadFunctionExecute, WriteFunctionExecute);
        registers.Map(Tvc256kRegisters.REG_FUNCTION_MULTI_EXECUTE, ReadFunctionExecute, WriteMultiExecute);
        registers.Map(Tvc256kRegisters.REG_FUNCTION_PARAM_START, _ => _paramStart, (_, value) => _paramStart = value);
        registers.MapReadOnly(Tvc256kRegisters.REG_FUNCTION_RESULT, _ => _functionResult);
        registers.MapReadOnly(Tvc256kRegisters.REG_USB_DETECTED, ReadUsbDetected);
        registers.Map(Tvc256kRegisters.REG_USB_MSC_CMD, ReadMscCommand, WriteMscCommand);
        registers.Map(
            Tvc256kRegisters.REG_DRIVE_SELECT, _ => ReadByte(SelectedDriveAddress), (_, value) => WriteByte(SelectedDriveAddress, Math.Min(value, (byte)DskDrive)));
        registers.MapReadOnly(Tvc256kRegisters.REG_DRIVE_PSRAM_VALID, _ => ReadByte(PsramFsValidAddress));
        registers.MapReadOnly(Tvc256kRegisters.REG_DRIVE_FLASH_VALID, _ => _drives[FlashDrive]!.Available ? (byte)1 : (byte)0);
        registers.MapReadOnly(Tvc256kRegisters.REG_DRIVE_DSK_VALID, _ => ReadByte(DskValidAddress));
        registers.Map(Tvc256kRegisters.REG_USB_DEBUG, _ => _usbDebugRegister, (_, value) => _usbDebugRegister = value);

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

    /// <summary>
    /// The power goes off: the drive in the PSRAM is lost. The card writes to a mounted disk image at once, but here the
    /// image goes back into its file only now, unless the program has unmounted it.
    /// </summary>
    public void PowerOff()
    {
        CloseAll();
        if (_drives[DskDrive]!.Created)
        {
            UnmountDsk();
        }

        RemovePsramDrive();
        foreach (DriveState? drive in _drives)
        {
            drive!.CurrentDir = "/";
        }

        _nextHandle = 1;
        _usbDebugRegister = 0;
        _paramStart = 0;
        ResetCommands();
    }

    /// <summary>The drives stay as they are. Open files are closed, so that nothing gets lost.</summary>
    public void Reset()
    {
        CloseAll();
        ResetCommands();
    }

    private void ResetCommands()
    {
        _mscStatus = 0;
        _functionResult = 0;
        _paramBaseOverride = null;
    }

    private void CloseAll()
    {
        foreach (DriveState? drive in _drives)
        {
            CloseAll(drive!);
        }
    }

    /// <summary>Closes the files and directories of a drive.</summary>
    private void CloseAll(DriveState drive)
    {
        foreach ((uint handle, OpenFileState file) in OpenFilesInOrder.Where(file => file.Value.Drive == drive).ToList())
        {
            try
            {
                CloseFile(handle, file);
            }
            catch (IOException ex)
            {
                Log($"  closing a file failed: {ex.Message}");
            }
        }

        foreach (uint handle in _openDirs.Where(directory => directory.Value.Drive == drive).Select(directory => directory.Key).ToList())
        {
            _openDirs.Remove(handle);
        }
    }

    // A closed file gets into its drive, so the order of closing them counts.
    private IEnumerable<KeyValuePair<uint, OpenFileState>> OpenFilesInOrder => _openFiles.OrderBy(file => file.Key);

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
        archive.Sync(ref _usbDebugRegister);
        archive.Sync(ref _psramDriveBlocks, 0, PsramBlockCount);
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

            var dsk = (Tvc256kDskFileSystem)drive.FileSystem;
            dsk.IsChanged = archive.Sync(dsk.IsChanged);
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
            archive.Sync(ref file.CanRead);
            archive.Sync(ref file.CanWrite);
            archive.Sync(ref file.HasNewHeader);
            _openFiles[handle] = file;
        }
    }

    private static Tvc256kMemoryStream SyncMemoryStream(StateArchive archive, DriveState drive, Tvc256kMemoryStream? stream)
    {
        bool isWritten = archive.Sync(stream?.CanWrite ?? false);
        string path = archive.Sync(stream?.FilePath ?? "");
        byte[] content = archive.Sync(stream?.ToArray() ?? [], MaxMemoryFileLength);
        int position = (int)(stream?.Position ?? 0);
        archive.Sync(ref position, 0, int.MaxValue);
        if (stream is null)
        {
            stream = isWritten ? new Tvc256kMemoryStream(drive.FileSystem, path, content) : new Tvc256kMemoryStream(content);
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
            int driveIndex = Array.IndexOf(_drives, directory?.Drive);
            archive.Sync(ref driveIndex, 0, _drives.Length - 1);
            IReadOnlyList<ExpansionFileSystemEntry> entries = RecordedFileSystem.SyncEntries(archive, directory?.Entries ?? []);
            int index = directory?.Index ?? 0;
            archive.Sync(ref index, 0, entries.Count);
            if (archive.IsLoading)
            {
                _openDirs[handle] = new DirState { Drive = _drives[driveIndex]!, Entries = entries, Index = index };
            }
        }
    }

    // --- Register handlers ---

    private byte ReadUsbDetected(byte register)
    {
        // 0 = nothing, 1 = mouse, 2 = pendrive. The single USB port is shared: in Mouse mode the
        // pendrive is disconnected and a mouse is reported instead.
        byte value = DetectUsbDevice();

        Log($"read $D0 usb-detected -> {value}");
        return value;
    }

    private byte DetectUsbDevice() => HostInput?.Read(FindUsbDevice, UsbPendrive) ?? FindUsbDevice();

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
            _functionResult = code > 0x80 ? FrDiskErr : (byte)0x80;
            Log($"func ${code:X2} EXCEPTION {ex.GetType().Name}: {ex.Message}");
        }

        Log($"func ${code:X2} paramStart={_paramStart} -> result=${_functionResult:X2}");
    }

    private byte ExecuteFunction(byte code)
    {
        if (ParamBase() < 0)
        {
            return NoFunction;
        }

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
            _ => NoFunction
        };
    }

    /// <summary>
    /// Where the parameters are in <see cref="Tvc256kMemory.Ram"/>, see REG_FUNCTION_PARAM_START. It is -1 if the TVC sees no
    /// memory of the card there.
    /// </summary>
    private int ParamBase() => _paramBaseOverride ?? _memory.GetParameterAddress(_paramStart);

    private byte ReadParam(int address) => address < _memory.Ram.Length ? _memory.Ram[address] : (byte)0;

    private void WriteParam(int address, byte value)
    {
        if (address < _memory.Ram.Length)
        {
            _memory.Ram[address] = value;
        }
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

        // Graphics / memory / text primitives and calculations.
        byte[] baseSizes =
        {
            0, 0, 1, 1, 2, 0x80, 0x80, 0, 1, 0,    // 0-9
            2, 7, 9, 9, 9, 0x86, 8, 12, 12, 6,     // 10-19
            10, 0, 1, 2, 2, 8, 6, 6, 0x82, 2,      // 20-29
            6, 6, 9, 18, 2, 0, 0, 0x87, 13, 7,     // 30-39
            3, 14                                  // 40-41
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
        if (pointer < 0)
        {
            _functionResult = NoFunction;
            return;
        }

        try
        {
            for (int index = 1; index <= count; index++)
            {
                byte code = ReadParam(pointer);
                pointer++;

                byte paramSize = FunctionParamSize[code];
                if (paramSize == ParamSizeUnregistered || pointer > _memory.Ram.Length)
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
                    WriteParam(ParamBase(), callResult);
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
                for (int end = bufAddress; end < _memory.Ram.Length; end++)
                {
                    if (ReadParam(end) == 0)
                    {
                        return end - bufAddress + 1;
                    }
                }

                throw new InvalidDataException("The text of a chained call has no end.");
            }

            case 0x81: // TVC (Pascal) string: length byte + characters
                return ReadParam(bufAddress) + 1;

            case 0x82: // draw multi-line: pointCount * 4
                return ReadParam(bufAddress) * 4;

            case 0x83: // open file: the card takes the first character for the length, so nothing useful can follow
                return ReadParam(bufAddress + 3) + 3;

            case 0x84: // write file: 4 + 2 + 16-bit data length at offset 4
                return 4 + 2 + (ReadParam(bufAddress + 4) | (ReadParam(bufAddress + 5) << 8));

            case 0x85: // rename / delete: two Pascal strings back to back
            {
                int size = ReadParam(bufAddress) + 1;
                size += ReadParam(bufAddress + size) + 1;
                return size;
            }

            case 0x86: // copy a directory: length byte + characters + whether to show the progress
                return ReadParam(bufAddress) + 2;

            case 0x87:
                return Tvc256kMathExpression.GetSize(_memory.Ram, bufAddress);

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
            _ioRam[InputIndex + i] = ReadParam(paramBase + i);
        }
    }

    private void CopyOutputToMapped(int paramBase, int mappedOffset, int outputOffset, int count)
    {
        for (int i = 0; i < count; i++)
        {
            WriteParam(paramBase + mappedOffset + i, _ioRam[OutputIndex + outputOffset + i]);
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
                int nameLen = ReadParam(pb + 2);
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
                int length = ReadParam(pb + 4) | (ReadParam(pb + 5) << 8);
                if (length is 0 or > MaxWriteLength)
                {
                    return FrInvalidParameter;
                }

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
                int nameLen = ReadParam(pb);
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
                int nameLen = ReadParam(pb);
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
                int nameLen = ReadParam(pb);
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
                int nameLen = ReadParam(pb);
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
                int fromLen = ReadParam(pb);
                int toLen = ReadParam(pb + 1 + fromLen);
                CopyMappedToInput(pb, fromLen + toLen + 2);
                DriveState? drive = RequireSelectedDrive(out byte error);
                return drive is null ? error : CmdRename(drive);
            }

            case 0x90: // fstat: [0]namelen [1..]name -> the same entry as from read_dir
            {
                int nameLen = ReadParam(pb);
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
                    CopyOutputToMapped(pb, 0, 0, DirEntrySize);
                }

                return result;
            }

            case 0x91: // sync: [0]handle(4)
                CopyMappedToInput(pb, 4);
                return CmdSync();

            case 0x92: // mount_dsk: [0]namelen [1..]name
            {
                int nameLen = ReadParam(pb);
                if (nameLen == 0)
                {
                    return FrInvalidParameter;
                }

                CopyMappedToInput(pb, 1 + nameLen);
                return CmdMountDsk();
            }

            case 0x93: // unmount_dsk: selects the drive with the image, whatever was selected
            {
                int sourceDrive = _dskSourceDrive;
                byte result = CmdUnmountDsk();
                if (result == FrOk)
                {
                    WriteByte(SelectedDriveAddress, (byte)sourceDrive);
                }

                return result;
            }

            default:
                return NoFunction;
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
    /// Function $0F: makes a drive in the PSRAM with the files of a directory of the USB drive, and selects it. The parameters
    /// are the name of the directory (an empty one means the current directory) and whether to show the progress on the
    /// text screen of the card. The first one becomes the number of files.
    /// </summary>
    private byte CopyDirToPsram()
    {
        const byte noPendrive = 129;
        const byte otherDrive = 130;
        const byte tooBig = 131;
        const byte noDirectory = 133;
        const byte nameTooLong = 134;

        DriveState usb = _drives[UsbDrive]!;
        if (DetectUsbDevice() != UsbPendrive)
        {
            return noPendrive;
        }

        if (ReadByte(SelectedDriveAddress) != UsbDrive)
        {
            return otherDrive;
        }

        int paramBase = ParamBase();
        int length = ReadParam(paramBase);
        bool showProgress = ReadParam(paramBase + length + 1) != 0;
        var name = new StringBuilder();
        for (int i = 0; i < length; i++)
        {
            name.Append((char)ReadParam(paramBase + 1 + i));
        }

        if (length == 255 || (length == 254 && name[^1] != '/'))
        {
            return nameTooLong;
        }

        if (length == 0)
        {
            name.Append("./");
        }

        WriteParam(paramBase, 0);
        byte videoMode = showProgress ? _graphics.ShowTextScreen() : (byte)0; // it stays when something goes wrong
        Show($"Caching dir: {name}\r\n");
        (string hostPath, string _) = ResolvePath(usb, name.ToString());
        if (!_usbFiles.DirectoryExists(hostPath))
        {
            Log($"  copy_dir_to_psram path='{name}' host='{hostPath}' -> NO PATH");
            return noDirectory;
        }

        List<ExpansionFileSystemEntry> files = [.. _usbFiles.EnumerateEntries(hostPath).Where(entry => !entry.IsDirectory)];
        long size = files.Sum(file => file.Length);
        Show($"\r{(byte)files.Count:X2} {(uint)size:X8}\rScanning directory done\r\n");
        if (size > Tvc256kMemory.PsramSize)
        {
            Show("Not enough PSRAM space..\r\n");
            return tooBig;
        }

        MakePsramDrive((int)((Math.Clamp(2 * size, MinCacheDriveSize, Tvc256kMemory.PsramSize) - 1) / PsramBlockSize) + 1);
        Show("Formatting PSRAM... OK\r\nCopying files...\r\n");
        byte count = 0;
        foreach (ExpansionFileSystemEntry file in files)
        {
            Show($"\r{file.Name}");
            try
            {
                _psramFileSystem.WriteAllBytes("/" + file.Name.ToLowerInvariant(), _usbFiles.ReadAllBytes(file.FullPath));
                WriteParam(paramBase, ++count);
            }
            catch (IOException ex)
            {
                Show(" failed to open");
                Log($"  copy_dir_to_psram '{file.Name}' failed: {ex.Message}");
            }
        }

        Show("\rCaching directory done. \r\n");
        if (showProgress)
        {
            _graphics.SetVideoMode(videoMode);
        }

        WriteByte(SelectedDriveAddress, PsramDrive);
        Log($"  copy_dir_to_psram path='{name}' host='{hostPath}' -> loaded {count} files");
        return FrOk;

        void Show(string text)
        {
            if (showProgress)
            {
                _graphics.PrintAscii(text);
            }
        }
    }

    /// <summary>Function $22 (34): creates an empty writable PSRAM drive of the given number of 4 KB blocks.</summary>
    private byte CreatePsramDrive()
    {
        int blocks = ReadParam(ParamBase()) | (ReadParam(ParamBase() + 1) << 8);
        if (blocks > PsramBlockCount)
        {
            RemovePsramDrive();
            return 255; // more than the 8 MB PSRAM can hold
        }

        MakePsramDrive(blocks);
        return FrOk;
    }

    private void MakePsramDrive(int blocks)
    {
        RemovePsramDrive();
        _psramDriveBlocks = blocks;
        _drives[PsramDrive]!.Created = true;
        WriteByte(PsramFsValidAddress, 1);
    }

    private void RemovePsramDrive()
    {
        DriveState drive = _drives[PsramDrive]!;
        CloseAll(drive);
        _psramFileSystem.Clear();
        _psramDriveBlocks = 0;
        drive.Created = false;
        drive.CurrentDir = "/";
        WriteByte(PsramFsValidAddress, 0);
    }

    /// <summary>Function $23 (35): returns the first address of the PSRAM after its drive, or $FFFFFF if there is none.</summary>
    private byte GetFirstUsablePsramPos()
    {
        int paramBase = ParamBase();
        int position = _psramDriveBlocks < PsramBlockCount ? _psramDriveBlocks * PsramBlockSize : 0xFFFFFF;
        WriteParam(paramBase, (byte)position);
        WriteParam(paramBase + 1, (byte)(position >> 8));
        WriteParam(paramBase + 2, (byte)(position >> 16));
        return FrOk;
    }

    /// <summary>Function $24 (36): destroys the PSRAM drive and frees the area.</summary>
    private byte DeletePsramDrive()
    {
        RemovePsramDrive();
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
        Log($"  open mode=${mode:X2} type=${type:X2} name='{name}' root='{drive.Root}'");
        if ((mode & ModeUnknown) != 0)
        {
            return FrInvalidParameter;
        }

        if (drive.ReadOnly && (mode & (ModeRead | ModeWrite)) != ModeRead)
        {
            return drive == _drives[FlashDrive] ? FlashIsReadOnly : FrWriteProtected;
        }

        if (drive == _drives[PsramDrive])
        {
            name = name.ToLowerInvariant();
        }

        string path;
        if ((mode & ModeRead) != 0) // only an existing file, even if it can be written as well
        {
            if (FindReadFile(drive, name) is not { } found)
            {
                return FrNoFile;
            }

            (path, name) = found;
        }
        else
        {
            if (name.Length == 0)
            {
                return FrInvalidName;
            }

            if (type is not (0x01 or 0x11) || (name.Length > 1 && name[1] == ':'))
            {
                return FrInvalidParameter;
            }

            name = AddCasExtension(name);
            (path, _) = ResolvePath(drive, name);
        }

        if (_openFiles.Values.Count(file => file.Drive.IsFat == drive.IsFat) >= MaxOpenCount)
        {
            return FrTooManyOpenFiles;
        }

        byte result = OpenStream(drive, path, mode, out Stream? stream);
        if (stream is null)
        {
            return result;
        }

        var state = new OpenFileState { Drive = drive, Stream = stream, CanRead = (mode & ModeRead) != 0, CanWrite = (mode & ModeWrite) != 0 };
        uint size = state.CanRead ? (uint)stream.Length : 0;
        if (HasCasExtension(path))
        {
            result = state.CanRead ? SkipCasHeader(stream, ref size)
                : (mode & (ModeCreateNew | ModeCreateAlways)) != 0 ? WriteCasHeader(state, type)
                : FrOk;
            if (result != FrOk)
            {
                stream.Dispose();
                return result;
            }
        }

        uint handle = _nextHandle++;
        _openFiles[handle] = state;
        WriteUInt32(OutputArea, handle);
        WriteUInt32(OutputArea + 4, size);
        WriteResultFileName(OutputArea + 8, name);
        return FrOk;
    }

    private static byte OpenStream(DriveState drive, string path, byte mode, out Stream? stream)
    {
        const byte create = ModeCreateNew | ModeCreateAlways | ModeOpenAlways;
        stream = null;
        bool isFound = drive.FileSystem.FileExists(path);
        if (!isFound)
        {
            if ((mode & create) == 0)
            {
                return FrNoFile;
            }

            if (drive.FileSystem.DirectoryExists(path))
            {
                return (mode & ModeCreateNew) != 0 ? FrExist : FrDenied;
            }

            if (!ParentExists(drive, path))
            {
                return FrNoPath;
            }
        }
        else if ((mode & ModeCreateNew) != 0)
        {
            return FrExist;
        }

        FileMode hostMode = (mode & ModeCreateAlways) != 0 ? FileMode.Create : isFound ? FileMode.Open : FileMode.CreateNew;
        FileAccess access = (mode & (ModeWrite | create)) != 0 ? FileAccess.ReadWrite : FileAccess.Read;
        stream = drive.FileSystem.OpenFile(path, hostMode, access, FileShare.ReadWrite);
        if ((mode & ModeAppend) != 0)
        {
            stream.Position = stream.Length;
        }

        return FrOk;
    }

    private static byte SkipCasHeader(Stream stream, ref uint size)
    {
        if (stream.ReadByte() is not (0x01 or 0x11))
        {
            return NoCasFile;
        }

        if (size <= CasHeaderLength)
        {
            return EmptyCasFile;
        }

        stream.Position = CasHeaderLength;
        size -= CasHeaderLength;
        return FrOk;
    }

    private static byte WriteCasHeader(OpenFileState file, byte type)
    {
        if (!file.CanWrite)
        {
            return FrDenied;
        }

        byte[] header = new byte[CasHeaderLength];
        header[0] = type;
        file.Stream.Write(header);
        file.HasNewHeader = true;
        return FrOk;
    }

    /// <summary>Finds the open file of a command. A handle is only good for the kind of drive that is selected.</summary>
    private OpenFileState? FindFile(out byte error, byte errorOnLittleFs = InvalidHandle)
    {
        DriveState? drive = RequireSelectedDrive(out error);
        if (drive is null)
        {
            return null;
        }

        if (_openFiles.TryGetValue(ReadUInt32(InputArea), out OpenFileState? file) && file.Drive.IsFat == drive.IsFat)
        {
            return file;
        }

        error = drive.IsFat ? InvalidHandle : errorOnLittleFs;
        return null;
    }

    private byte CmdRead()
    {
        if (FindFile(out byte error, errorOnLittleFs: FrInvalidObject) is not { } file)
        {
            return error;
        }

        int size = ReadUInt16(InputArea + 4);
        if (size is 0 or > MaxReadLength)
        {
            return FrInvalidParameter;
        }

        if (!file.CanRead)
        {
            return FrDenied;
        }

        int read = ReadExactlyAvailable(file.Stream, _ioRam, size, OutputIndex + 2);
        WriteUInt16(OutputArea, (ushort)read);
        return FrOk;
    }

    private byte CmdWrite()
    {
        if (FindFile(out byte error, errorOnLittleFs: FrInvalidObject) is not { } file)
        {
            return error;
        }

        int size = ReadUInt16(InputArea + 4);
        if (size is 0 or > MaxWriteLength)
        {
            return FrInvalidParameter;
        }

        if (!file.CanWrite)
        {
            return FrDenied;
        }

        file.Stream.Write(_ioRam, InputIndex + 6, size);
        WriteUInt16(OutputArea, (ushort)size);
        return FrOk;
    }

    private byte CmdClose()
    {
        uint handle = ReadUInt32(InputArea);
        if (handle == 0 && GetSelectedDrive() is { IsFat: true }) // all files
        {
            foreach ((uint key, OpenFileState open) in OpenFilesInOrder.Where(open => open.Value.Drive.IsFat).ToList())
            {
                CloseFile(key, open);
            }

            return FrOk;
        }

        if (FindFile(out byte error, errorOnLittleFs: FrInvalidObject) is not { } file)
        {
            return error;
        }

        CloseFile(handle, file);
        return FrOk;
    }

    private void CloseFile(uint handle, OpenFileState file)
    {
        _openFiles.Remove(handle);
        try
        {
            if (file.HasNewHeader)
            {
                // Update the CAS UPM header block counters.
                long length = file.Stream.Length;
                file.Stream.Position = 2;
                file.Stream.Write([(byte)(length / 128), (byte)(length / 128 / 256), (byte)(length % 128)]);
            }
        }
        finally
        {
            file.Stream.Dispose();
        }
    }

    private byte CmdSeek()
    {
        if (FindFile(out byte error) is not { } file)
        {
            return error;
        }

        // From the start of the file: the header of a .cas file counts.
        uint position = ReadUInt32(InputArea + 4);
        if (position > file.Stream.Length)
        {
            if (!file.CanWrite)
            {
                position = (uint)file.Stream.Length;
            }
            else if (position > MaxMemoryFileLength)
            {
                return FrDenied; // like a full disk
            }
            else
            {
                file.Stream.SetLength(position);
            }
        }

        file.Stream.Position = position;
        return FrOk;
    }

    private byte CmdReadDest()
    {
        if (FindFile(out byte error) is not { } file)
        {
            return error;
        }

        if (!TryGetTransfer(out byte[] memory, out int address, out int size))
        {
            return FrInvalidParameter;
        }

        if (!file.CanRead)
        {
            return FrDenied;
        }

        int read = ReadExactlyAvailable(file.Stream, memory, size, address);
        WriteUInt32(OutputArea, (uint)read);
        Log($"  read_dest dst=${ReadUInt32(InputArea + 7) & 0xFFFFFF:X6} size={size} -> {read}");
        return FrOk;
    }

    private byte CmdWriteSource()
    {
        if (FindFile(out byte error) is not { } file)
        {
            return error;
        }

        if (!TryGetTransfer(out byte[] memory, out int address, out int size))
        {
            return FrInvalidParameter;
        }

        if (!file.CanWrite)
        {
            return FrDenied;
        }

        file.Stream.Write(memory, address, size);
        WriteUInt32(OutputArea, (uint)size);
        return FrOk;
    }

    /// <summary>The memory for a transfer without the TVC: fast RAM, or slow RAM if the highest bit of the address is set.</summary>
    private bool TryGetTransfer(out byte[] memory, out int address, out int size)
    {
        size = (int)(ReadUInt32(InputArea + 4) & 0xFFFFFF);
        address = (int)(ReadUInt32(InputArea + 7) & 0xFFFFFF);
        if ((address & SlowRamBit) != 0)
        {
            memory = _memory.Psram;
            address &= ~SlowRamBit;
            return address + size <= Tvc256kMemory.PsramSize;
        }

        memory = _memory.Ram;
        return size > 0 && address + size <= Tvc256kMemory.FastRamSize;
    }

    // --- Directory commands ---

    private byte CmdOpenDir(DriveState drive)
    {
        string name = ReadPascalString(InputArea);
        if (name.Length == 0)
        {
            return FrInvalidParameter;
        }

        if (_openDirs.Values.Count(directory => directory.Drive.IsFat == drive.IsFat) >= MaxOpenCount)
        {
            return FrTooManyOpenFiles;
        }

        (string hostPath, string _) = ResolvePath(drive, name);
        if (!drive.FileSystem.DirectoryExists(hostPath))
        {
            Log($"  opendir name='{name}' host='{hostPath}' -> NO PATH");
            return FrNoPath;
        }

        IReadOnlyList<ExpansionFileSystemEntry> entries = drive.FileSystem.EnumerateEntries(hostPath);

        uint handle = _nextHandle++;
        _openDirs[handle] = new DirState { Drive = drive, Entries = entries };
        WriteUInt32(OutputArea, handle);
        Log($"  opendir name='{name}' host='{hostPath}' -> handle={handle} entries={entries.Count}");
        return FrOk;
    }

    private byte CmdReadDir()
    {
        if (FindDirectory(out byte error) is not { } dir)
        {
            return error;
        }

        Array.Clear(_ioRam, OutputIndex, DirEntrySize);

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
        if (FindDirectory(out byte error) is null)
        {
            return error;
        }

        _openDirs.Remove(ReadUInt32(InputArea));
        return FrOk;
    }

    private DirState? FindDirectory(out byte error)
    {
        DriveState? drive = RequireSelectedDrive(out error);
        if (drive is null)
        {
            return null;
        }

        if (_openDirs.TryGetValue(ReadUInt32(InputArea), out DirState? directory) && directory.Drive.IsFat == drive.IsFat)
        {
            return directory;
        }

        error = InvalidHandle;
        return null;
    }

    private byte CmdGetCwd(DriveState drive)
    {
        WriteResultFileName(OutputArea, drive.CurrentDir);
        return FrOk;
    }

    private byte CmdChdir(DriveState drive)
    {
        string name = ReadPascalString(InputArea);
        if (name.Length == 0)
        {
            return FrInvalidParameter;
        }

        if (name.Length > 1 && name[^1] == '*') // the first directory that starts with it
        {
            string? found = drive.FileSystem.EnumerateEntries(ResolvePath(drive, ".").hostPath)
                .Where(entry => entry.IsDirectory && entry.Name.StartsWith(name[..^1], StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.Name).FirstOrDefault();
            if (found is null)
            {
                return FrNoPath;
            }

            name = found;
        }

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
        if (name.Length == 0)
        {
            return FrInvalidParameter;
        }

        (string hostPath, string _) = ResolvePath(drive, name);
        if (drive.FileSystem.DirectoryExists(hostPath) || drive.FileSystem.FileExists(hostPath))
        {
            return FrExist;
        }

        if (!ParentExists(drive, hostPath))
        {
            return FrNoPath;
        }

        if (drive == _drives[DskDrive])
        {
            return FrDenied; // our disk images have no directories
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
        if (name.Length == 0)
        {
            return FrInvalidParameter;
        }

        (string hostPath, string posixAbsolute) = ResolvePath(drive, name);

        if (drive.FileSystem.FileExists(hostPath))
        {
            drive.FileSystem.DeleteFile(hostPath);
            return FrOk;
        }

        if (drive.FileSystem.DirectoryExists(hostPath))
        {
            if (posixAbsolute == "/" || string.Equals(posixAbsolute, drive.CurrentDir, StringComparison.OrdinalIgnoreCase) ||
                drive.FileSystem.EnumerateEntries(hostPath).Count > 0)
            {
                return FrDenied; // only an empty directory
            }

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
        if (from.Length == 0 || to.Length == 0)
        {
            return FrInvalidParameter;
        }

        (string fromHost, string _) = ResolvePath(drive, from);
        (string toHost, string _) = ResolvePath(drive, to);
        if (!string.Equals(fromHost, toHost, StringComparison.OrdinalIgnoreCase) &&
            (drive.FileSystem.FileExists(toHost) || drive.FileSystem.DirectoryExists(toHost)))
        {
            return FrExist;
        }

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
        if (name.Length == 0)
        {
            return FrInvalidParameter;
        }

        (string hostPath, string _) = ResolvePath(drive, name);
        string leaf = GetLeafName(name);
        Array.Clear(_ioRam, OutputIndex, DirEntrySize);

        if (drive.FileSystem.FileExists(hostPath))
        {
            using Stream file = drive.FileSystem.OpenFile(hostPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            WriteResultFileName(OutputArea, leaf);
            WriteByte(OutputArea + 256, AmArc);
            WriteUInt32(OutputArea + 257, (uint)file.Length);
            if (leaf.Length > 12)
            {
                WriteResultFileName(OutputArea + 261, ShortFilenameHelper.ToShortName(leaf), 12);
            }

            return FrOk;
        }

        if (drive.FileSystem.DirectoryExists(hostPath))
        {
            WriteResultFileName(OutputArea, leaf);
            WriteByte(OutputArea + 256, AmDir);
            return FrOk;
        }

        return FrNoFile;
    }

    private byte CmdSync()
    {
        if (FindFile(out byte error) is not { } file)
        {
            return error;
        }

        if (file.CanWrite)
        {
            file.Stream.Flush();
        }

        return FrOk;
    }

    // --- DSK mount / unmount ($12 / $13) ---

    private byte CmdMountDsk()
    {
        string name = ReadPascalString(InputArea);
        if (_drives[DskDrive]!.Created)
        {
            return FrNotReady; // one at a time
        }

        if (name.Length == 0)
        {
            return FrInvalidName;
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
            return FrNoFileSystem;
        }

        DriveState dskDrive = _drives[DskDrive]!;
        dskDrive.FileSystem = dsk;
        dskDrive.ReadOnly = source.ReadOnly; // a .dsk on a read-only drive stays read-only
        dskDrive.Created = true;
        dskDrive.CurrentDir = "/";
        _dskSourceDrive = sourceIndex;
        _dskSourcePath = hostPath;
        WriteByte(DskValidAddress, 1);

        Log($"  mount dsk name='{name}' source-drive={sourceIndex} -> mounted");
        return FrOk;
    }

    private byte CmdUnmountDsk()
    {
        if (!_drives[DskDrive]!.Created)
        {
            return FrDiskErr; // nothing mounted
        }

        UnmountDsk();
        return FrOk;
    }

    private void UnmountDsk()
    {
        DriveState dskDrive = _drives[DskDrive]!;
        CloseAll(dskDrive);

        // Write the modified image back to the source .dsk.
        if (dskDrive.FileSystem is Tvc256kDskFileSystem { IsChanged: true } dsk && _dskSourceDrive >= 0)
        {
            try
            {
                _drives[_dskSourceDrive]!.FileSystem.WriteAllBytes(_dskSourcePath, dsk.Image);
            }
            catch (Exception ex)
            {
                Log($"  unmount dsk write-back failed: {ex.Message}");
            }
        }

        dskDrive.Created = false;
        dskDrive.FileSystem = new Tvc256kMemoryFileSystem(); // placeholder until the next mount
        dskDrive.CurrentDir = "/";
        WriteByte(DskValidAddress, 0);
        if (ReadByte(SelectedDriveAddress) == DskDrive && _dskSourceDrive >= 0)
        {
            WriteByte(SelectedDriveAddress, (byte)_dskSourceDrive);
        }

        Log($"  unmount dsk -> ok (source drive {_dskSourceDrive})");
        _dskSourceDrive = -1;
        _dskSourcePath = string.Empty;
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
        if (leaf.Length > 1 && leaf.EndsWith('*'))
        {
            return FindFirstMatch(drive.FileSystem, dirHost, leaf[..^1], requireCas: false);
        }

        foreach (string extension in (string[])["", ".cas", ".CAS"]) // the case matters on some hosts
        {
            string path = CombineHost(dirHost, leaf + extension);
            if (drive.FileSystem.FileExists(path))
            {
                return (path, name + extension);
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

    /// <summary>Like the card, it only knows extensions of three characters.</summary>
    private static string AddCasExtension(string name) => name.Length >= 4 && name[^4] == '.' ? name : name + ".cas";

    private static bool ParentExists(DriveState drive, string path)
    {
        string parent = drive.UsesPosixPaths ? path[..Math.Max(1, path.LastIndexOf('/'))] : Path.GetDirectoryName(path) ?? drive.Root;
        return drive.FileSystem.DirectoryExists(parent);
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
