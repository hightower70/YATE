using System.Buffers.Binary;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SDDual;

/// <summary>
/// An SD card on an SPI bus, byte by byte, after the one of FreeTVC (GPL-3). Cards up to 2 GB are addressed by byte,
/// larger ones (SDHC) by block.
/// </summary>
internal sealed class SdCard : IPortableTvcState
{
    public const int BlockSize = 512;
    public const long MaxStandardSize = 1L << 31;

    // Bits of the first answer to a command
    private const byte Idle = 0x01;
    private const byte IllegalCommand = 0x04;
    private const byte CrcError = 0x08;
    private const byte AddressError = 0x20;
    private const byte ParameterError = 0x40;

    private const byte StartBlock = 0xfe;
    private const byte StartMultipleWrite = 0xfc;
    private const byte StopMultipleWrite = 0xfd;
    private const byte DataAccepted = 0x05;
    private const byte DataCrcError = 0x0b;
    private const byte DataWriteError = 0x0d;
    private const byte ReadFailed = 0x01;
    private const byte ReadOutOfRange = 0x08;

    private const uint HostKnowsHighCapacity = 0x40000000;
    private const int CallsUntilReady = 2;
    private const int MaxOutput = 2 * BlockSize;

    private enum CardMode : byte
    {
        SdBus, // before the first command 0
        Idle,
        Ready
    }

    private enum CardPhase : byte
    {
        Command,
        WriteToken,
        WriteData
    }

    private readonly byte[] _command = new byte[6];
    private readonly List<byte> _input = new();
    private readonly List<byte> _output = new();
    private CardMode _mode;
    private CardPhase _phase;
    private int _commandLength;
    private bool _isApplicationCommand;
    private bool _isCrcOn;
    private int _initCalls;
    private bool _hostKnowsHighCapacity;
    private int _blockLength = BlockSize;
    private bool _isReading;
    private bool _isWritingMany;
    private long _nextOffset;
    private int _outputPosition;

    private byte IdleBit => _mode == CardMode.Idle ? Idle : (byte)0;

    public void PowerOn()
    {
        _mode = CardMode.SdBus;
        _phase = CardPhase.Command;
        _commandLength = 0;
        _isApplicationCommand = _isCrcOn = _hostKnowsHighCapacity = _isReading = _isWritingMany = false;
        _initCalls = 0;
        _blockLength = BlockSize;
        _nextOffset = 0;
        Array.Clear(_command);
        _input.Clear();
        ClearOutput();
    }

    /// <summary>The select line goes active: a command starts over, and what the card was sending is dropped.</summary>
    public void Select()
    {
        _commandLength = 0;
        _isReading = false;
        _input.Clear();
        ClearOutput();
        if (_phase == CardPhase.WriteData)
        {
            _phase = _isWritingMany ? CardPhase.WriteToken : CardPhase.Command;
        }
    }

    /// <summary>Exchanges a byte.</summary>
    public byte Transfer(byte input, RecordedSdMedia media)
    {
        if (_output.Count == 0 && _isReading)
        {
            SendNextBlock(media);
        }

        byte output = 0xff;
        if (_output.Count > 0)
        {
            output = _output[_outputPosition++];
            if (_outputPosition == _output.Count)
            {
                ClearOutput();
            }
        }

        switch (_phase)
        {
            case CardPhase.WriteToken when input == (_isWritingMany ? StartMultipleWrite : StartBlock):
                _phase = CardPhase.WriteData;
                _input.Clear();
                break;

            case CardPhase.WriteToken when _isWritingMany && input == StopMultipleWrite:
                _isWritingMany = false;
                _phase = CardPhase.Command;
                Send(0xff, 0x00, 0x00); // busy
                break;

            case CardPhase.WriteData:
                _input.Add(input);
                if (_input.Count == BlockSize + 2)
                {
                    EndWriteBlock(media);
                }

                break;

            case CardPhase.Command when _commandLength > 0 || (input & 0xc0) == 0x40:
                _command[_commandLength++] = input;
                if (_commandLength == _command.Length)
                {
                    _commandLength = 0;
                    Execute(media);
                }

                break;
        }

        return output;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _mode);
        archive.Sync(ref _phase);
        archive.Sync(_command);
        archive.Sync(ref _commandLength, 0, _command.Length - 1);
        archive.Sync(ref _isApplicationCommand);
        archive.Sync(ref _isCrcOn);
        archive.Sync(ref _initCalls);
        archive.Sync(ref _hostKnowsHighCapacity);
        archive.Sync(ref _blockLength, 1, BlockSize);
        archive.Sync(ref _isReading);
        archive.Sync(ref _isWritingMany);
        archive.Sync(ref _nextOffset);
        SyncList(_output, MaxOutput);
        archive.Sync(ref _outputPosition, 0, Math.Max(0, _output.Count - 1));
        SyncList(_input, BlockSize + 1);

