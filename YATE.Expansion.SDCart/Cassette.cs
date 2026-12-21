using System.IO;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SDCart;

/// <summary>
/// Cassette function emulator. Implements the file oriented co-processor commands
/// (open/read/create/write/verify/directory) on top of the multiplatform file provider.
/// </summary>
internal sealed class Cassette : IFunctionGroup, IPortableTvcState
{
    internal const int InternalBufferSize = 256;

    private enum FileReadMode { File, Directory }
    private enum FileWriteMode { CASFile, File }

    public CoProcessor CoProc { get; }

    private byte _statusCode;
    private CoProcessor.CoProcessorReadHandler? _readFunctionToSet;

    private string _filenameParam = string.Empty;
    private int _filenameLengthParam;

    private int _readDataIndex;
    private int _writeDataIndex;

    // file reader members
    private Stream? _readStream;
    private BinaryReader? _readFile;
    public byte ReadByteBuffer { get; set; }
    public byte[] ReadBuffer { get; }
    public int ReadLength { get; set; }
    public int ReadPos { get; set; }
    private FileReadMode _readMode;

    // file write members
    private Stream? _writeStream;
    private BinaryWriter? _writeFile;
    private readonly byte[] _writeBuffer;
    private int _writeLength;
    private int _writePos;
    private FileWriteMode _writeMode;

    private readonly DirectoryFile _directoryFile;

    // What the coprocessor can be waiting for. The state holds the index in these.
    private readonly CoProcessor.CoProcessorReadHandler[] _readHandlers;
    private readonly CoProcessor.CoProcessorWriteHandler[] _writeHandlers;

    public Cassette(CoProcessor parent)
    {
        CoProc = parent;

        _directoryFile = new DirectoryFile(this);

        ReadBuffer = new byte[InternalBufferSize];
        _writeBuffer = new byte[InternalBufferSize];
        _readHandlers = [CoProcessorRead, CoProcessorReadResult, CoProcessorReadFilename, CoProcessorReadByte, CoProcessorReadBlock];
        _writeHandlers = [CoProcessorWrite, CasOpen, CasReadBlock, CasVerifyBlock, CasCreate, CasWriteByte, CasWriteBlock];
    }

    public void SyncState(StateArchive archive)
    {
        CoProc.CoProcessorRead = SyncHandler(archive, CoProc.CoProcessorRead, _readHandlers);
        CoProc.CoProcessorWrite = SyncHandler(archive, CoProc.CoProcessorWrite, _writeHandlers);
        _readFunctionToSet = SyncHandler(archive, _readFunctionToSet, _readHandlers);
        archive.Sync(ref _statusCode);
        _filenameParam = archive.Sync(_filenameParam);
        archive.Sync(ref _filenameLengthParam);
        archive.Sync(ref _readDataIndex);
        archive.Sync(ref _writeDataIndex);
        ReadByteBuffer = archive.Sync(ReadByteBuffer);
        archive.Sync(ReadBuffer);
        ReadLength = SyncPosition(archive, ReadLength);
        ReadPos = SyncPosition(archive, ReadPos);
        archive.Sync(ref _readMode);
        archive.Sync(_writeBuffer);
        _writeLength = SyncPosition(archive, _writeLength);
        _writePos = SyncPosition(archive, _writePos);
        archive.Sync(ref _writeMode);
        _readStream = CoProc.Cart.FileSystem.SyncStream(archive, _readStream);
        _writeStream = CoProc.Cart.FileSystem.SyncStream(archive, _writeStream);
        if (archive.IsLoading)
        {
            _readFile = _readStream is null ? null : new BinaryReader(_readStream);
            _writeFile = _writeStream is null ? null : new BinaryWriter(_writeStream);
        }

        _directoryFile.SyncState(archive);
    }

