using System.Security.Cryptography;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.MultiCart;

internal sealed class PortableSst39Sf040 : IPortableTvcState
{
    public const int FlashSize = 512 * 1024;

    private enum OperationMode
    {
        Normal,
        Identification,
        ChipErase,
        ByteWrite
    }

    private readonly byte[] _rom = new byte[FlashSize];
    private readonly IExpansionFileSystem _fileSystem;
    private readonly int _offset;
    private readonly bool _sharesFile;
    private OperationMode _mode;
    private int _commandSequence;
    private ulong? _contentHash;

    /// <param name="offset">Where the chip's contents start in the file.</param>
    /// <param name="sharesFile">The file holds the other chip too, so saving changes only this chip's part of it.</param>
    public PortableSst39Sf040(string fileName, IExpansionFileSystem fileSystem, int offset = 0, bool sharesFile = false)
    {
        FileName = fileName;
        _fileSystem = fileSystem;
        _offset = offset;
        _sharesFile = sharesFile;
        Array.Fill(_rom, (byte)0xff);
    }

    public string FileName { get; }
    public bool ContentChanged { get; private set; }

    public void Load()
    {
        ContentChanged = false;
        _contentHash = null;
        if (string.IsNullOrWhiteSpace(FileName) || !_fileSystem.FileExists(FileName))
        {
            return;
        }

        byte[] data = _fileSystem.ReadAllBytes(FileName);
        int copyLength = Math.Clamp(data.Length - _offset, 0, _rom.Length);
        Buffer.BlockCopy(data, _offset, _rom, 0, copyLength);
        if (copyLength < _rom.Length)
        {
            Array.Fill(_rom, (byte)0xff, copyLength, _rom.Length - copyLength);
        }
    }

    public void Save()
    {
        if (string.IsNullOrWhiteSpace(FileName))
        {
            return;
        }

        if (_sharesFile)
        {
            byte[] file = _fileSystem.FileExists(FileName) ? _fileSystem.ReadAllBytes(FileName) : [];
            if (file.Length < _offset + FlashSize)
            {
                int oldLength = file.Length;
                Array.Resize(ref file, _offset + FlashSize);
                file.AsSpan(oldLength).Fill(0xff);
            }

            _rom.CopyTo(file, _offset);
            _fileSystem.WriteAllBytes(FileName, file);
        }
        else
        {
            _fileSystem.WriteAllBytes(FileName, _rom);
        }

        ContentChanged = false;
    }

    /// <summary>
    /// The state holds only a fingerprint of the content. The content is a file of the user, which has moved on if it was
    /// programmed since; loading an old state must not take that back.
    /// </summary>
    public void SyncState(StateArchive archive)
    {
        _contentHash ??= BitConverter.ToUInt64(SHA256.HashData(_rom));
        if (archive.Sync(_contentHash.Value) != _contentHash)
        {
            throw new InvalidDataException("The flash memory of the MultiCart has been programmed since this state was saved.");
        }

        archive.Sync(ref _mode);
        archive.Sync(ref _commandSequence);
    }

    public byte MemoryRead(int address)
    {
        return _mode switch
        {
            OperationMode.Identification => address switch
            {
                0 => 0xbf,
                1 => 0xb7,
                _ => 0xff
            },
            _ => address >= 0 && address < _rom.Length ? _rom[address] : (byte)0xff
        };
    }

    public void MemoryWrite(int address, byte data)
    {
        if (address < 0 || address >= _rom.Length)
        {
            return;
        }

        if (_mode == OperationMode.ByteWrite)
        {
            _rom[address] = data;
            _contentHash = null;
            ContentChanged = true;
            ResetFlashMode();
            return;
        }

        switch (_commandSequence)
        {
            case 0:
                if (address == 0x5555 && data == 0xaa)
                {
                    _commandSequence++;
                }
                else if (address == 0x5555 && data == 0xf0)
                {
                    ResetFlashMode();
                }
                else
                {
                    ResetFlashMode();
                }
                break;

            case 1:
                if (address == 0x2aaa && data == 0x55)
                {
                    _commandSequence++;
                }
                else
                {
                    ResetFlashMode();
                }
                break;

            case 2:
                if (address == 0x5555)
                {
                    HandleThirdCommandByte(data);
                }
                else
                {
                    ResetFlashMode();
                }
                break;

            case 3:
                if (_mode == OperationMode.ChipErase && address == 0x5555 && data == 0xaa)
                {
                    _commandSequence++;
                }
                else
                {
                    ResetFlashMode();
                }
                break;

            case 4:
                if (_mode == OperationMode.ChipErase && address == 0x2aaa && data == 0x55)
                {
                    _commandSequence++;
                }
                else
                {
                    ResetFlashMode();
                }
                break;

            case 5:
                if (_mode == OperationMode.ChipErase && address == 0x5555 && data == 0x10)
                {
                    Array.Fill(_rom, (byte)0xff);
                    _contentHash = null;
                    ContentChanged = true;
                }

                ResetFlashMode();
                break;

            default:
                ResetFlashMode();
                break;
        }
    }

    private void HandleThirdCommandByte(byte data)
    {
        switch (data)
        {
            case 0x90:
                _commandSequence = 0;
                _mode = OperationMode.Identification;
                break;

            case 0xf0:
                ResetFlashMode();
                break;

            case 0x80:
                _mode = OperationMode.ChipErase;
                _commandSequence++;
                break;

            case 0xa0:
                _mode = OperationMode.ByteWrite;
                _commandSequence++;
                break;

            default:
                ResetFlashMode();
                break;
        }
    }

    private void ResetFlashMode()
    {
        _mode = OperationMode.Normal;
        _commandSequence = 0;
    }
}