        void SyncList(List<byte> list, int maxLength)
        {
            byte[] bytes = archive.Sync(list.ToArray(), maxLength);
            if (archive.IsLoading)
            {
                list.Clear();
                list.AddRange(bytes);
            }
        }
    }

    private void Execute(RecordedSdMedia media)
    {
        int index = _command[0] & 0x3f;
        uint argument = BinaryPrimitives.ReadUInt32BigEndian(_command.AsSpan(1));
        bool isCrcRight = GetCrc7(_command.AsSpan(0, 5)) == _command[5];
        bool isApplicationCommand = _isApplicationCommand;
        _isApplicationCommand = false;
        if (_mode == CardMode.SdBus)
        {
            // Only command 0 brings the card to the SPI bus, everything else is not for it.
            if (index == 0 && isCrcRight)
            {
                _mode = CardMode.Idle;
                _initCalls = 0;
                Send(Idle);
            }

            return;
        }

        if (!isCrcRight && (_isCrcOn || index is 0 or 8))
        {
            Send((byte)(IdleBit | CrcError));
            return;
        }

        if (index != 12)
        {
            _isReading = false;
            ClearOutput();
        }

        if (isApplicationCommand && index == 41)
        {
            Initialize(argument, media);
            return;
        }

        if (isApplicationCommand && index == 23) // how many blocks to erase before writing, only a hint
        {
            Send(IdleBit);
            return;
        }

        if (_mode == CardMode.Idle && index is not (0 or 1 or 8 or 55 or 58 or 59))
        {
            Send(Idle | IllegalCommand);
            return;
        }

        switch (index)
        {
            case 0: // go idle
                _mode = CardMode.Idle;
                _initCalls = 0;
                _blockLength = BlockSize;
                _isCrcOn = false;
                _isWritingMany = false;
                _phase = CardPhase.Command;
                Send(Idle);
                break;

            case 1:
                Initialize(argument, media);
                break;

            case 8: // whether the voltage is accepted, and the pattern back
                Send(IdleBit, 0x00, 0x00, (byte)((argument >> 8 & 0x0f) == 1 ? 1 : 0), (byte)argument);
                break;

            case 9:
                Send(0);
                SendData(DescribeCard(media));
                break;

            case 10: // no real manufacturer
                Send(0);
                SendData(AddCrc7([0x00, (byte)'Y', (byte)'A', .. "YATE "u8, 0x10, 0x00, 0x00, 0x00, 0x01, 0x01, 0xac]));
                break;

            case 12: // stop reading
                _isReading = false;
                ClearOutput();
                Send(0xff, 0x00, 0x00);
                break;

            case 13: // status
                Send(0, 0);
                break;

            case 16 when !media.IsHighCapacity && argument is 0 or > BlockSize:
                Send(ParameterError);
                break;

            case 16: // block length
                _blockLength = media.IsHighCapacity ? BlockSize : (int)argument;
                Send(0);
                break;

            case 17 or 18: // read one or more blocks
                if (FindOffset(argument, media))
                {
                    Send(0);
                    _isReading = true;
                    SendNextBlock(media);
                    _isReading &= index == 18;
                }

                break;

            case 24 or 25: // write one or more blocks
                if (!media.IsHighCapacity && argument % BlockSize != 0)
                {
                    Send(AddressError);
                }
                else if (FindOffset(argument, media))
                {
                    Send(0);
                    _isWritingMany = index == 25;
                    _phase = CardPhase.WriteToken;
                }

                break;

            case 55: // the next command is an application command
                _isApplicationCommand = true;
                Send(IdleBit);
                break;

            case 58: // whether the card is ready and has a high capacity, and 2.7-3.6 V
                Send(IdleBit, (byte)(_mode != CardMode.Ready ? 0 : media.IsHighCapacity ? 0xc0 : 0x80), 0xff, 0x80, 0x00);
                break;

            case 59:
                _isCrcOn = (argument & 1) != 0;
                Send(IdleBit);
                break;

            default:
                Send((byte)(IdleBit | IllegalCommand));
                break;
        }
    }

    // A card of high capacity stays idle for a host that does not know such cards. The firmware says so only in the first
    // call, and is known to work with them, so the first one counts.
    private void Initialize(uint argument, RecordedSdMedia media)
    {
        if (_initCalls == 0)
        {
            _hostKnowsHighCapacity = (argument & HostKnowsHighCapacity) != 0;
        }

        _initCalls = Math.Min(_initCalls + 1, CallsUntilReady);
        if (_initCalls == CallsUntilReady && (!media.IsHighCapacity || _hostKnowsHighCapacity))
        {
            _mode = CardMode.Ready;
        }

        Send(IdleBit);
    }

    private bool FindOffset(uint argument, RecordedSdMedia media)
    {
        int length = media.IsHighCapacity ? BlockSize : _blockLength;
        long offset = media.IsHighCapacity ? (long)argument * BlockSize : argument;
        if (offset + length > media.Size)
        {
            Send(ParameterError);
            return false;
        }

        if (offset % BlockSize + length > BlockSize)
        {
            Send(AddressError);
            return false;
        }

        _nextOffset = offset;

        return true;
    }

    private void SendNextBlock(RecordedSdMedia media)
    {
        int length = media.IsHighCapacity ? BlockSize : _blockLength;
        bool isInside = _nextOffset >= 0 && _nextOffset + length <= media.Size;
        byte[]? block = isInside ? media.Read(_nextOffset, length) : null;
        if (block is null)
        {
            _isReading = false;
            Send(0xff, isInside ? ReadFailed : ReadOutOfRange);
            return;
        }

        _nextOffset += length;
        SendData(block);
    }

    private void EndWriteBlock(RecordedSdMedia media)
    {
        byte[] block = [.. _input.Take(BlockSize)];
        int crc = _input[BlockSize] << 8 | _input[BlockSize + 1];
        byte answer = DataAccepted;
        if (_isCrcOn && crc != GetCrc16(block))
        {
            answer = DataCrcError;
        }
        else if (_nextOffset < 0 || _nextOffset + BlockSize > media.Size || media.IsReadOnly || !media.Write(_nextOffset, block))
        {
            answer = DataWriteError;
        }

        _nextOffset += BlockSize;
        _input.Clear();
        Send(answer, 0x00, 0x00); // and busy
        _isWritingMany &= answer == DataAccepted;
        _phase = _isWritingMany ? CardPhase.WriteToken : CardPhase.Command;
    }

    private void Send(params ReadOnlySpan<byte> answer) => _output.AddRange(answer);

    private void SendData(byte[] data)
    {
        ushort crc = GetCrc16(data);
        Send([0xff, StartBlock, .. data, (byte)(crc >> 8), (byte)crc]);
    }

    private void ClearOutput()
    {
        _output.Clear();
        _outputPosition = 0;
    }

    /// <summary>The register that tells the size of the card (CSD), version 1 or 2.</summary>
    private static byte[] DescribeCard(RecordedSdMedia media)
    {
        if (media.IsHighCapacity)
        {
            uint size = (uint)Math.Min(media.Size >> 19, 0x400000) - 1; // in steps of 512 KB

            return AddCrc7([0x40, 0x0e, 0x00, 0x32, 0x5b, 0x59, 0x00, (byte)(size >> 16 & 0x3f), (byte)(size >> 8), (byte)size,
                0x7f, 0x80, 0x0a, 0x40, 0x00]);
        }

        int blockBits = media.Size > 1L << 30 ? 10 : 9;
        long blocks = media.Size >> blockBits;
        int multiplier = 0;
        while (multiplier < 7 && blocks >> (multiplier + 2) > 4096)
        {
            multiplier++;
        }

        int count = (int)Math.Clamp(blocks >> (multiplier + 2), 1, 4096) - 1;

        return AddCrc7([0x00, 0x26, 0x00, 0x32, 0x5b, (byte)(0x50 | blockBits), (byte)(0x80 | count >> 10), (byte)(count >> 2),
            (byte)((count & 3) << 6 | 0x2e), (byte)(0xb8 | multiplier >> 1), (byte)((multiplier & 1) << 7 | 0x7f), 0x80,
            (byte)(0x08 | blockBits >> 2), (byte)((blockBits & 3) << 6), 0x00]);
    }

    private static byte[] AddCrc7(byte[] data) => [.. data, GetCrc7(data)];

    /// <summary>With the end bit, as it is sent.</summary>
    internal static byte GetCrc7(ReadOnlySpan<byte> data)
    {
        int crc = 0;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc << 1 ^ ((crc & 0x80) != 0 ? 0x12 : 0)) & 0xff; // the polynomial 09h, one bit to the left
            }
        }

        return (byte)(crc | 1);
    }

    internal static ushort GetCrc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (byte value in data)
        {
            crc ^= (ushort)(value << 8);
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (ushort)(crc << 1 ^ ((crc & 0x8000) != 0 ? 0x1021 : 0));
            }
        }

        return crc;
    }
}
