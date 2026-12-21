using System.IO;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SDCart;

/// <summary>
/// Builds the pseudo BASIC directory listing that is returned when the TVC opens
/// the special "+" file on the SDCart.
/// </summary>
internal sealed class DirectoryFile : IPortableTvcState
{
    public const int DirectoryBufferSize = 512;
    private const int DirectoryFileNameLength = 21;
    private const int DirectoryExtensionLength = 3;
    private const int MaxPathLineLength = 24;

    // directory members
    private IReadOnlyList<ExpansionFileEntry> _directoryInfo = System.Array.Empty<ExpansionFileEntry>();
    private readonly byte[] _directoryBuffer;
    private int _directoryPos;
    private int _directoryIndex;
    private int _lineNumber;

    private readonly byte[] _pathHeader1 = { 0x00, 0x01, 0x00, 0xD6, 0x20, 0xC4, 0x20, 0x34, 0xA0, 0xBC, 0x20, 0x31, 0xFD, 0xDD, 0x20, 0x22, 0x20, 0x6B, 0x42, 0x20, 0x22, 0xA0, 0x43, 0x48, 0x52, 0x24, 0x96, 0x33, 0x34, 0x95, 0xA0, 0x22 };
    private readonly byte[] _pathHeader2 = { 0x22, 0xA0, 0x43, 0x48, 0x52, 0x24, 0x96, 0x33, 0x34, 0x95, 0xA0, 0x22 };
    private readonly byte[] _pathFooter = { 0x22, 0xA0, 0xFD, 0xD6, 0x20, 0xC4, 0x20, 0x31, 0xA0, 0xBC, 0x20, 0x34, 0xFD, 0xDD, 0xFF };
    private readonly byte[] _filenameHeader1 = { 0x00, 0x01, 0x00, 0xDD, 0x20, 0x22, 0x20, 0x20, 0x20, 0x20, 0x22, 0xA0, 0x43, 0x48, 0x52, 0x24, 0x96, 0x33, 0x34, 0x95, 0xA0, 0x22 };
    private readonly byte[] _filenameHeader2 = { 0x22, 0xA0, 0x43, 0x48, 0x52, 0x24, 0x96, 0x33, 0x34, 0x95, 0xA0, 0x22 };
    private readonly byte[] _filenameFooter = { 0x22, 0xFF };

    public Cassette Cas { get; }

    public DirectoryFile(Cassette cassette)
    {
        Cas = cassette;
        _directoryBuffer = new byte[DirectoryBufferSize];
    }

    public void SyncState(StateArchive archive)
    {
        _directoryInfo = RecordedFileSystem.SyncEntries(archive, _directoryInfo);
        archive.Sync(_directoryBuffer);
        archive.Sync(ref _directoryPos, 0, DirectoryBufferSize);
        archive.Sync(ref _directoryIndex, 0, int.MaxValue);
        archive.Sync(ref _lineNumber);
    }

    public void Open()
    {
        int bufferPos = 0;
        int dirLength = 0;

        // path display length
        StoreRootPathInfo(ref bufferPos);
        dirLength += bufferPos;
        bufferPos = 0;

        // files display length
        _directoryInfo = Cas.CoProc.Cart.FileSystem.EnumerateFiles(Cas.CoProc.Cart.FilesystemFolder);
        foreach (ExpansionFileEntry fileInfo in _directoryInfo)
        {
            StoreFileInfo(ref bufferPos, fileInfo);
            dirLength += bufferPos;
            bufferPos = 0;
        }

        dirLength += 1; // Terminator Basic program zero

        // Create CAS header
        byte[] casHeader = CasHeaders.CreateProgramHeader(1, (ushort)dirLength, 0xff);
        System.Array.Copy(casHeader, 0, _directoryBuffer, 0, casHeader.Length);

        _directoryPos = 0;
        _directoryIndex = 0;
    }

    public void Close()
    {
        _directoryInfo = System.Array.Empty<ExpansionFileEntry>();
    }

    public void ReadByte()
    {
        if (_directoryPos < _directoryBuffer.Length)
        {
            // directory mode
            Cas.ReadByteBuffer = _directoryBuffer[_directoryPos++];
        }
        else
        {
            Cas.EndFunction(CoProcessorConstants.ERR_END_OF_FILE);
        }
    }