    /// <summary>
    /// Closes the files the program left open, when the card is taken out. A file being written
    /// keeps what was written so far, without the length a CAS header gets when it is closed.
    /// </summary>
    public void CloseFiles()
    {
        RecordedFileSystem.Release(_readStream);
        RecordedFileSystem.Release(_writeStream);
        _readFile = null;
        _readStream = null;
        _writeFile = null;
        _writeStream = null;
    }

    private static T? SyncHandler<T>(StateArchive archive, T? handler, T[] handlers) where T : Delegate
    {
        int index = handler is null ? -1 : Array.IndexOf(handlers, handler);
        archive.Sync(ref index, -1, handlers.Length - 1);

        return index < 0 ? null : handlers[index];
    }

    private static int SyncPosition(StateArchive archive, int position)
    {
        archive.Sync(ref position, 0, InternalBufferSize);

        return position;
    }

    /// <summary>
    /// Reads status code.
    /// </summary>
    public byte CoProcessorRead()
    {
        return _statusCode;
    }

    private byte CoProcessorReadResult()
    {
        CoProc.CoProcessorRead = _readFunctionToSet;
        _readFunctionToSet = null;
        _readDataIndex = 0;
        return CoProcessorConstants.ERR_RESULT;
    }

    /// <summary>
    /// Returns the filename to the TVC.
    /// </summary>
    private byte CoProcessorReadFilename()
    {
        byte retval;

        if (_readDataIndex == 0)
        {
            // filename length
            retval = (byte)_filenameLengthParam;
        }
        else
        {
            // filename characters
            retval = (byte)_filenameParam[_readDataIndex - 1];
        }

        _readDataIndex++;

        if (_readDataIndex - 1 == _filenameLengthParam)
        {
            // last character
            EndFunction(CoProcessorConstants.ERR_OK);
        }

        return retval;
    }

    private byte CoProcessorReadByte()
    {
        EndFunction(CoProcessorConstants.ERR_OK);

        return ReadByteBuffer;
    }

    private byte CoProcessorReadBlock()
    {
        byte retval = ReadBuffer[ReadPos];

        ReadPos++;

        if (ReadPos == ReadLength)
        {
            // last byte
            EndFunction(CoProcessorConstants.ERR_OK);
        }

        return retval;
    }

    /// <summary>
    /// First byte (function code) write.
    /// </summary>
    public void CoProcessorWrite(byte data)
    {
        switch (data)
        {
            case CoProcessorConstants.CPFN_OPEN:
                StartFunctionWithParameters(CasOpen);
                break;

            case CoProcessorConstants.CPFN_RDCH:
                StartFunctionWithoutParameters();
                CasReadByte();
                break;

            case CoProcessorConstants.CPFN_RDBLK:
                StartFunctionWithParameters(CasReadBlock);
                break;

            case CoProcessorConstants.CPFN_RDCLOSE:
                StartFunctionWithoutParameters();
                CasCloseRead();
                break;

            case CoProcessorConstants.CPFN_VYBLK:
                StartFunctionWithParameters(CasVerifyBlock);
                break;

            case CoProcessorConstants.CPFN_CREATE:
                StartFunctionWithParameters(CasCreate);
                break;

            case CoProcessorConstants.CPFN_WRCH:
                StartFunctionWithParameters(CasWriteByte);
                break;

            case CoProcessorConstants.CPFN_WRBLK:
                StartFunctionWithParameters(CasWriteBlock);
                break;

            case CoProcessorConstants.CPFN_WRCLOSE:
                StartFunctionWithoutParameters();
                CasCloseWrite();
                break;
        }
    }