    internal void ReadBlock()
    {
        if (_directoryIndex == 0)
        {
            _directoryPos = 0;
            StoreRootPathInfo(ref _directoryPos);
        }

        if (_directoryIndex < _directoryInfo.Count)
        {
            while (_directoryPos < Cassette.InternalBufferSize && _directoryIndex < _directoryInfo.Count)
            {
                StoreFileInfo(ref _directoryPos, _directoryInfo[_directoryIndex]);
                _directoryIndex++;
            }

            if (_directoryIndex == _directoryInfo.Count)
            {
                _directoryBuffer[_directoryPos++] = 0x00; // terminator
            }
        }

        if (_directoryIndex < _directoryInfo.Count || _directoryPos != 0)
        {
            System.Buffer.BlockCopy(_directoryBuffer, 0, Cas.ReadBuffer, 0, Cassette.InternalBufferSize);
            System.Buffer.BlockCopy(_directoryBuffer, Cassette.InternalBufferSize, _directoryBuffer, 0, Cassette.InternalBufferSize);

            if (_directoryPos > Cassette.InternalBufferSize)
            {
                _directoryPos -= Cassette.InternalBufferSize;
            }
            else
            {
                _directoryPos = 0;
            }
        }
        else
        {
            Cas.EndFunction(CoProcessorConstants.ERR_END_OF_FILE);
        }
    }

    private void StoreRootPathInfo(ref int inBufferPos)
    {
        const string rootFolder = "\\Defaultpath";

        int length = 0;
        _lineNumber = 1;

        // header 1
        System.Array.Copy(_pathHeader1, 0, _directoryBuffer, inBufferPos, _pathHeader1.Length);
        length += _pathHeader1.Length;

        // path
        int pos = 0;
        while (pos < rootFolder.Length && pos < MaxPathLineLength)
        {
            _directoryBuffer[inBufferPos + length] = (byte)TvcCharacterCodePage.UnicodeCharToTvcChar(rootFolder[pos]);
            pos++;
            length++;
        }

        // header 2
        System.Array.Copy(_pathHeader2, 0, _directoryBuffer, inBufferPos + length, _pathHeader2.Length);
        length += _pathHeader2.Length;

        while (pos < MaxPathLineLength + 1)
        {
            _directoryBuffer[inBufferPos + length] = (byte)' ';
            pos++;
            length++;
        }

        // footer
        System.Array.Copy(_pathFooter, 0, _directoryBuffer, inBufferPos + length, _pathFooter.Length);
        length += _pathFooter.Length;

        // update basic line length
        _directoryBuffer[inBufferPos] = (byte)length;
        inBufferPos += length;
    }

    private void StoreFileInfo(ref int inBufferPos, ExpansionFileEntry inFileInfo)
    {
        string name = Path.GetFileNameWithoutExtension(inFileInfo.Name);
        int length = 0;

        // header 1
        System.Array.Copy(_filenameHeader1, 0, _directoryBuffer, inBufferPos, _filenameHeader1.Length);
        length += _filenameHeader1.Length;

        // update basic line number
        _directoryBuffer[inBufferPos + 1] = (byte)(_lineNumber % 256);
        _directoryBuffer[inBufferPos + 2] = (byte)(_lineNumber / 256);

        // store file length in kb
        int fileLength = (int)((inFileInfo.Length + 1023) / 1024);

        if (fileLength > 999)
        {
            _directoryBuffer[inBufferPos + 6] = (byte)'x';
            _directoryBuffer[inBufferPos + 7] = (byte)'x';
            _directoryBuffer[inBufferPos + 8] = (byte)'x';
        }
        else
        {
            if (fileLength >= 100)
            {
                _directoryBuffer[inBufferPos + 6] = (byte)(fileLength / 100 + '0');
            }

            if (fileLength >= 10)
            {
                _directoryBuffer[inBufferPos + 7] = (byte)((fileLength % 100) / 10 + '0');
            }

            _directoryBuffer[inBufferPos + 8] = (byte)(fileLength % 10 + '0');
        }

        // store filename
        int pos = 0;
        while (pos < name.Length && pos < DirectoryFileNameLength)
        {
            _directoryBuffer[inBufferPos + length] = (byte)TvcCharacterCodePage.UnicodeCharToTvcChar(name[pos]);
            pos++;
            length++;
        }

        // header 2
        System.Array.Copy(_filenameHeader2, 0, _directoryBuffer, inBufferPos + length, _filenameHeader2.Length);
        length += _filenameHeader2.Length;

        // padding filename with spaces
        while (pos < DirectoryFileNameLength + 1)
        {
            _directoryBuffer[inBufferPos + length] = (byte)' ';
            pos++;
            length++;
        }

        // extension
        string extension = Path.GetExtension(inFileInfo.Name);
        if (extension.StartsWith('.'))
        {
            extension = extension.Substring(1);
        }

        for (int i = 0; i < DirectoryExtensionLength; i++)
        {
            if (i < extension.Length)
            {
                _directoryBuffer[inBufferPos + length] = (byte)TvcCharacterCodePage.UnicodeCharToTvcChar(extension[i]);
            }
            else
            {
                _directoryBuffer[inBufferPos + length] = (byte)' ';
            }

            length++;
        }

        // footer
        System.Array.Copy(_filenameFooter, 0, _directoryBuffer, inBufferPos + length, _filenameFooter.Length);
        length += _filenameFooter.Length;

        // update basic line length
        _directoryBuffer[inBufferPos] = (byte)length;
        inBufferPos += length;
        _lineNumber++;
    }
}