    /// <summary>
    /// Opens a file for reading.
    /// </summary>
    private void CasOpen(byte data)
    {
        if (_writeDataIndex == 0)
        {
            _filenameLengthParam = data;
            _filenameParam = string.Empty;
        }

        // store filename character
        int filenameIndex = _writeDataIndex - 1;
        if (filenameIndex >= 0 && filenameIndex < _filenameLengthParam)
        {
            _filenameParam += (char)data;
        }

        // if last character is received
        if (filenameIndex + 1 == _filenameLengthParam)
        {
            if (_filenameParam == "+")
            {
                _readMode = FileReadMode.Directory;

                _directoryFile.Open();

                _filenameParam = "+";
                SetReadResult(CoProcessorReadFilename);
            }
            else
            {
                if (_readStream == null)
                {
                    // Last filename character received
                    _readMode = FileReadMode.File;

                    string filename = _filenameLengthParam == 0
                        ? GetFilePath("start")
                        : GetFilePath(_filenameParam);

                    if (!CoProc.Cart.FileSystem.FileExists(filename))
                    {
                        EndFunction(CoProcessorConstants.ERR_FILE_NOT_FOUND);
                    }
                    else if (!CoProc.Cart.FileSystem.DirectoryExists(Path.GetDirectoryName(filename) ?? string.Empty))
                    {
                        EndFunction(CoProcessorConstants.ERR_NO_PATH);
                    }
                    else
                    {
                        // try to open the file
                        try
                        {
                            _readStream = CoProc.Cart.FileSystem.OpenFile(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            _readFile = new BinaryReader(_readStream);

                            // In case of CAS file skip UPM header
                            if (string.Compare(Path.GetExtension(filename), ".CAS", true) == 0)
                            {
                                _readStream.Seek(CasHeaders.UpmHeaderLength, SeekOrigin.Begin);
                            }

                            // generate result file name
                            filename = Path.GetFileName(filename);
                            if (filename.Length < _filenameLengthParam)
                            {
                                _filenameLengthParam = filename.Length;
                            }

                            _filenameParam = TvcCharacterCodePage.UnicodeStringToTvcString(filename);
                            SetReadResult(CoProcessorReadFilename);
                        }
                        catch
                        {
                            EndFunction(CoProcessorConstants.ERR_FILE_NOT_FOUND);
                        }
                    }
                }
                else
                {
                    // if file is already opened
                    EndFunction(CoProcessorConstants.ERR_ALREADY_OPENED);
                }
            }
        }

        _writeDataIndex++;
    }

    /// <summary>
    /// Reads a byte from the input file.
    /// </summary>
    private void CasReadByte()
    {
        if (_readMode == FileReadMode.File)
        {
            // file read
            if (_readFile == null)
            {
                EndFunction(CoProcessorConstants.ERR_END_OF_FILE);
            }
            else
            {
                try
                {
                    ReadByteBuffer = _readFile.ReadByte();
                    SetReadResult(CoProcessorReadByte);
                }
                catch
                {
                    EndFunction(CoProcessorConstants.ERR_END_OF_FILE);
                }
            }
        }
        else
        {
            _directoryFile.ReadByte();
            SetReadResult(CoProcessorReadByte);
        }
    }

    /// <summary>
    /// Reads a block from the input file.
    /// </summary>
    private void CasReadBlock(byte data)
    {
        if (_writeDataIndex == 0)
        {
            // set block length
            ReadLength = data == 0 ? 256 : data;

            if (_readMode == FileReadMode.File)
            {
                // read block
                try
                {
                    _readFile!.Read(ReadBuffer, 0, ReadLength);
                    ReadPos = 0; // reset read index
                    SetReadResult(CoProcessorReadBlock);
                }
                catch
                {
                    EndFunction(CoProcessorConstants.ERR_NO_MORE_DATA);
                }
            }
            else
            {
                _directoryFile.ReadBlock();
                ReadPos = 0; // reset read index
                SetReadResult(CoProcessorReadBlock);
            }
        }

        _writeDataIndex++;
    }

    /// <summary>
    /// Verifies a block of the opened file.
    /// </summary>
    private void CasVerifyBlock(byte data)
    {
        if (_writeDataIndex == 0)
        {
            _writeLength = data == 0 ? 256 : data;
            _writePos = 0;
        }
        else
        {
            _writeBuffer[_writePos++] = data;

            if (_writePos == _writeLength)
            {
                if (_readFile != null && _readMode == FileReadMode.File)
                {
                    // read block
                    try
                    {
                        _readFile.Read(ReadBuffer, 0, _writeLength);

                        // compare buffer content
                        int i;
                        for (i = 0; i < _writeLength; i++)
                        {
                            if (ReadBuffer[i] != _writeBuffer[i])
                            {
                                EndFunction(CoProcessorConstants.ERR_VERIFY);
                                break;
                            }
                        }

                        if (i >= _writeLength)
                        {
                            EndFunction(CoProcessorConstants.ERR_OK);
                        }
                    }
                    catch
                    {
                        EndFunction(CoProcessorConstants.ERR_DISK_FULL);
                    }
                }
            }
        }

        _writeDataIndex++;
    }

    /// <summary>
    /// Closes the opened file after reading.
    /// </summary>
    private void CasCloseRead()
    {
        if (_readMode == FileReadMode.File)
        {
            if (_readFile != null)
            {
                try
                {
                    _readFile.Close();
                    _readStream!.Close();

                    EndFunction(CoProcessorConstants.ERR_OK);
                }
                catch
                {
                    EndFunction(CoProcessorConstants.ERR_DISK_FULL);
                }
                finally
                {
                    _readFile = null;
                    _readStream = null;
                }
            }
            else
            {
                EndFunction(CoProcessorConstants.ERR_NO_OPENED_FILE);
            }
        }
        else
        {
            _readMode = FileReadMode.File;
            _directoryFile.Close();

            EndFunction(CoProcessorConstants.ERR_OK);
        }
    }

    /// <summary>
    /// Creates a file for writing.
    /// </summary>
    private void CasCreate(byte data)
    {
        if (_writeDataIndex == 0)
        {
            _filenameLengthParam = data;
            _filenameParam = string.Empty;
        }

        // store filename character
        int filenameIndex = _writeDataIndex - 1;
        if (filenameIndex >= 0 && filenameIndex < _filenameLengthParam)
        {
            _filenameParam += (char)data;
        }

        // if last character is received
        if (filenameIndex + 1 == _filenameLengthParam)
        {
            // create file
            if (_writeFile == null)
            {
                string filename = GetFilePath(_filenameParam);
                if (CoProc.Cart.FileSystem.FileExists(filename))
                {
                    EndFunction(CoProcessorConstants.ERR_FILE_EXISTS);
                }
                else if (!CoProc.Cart.FileSystem.DirectoryExists(Path.GetDirectoryName(filename) ?? string.Empty))
                {
                    EndFunction(CoProcessorConstants.ERR_NO_PATH);
                }
                else
                {
                    // try to create file
                    try
                    {
                        _writeStream = CoProc.Cart.FileSystem.OpenFile(filename, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                        _writeFile = new BinaryWriter(_writeStream);

                        // In case of CAS file write UPM header
                        if (string.Compare(Path.GetExtension(filename), ".CAS", true) == 0)
                        {
                            _writeMode = FileWriteMode.CASFile;

                            // create and write empty upm header (close will update it)
                            _writeFile.Write(CasHeaders.CreateUpmHeader(
                                CasHeaders.CasBlockHeaderFileUnbuffered, 0, 0, 0));
                        }
                        else
                        {
                            _writeMode = FileWriteMode.File;
                        }

                        // generate result file name
                        filename = Path.GetFileNameWithoutExtension(filename);
                        _filenameParam = TvcCharacterCodePage.UnicodeStringToTvcString(filename);
                        _filenameLengthParam = _filenameParam.Length;
                        SetReadResult(CoProcessorReadFilename);
                    }
                    catch
                    {
                        EndFunction(CoProcessorConstants.ERR_FILE_EXISTS);
                    }
                }
            }
            else
            {
                // if file is already created
                EndFunction(CoProcessorConstants.ERR_ALREADY_OPENED);
            }
        }

        _writeDataIndex++;
    }

    /// <summary>
    /// Writes a byte to the opened file.
    /// </summary>
    private void CasWriteByte(byte data)
    {
        if (_writeFile == null)
        {
            EndFunction(CoProcessorConstants.ERR_NO_OPENED_FILE);
        }
        else
        {
            try
            {
                // write byte
                _writeFile.Write(data);
                EndFunction(CoProcessorConstants.ERR_OK);
            }
            catch
            {
                EndFunction(CoProcessorConstants.ERR_DISK_FULL);
            }
        }
    }

    /// <summary>
    /// Writes a block of bytes to the opened file.
    /// </summary>
    private void CasWriteBlock(byte data)
    {
        if (_writeDataIndex == 0)
        {
            _writeLength = data == 0 ? 256 : data;
            _writePos = 0;
        }
        else
        {
            _writeBuffer[_writePos++] = data;

            if (_writePos == _writeLength)
            {
                try
                {
                    _writeFile!.Write(_writeBuffer, 0, _writeLength);
                    EndFunction(CoProcessorConstants.ERR_OK);
                }
                catch
                {
                    EndFunction(CoProcessorConstants.ERR_DISK_FULL);
                }
            }
        }

        _writeDataIndex++;
    }

    /// <summary>
    /// Closes the opened file after writing.
    /// </summary>
    private void CasCloseWrite()
    {
        if (_writeFile != null)
        {
            try
            {
                if (_writeMode == FileWriteMode.CASFile)
                {
                    // read back cas program header to determine the file length
                    _writeStream!.Seek(CasHeaders.UpmHeaderLength, SeekOrigin.Begin);
                    ushort fileLength = CasHeaders.ReadProgramFileLength(_writeStream);

                    ushort casLength = (ushort)(fileLength
                        + CasHeaders.UpmHeaderLength
                        + CasHeaders.ProgramHeaderLength);

                    // in case of cas file update header
                    byte[] upmHeader = CasHeaders.CreateUpmHeader(
                        CasHeaders.CasBlockHeaderFileUnbuffered,
                        0,
                        (ushort)(casLength / 128),
                        (byte)(casLength % 128));

                    _writeFile.Seek(0, SeekOrigin.Begin);
                    _writeFile.Write(upmHeader);
                }

                _writeFile.Close();
                _writeStream!.Close();

                EndFunction(CoProcessorConstants.ERR_OK);
            }
            catch
            {
                EndFunction(CoProcessorConstants.ERR_DISK_FULL);
            }
            finally
            {
                _writeFile = null;
                _writeStream = null;
            }
        }
        else
        {
            EndFunction(CoProcessorConstants.ERR_NO_OPENED_FILE);
        }
    }

    private void StartFunctionWithoutParameters()
    {
        _statusCode = CoProcessorConstants.ERR_BUSY;
    }

    private void StartFunctionWithParameters(CoProcessor.CoProcessorWriteHandler writeHandler)
    {
        _statusCode = CoProcessorConstants.ERR_BUSY;
        _writeDataIndex = 0;
        CoProc.CoProcessorWrite = writeHandler;
    }

    private void SetReadResult(CoProcessor.CoProcessorReadHandler readHandler)
    {
        _readFunctionToSet = readHandler;
        CoProc.CoProcessorRead = CoProcessorReadResult;
    }

    /// <summary>
    /// Ends the current function with the given result code.
    /// </summary>
    public void EndFunction(byte resultCode)
    {
        CoProc.Status = resultCode;
        CoProc.CoProcessorRead = null;
        CoProc.CoProcessorWrite = null;
    }

    /// <summary>
    /// Expands a TVC filename with the configured file system folder and a default extension.
    /// </summary>
    private string GetFilePath(string tvcFilename)
    {
        string filename = TvcCharacterCodePage.TvcStringToUnicodeString(tvcFilename);

        if (string.IsNullOrEmpty(Path.GetExtension(filename)))
        {
            filename += ".CAS";
        }

        return Path.Combine(CoProc.Cart.FilesystemFolder, filename);
    }
}
