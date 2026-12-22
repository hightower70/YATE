#nullable enable

namespace YATE.Core.Emulation.Files.TapeDecoding;

/// <summary>
/// Finds programs in the sound of a tape: TVCTape's demodulator and decoder (Laszlo Arvai, BSD licence). Samples are
/// 16-bit at 44.1 kHz and go through a <see cref="TapeSignalCleaner"/> first.
/// </summary>
/// <remarks>
/// The demodulator measures each period between zero crossings to a hundredth of a sample, and keeps the average of the
/// last 256 periods to follow the speed of the tape. After a leading signal of 2128 Hz, the sync period (1359 Hz) is
/// placed by a vote of three half periods. A bit is one when its period is shorter than the middle of zero (1812 Hz) and
/// one (2577 Hz). A program whose checksums do not match is kept, and marked; a data block cut short is filled with
/// zeroes.
/// </remarks>
public sealed class TapeDecoder
{
    public const int SampleRate = 44_100;

    private const int Oversampling = 100;
    private const int SyncFrequency = 1359;
    private const int ZeroFrequency = 1812;
    private const int LeadingFrequency = 2128;
    private const int OneFrequency = 2577;
    private const int MiddleFrequency = (ZeroFrequency + OneFrequency) / 2;
    private const int SyncPeriod = SampleRate * Oversampling / SyncFrequency;
    private const int LeadingPeriod = SampleRate * Oversampling / LeadingFrequency;
    private const int LeadingTolerance = 30; // %
    private const int SyncTolerance = 15; // %
    private const int LeadingMin = LeadingPeriod - (LeadingPeriod * LeadingTolerance + 50) / 100;
    private const int LeadingMax = LeadingPeriod + (LeadingPeriod * LeadingTolerance + 50) / 100;
    private const int MiddlePeriodCount = 256;
    private const int SectorEndPeriods = 5;
    private const int MaxNameLength = 16;
    private const int MaxSectorLength = 256;

    private const byte BlockMark = 0x6a;
    private const byte HeaderBlock = 0xff;
    private const byte DataBlock = 0x00;
    private const byte Unbuffered = 0x11;
    private const byte EndOfFile = 0xff;

    private enum DecoderState
    {
        Idle,
        WaitingForLeading,
        WaitingForSync,
        SyncDetected,
        ReadingData,
        SectorEnd
    }

    private enum ReaderState
    {
        Idle,
        BlockHeader,
        SectorHeader,
        NameLength,
        Name,
        ProgramHeader,
        SectorEnd,
        Data
    }

    private readonly TapeSignalCleaner _cleaner;
    private readonly int[] _middlePeriods = new int[MiddlePeriodCount];
    private readonly byte[] _blockHeader = new byte[6];
    private readonly byte[] _sectorHeader = new byte[2];
    private readonly byte[] _programHeader = new byte[16];
    private readonly byte[] _sectorEnd = new byte[3];
    private readonly byte[] _name = new byte[MaxNameLength];
    private readonly byte[] _data = new byte[65536 + MaxSectorLength];

    private DecoderState _state = DecoderState.Idle;
    private ReaderState _reader = ReaderState.Idle;
    private bool _isHigh;
    private bool _phaseMode;
    private int _previousSample;
    private int _highLength;
    private int _lowLength;
    private int _syncFirstHalf;
    private int _syncSecondHalf;
    private int _middleIndex;
    private int _middlePeriod;
    private long _middleSum;
    private byte _dataByte;
    private int _bitCount;
    private int _byteIndex;
    private int _nameLength;
    private int _sectorLength;
    private int _sectorEndPeriods;
    private bool _isHeaderValid;
    private ushort _checksum;
    private int _dataLength;
    private int _dataIndex;
    private bool _hasChecksumError;
    private long _sampleCount;
    private long _blockStart;
    private long _programStart = -1;

    public TapeDecoder(TapeFilter filter) => _cleaner = new TapeSignalCleaner(filter);

    /// <summary>Called with each program found, also with one whose checksums do not match.</summary>
    public event Action<TapeProgram>? ProgramFound;

    /// <summary>The cleaned signal, 64 samples later than the one put in.</summary>
    public event Action<int>? CleanSample;

    /// <summary>A leading signal or a block is being read.</summary>
    public bool IsReading => _state is DecoderState.WaitingForSync or DecoderState.SyncDetected or DecoderState.ReadingData;

    public long SampleCount => _sampleCount;

    public void Process(ReadOnlySpan<short> samples)
    {
        foreach (short sample in samples)
        {
            Process(sample);
        }
    }

    public void Process(int sample)
    {
        int clean = _cleaner.Process(sample);
        CleanSample?.Invoke(clean);
        if (Decode(clean))
        {
            FinishProgram();
        }

        _sampleCount++;
    }

    /// <summary>A tenth of a second of silence, which ends a program the recording cuts short.</summary>
    public void Flush()
    {
        for (int i = 0; i < SampleRate / 10; i++)
        {
            Process(0);
        }
    }

    /// <summary>Decodes a whole recording.</summary>
    public static IReadOnlyList<TapeProgram> Decode(ReadOnlySpan<short> samples, TapeFilter filter, Action<int>? cleanSample = null)
    {
        var decoder = new TapeDecoder(filter);
        var programs = new List<TapeProgram>();
        decoder.ProgramFound += programs.Add;
        if (cleanSample is not null)
        {
            decoder.CleanSample += cleanSample;
        }

        decoder.Process(samples);
        decoder.Flush();

        return programs;
    }

    private void FinishProgram()
    {
        byte[] header = (byte[])_programHeader.Clone();
        int length = Math.Min(_dataLength, 65535);
        Array.Clear(_data, _dataIndex, Math.Max(length - _dataIndex, 0)); // what the tape did not have
        header[2] = (byte)length;
        header[3] = (byte)(length >> 8);
        string name = TvcText.ToUnicode(_name.AsSpan(0, _nameLength));
        double seconds = (_programStart < 0 ? _blockStart : _programStart) / (double)SampleRate;
        ProgramFound?.Invoke(new TapeProgram(name, header, _data.AsSpan(0, length).ToArray(), _blockHeader[4] != 0, _hasChecksumError, seconds));
        _programStart = -1;
        _dataLength = 0;
        _dataIndex = 0;
    }

    // --- The demodulator ---

    /// <returns>True when a program has been read.</returns>
    private bool Decode(int sample)
    {
        int high = _highLength, low = _lowLength;
        bool wasHigh = _isHigh;
        bool isHalfEnd = false;
        int period = 0;
        if (!_isHigh)
        {
            if (sample > 0)
            {
                int part = Oversampling * _previousSample / (_previousSample - sample);
                _lowLength += part;
                period = _highLength + _lowLength;
                _highLength = Oversampling - part;
                isHalfEnd = true;
                _isHigh = true;
            }
            else
            {
                _lowLength += Oversampling;
            }
        }
        else if (sample < 0)
        {
            int part = Oversampling * _previousSample / (_previousSample - sample);
            _highLength += part;
            period = _highLength + _lowLength;
            _lowLength = Oversampling - part;
            isHalfEnd = true;
            _isHigh = false;
        }
        else
        {
            _highLength += Oversampling;
        }

        _previousSample = sample;
        if (!isHalfEnd)
        {
            // The signal is lost
            return high + low > SyncPeriod * (100 + LeadingTolerance) / 100 && Restart();
        }

        switch (_state)
        {
            case DecoderState.Idle:
                _middleIndex = 0;
                _state = DecoderState.WaitingForLeading;
                break;

            case DecoderState.WaitingForLeading:
                if (period is >= LeadingMin and <= LeadingMax)
                {
                    UpdateMiddle(LeadingFrequency, period);
                    if (_middleIndex == 0) // a whole buffer of leading signal
                    {
                        _state = DecoderState.WaitingForSync;
                        _cleaner.IsLevelControl = true;
                        _blockStart = _sampleCount - MiddlePeriodCount * LeadingPeriod / Oversampling;
                    }
                }
                else
                {
                    return Restart();
                }

                break;

            case DecoderState.WaitingForSync:
            {
                int expectedSync = (MiddleFrequency * _middlePeriod + SyncFrequency / 2) / SyncFrequency;
                int syncMin = expectedSync - (SyncPeriod * SyncTolerance + 50) / 100;
                int syncMax = expectedSync + (SyncPeriod * SyncTolerance + 50) / 100;
                if (period is >= LeadingMin and <= LeadingMax)
                {
                    UpdateMiddle(LeadingFrequency, period);
                }
                else if (period >= syncMin && period <= syncMax)
                {
                    _syncFirstHalf = high;
                    _syncSecondHalf = low;
                    _state = DecoderState.SyncDetected;
                }
                else if (period < LeadingMin || period > syncMax)
                {
                    return Restart();
                }

                break;
            }

            case DecoderState.SyncDetected:
            {
                // Which two of the last three half periods are the sync: a vote
                int syncHalf = (MiddleFrequency * _middlePeriod / SyncFrequency + 1) / 2;
                int leadingHalf = (MiddleFrequency * _middlePeriod / LeadingFrequency + 1) / 2;
                int zeroHalf = (MiddleFrequency * _middlePeriod / ZeroFrequency + 1) / 2;
                int third = wasHigh ? high : low;
                int first = 0, second = 0;
                _ = Math.Abs(_syncFirstHalf - _syncSecondHalf) < Math.Abs(_syncSecondHalf - third) ? first++ : second++;
                _ = Math.Abs(_syncFirstHalf - leadingHalf) < Math.Abs(_syncFirstHalf - syncHalf) ? second++ : first++;
                _ = Math.Abs(third - syncHalf) < Math.Abs(third - zeroHalf) ? second++ : first++;
                _phaseMode = first > second ? _isHigh : wasHigh;
                _state = DecoderState.ReadingData;
                _bitCount = 0;
                _dataByte = 0;
                ChangeReader(ReaderState.BlockHeader);
                break;
            }

            case DecoderState.ReadingData:
                if (wasHigh == _phaseMode)
                {
                    _dataByte >>= 1;
                    if (period <= _middlePeriod)
                    {
                        _dataByte |= 0x80;
                        UpdateMiddle(OneFrequency, period);
                    }
                    else
                    {
                        UpdateMiddle(ZeroFrequency, period);
                    }

                    if (++_bitCount == 8)
                    {
                        _bitCount = 0;
                        return StoreByte(_dataByte);
                    }
                }

                break;

            case DecoderState.SectorEnd:
                if (++_sectorEndPeriods >= SectorEndPeriods)
                {
                    return Restart();
                }

                break;
        }

        return false;
    }

    /// <returns>True when the signal stopped in the middle of a program's data that can still be kept.</returns>
    private bool Restart()
    {
        bool isCut = _reader == ReaderState.Data;
        _state = DecoderState.Idle;
        _cleaner.IsLevelControl = false;
        _reader = ReaderState.Idle;
        if (isCut && _isHeaderValid)
        {
            _hasChecksumError = true;
            _isHeaderValid = false;

            return true;
        }

        return false;
    }

    private void UpdateMiddle(int frequency, int period)
    {
        int middle = (period * frequency + MiddleFrequency / 2) / MiddleFrequency;
        _middleSum += middle - _middlePeriods[_middleIndex];
        _middlePeriods[_middleIndex] = middle;
        _middleIndex = (_middleIndex + 1) % MiddlePeriodCount;
        _middlePeriod = (ushort)(_middleSum / MiddlePeriodCount);
    }

    // --- The blocks ---

    private bool StoreByte(byte value)
    {
        switch (_reader)
        {
            case ReaderState.BlockHeader:
                if (Collect(value, _blockHeader, addToChecksum: false))
                {
                    if (!IsBlockHeaderValid())
                    {
                        _reader = ReaderState.Idle;
                        return Restart();
                    }

                    ChangeReader(ReaderState.SectorHeader);
                    _isHeaderValid = _blockHeader[2] == DataBlock; // a header block makes the last one invalid
                    if (_blockHeader[2] == HeaderBlock)
                    {
                        _programStart = _blockStart;
                    }

                    _dataIndex = 0;
                    _hasChecksumError = false;
                    _checksum = 0;
                    AddToChecksum(_blockHeader.AsSpan(1));
                }

                break;

            case ReaderState.SectorHeader:
                if (Collect(value, _sectorHeader, addToChecksum: true))
                {
                    if (_blockHeader[2] == HeaderBlock)
                    {
                        if (_sectorHeader[0] != 0)
                        {
                            _reader = ReaderState.Idle;
                            return Restart();
                        }

                        _sectorLength = _sectorHeader[1] == 0 ? MaxSectorLength : _sectorHeader[1];
                        ChangeReader(ReaderState.NameLength);
                    }
                    else
                    {
                        if (_dataLength == 0)
                        {
                            _dataLength = _blockHeader[5] * MaxSectorLength;
                        }

                        _sectorLength = _sectorHeader[1] == 0 ? MaxSectorLength : _sectorHeader[1];
                        ChangeReader(ReaderState.Data);
                    }
                }

                break;

            case ReaderState.NameLength:
                if (value > MaxNameLength)
                {
                    _reader = ReaderState.Idle;
                    return Restart();
                }

                _nameLength = value;
                AddToChecksum(value);
                ChangeReader(value == 0 ? ReaderState.ProgramHeader : ReaderState.Name);
                break;

            case ReaderState.Name:
                _name[_byteIndex++] = value;
                AddToChecksum(value);
                if (_byteIndex == _nameLength)
                {
                    ChangeReader(ReaderState.ProgramHeader);
                }

                break;

            case ReaderState.ProgramHeader:
                if (Collect(value, _programHeader, addToChecksum: true))
                {
                    ChangeReader(ReaderState.SectorEnd);
                    _dataLength = 0;
                }

                break;

            case ReaderState.SectorEnd:
                if (Collect(value, _sectorEnd, addToChecksum: false))
                {
                    AddToChecksum(_sectorEnd[0]);
                    bool isChecksumRight = (_sectorEnd[1] | _sectorEnd[2] << 8) == _checksum;
                    if (_blockHeader[2] == HeaderBlock)
                    {
                        if (isChecksumRight)
                        {
                            _dataLength = _programHeader[2] | _programHeader[3] << 8;
                        }

                        _isHeaderValid = isChecksumRight;
                        _reader = ReaderState.Idle;
                        _state = DecoderState.Idle;
                        _sectorEndPeriods = 0;
                    }
                    else
                    {
                        _hasChecksumError |= !isChecksumRight;
                        if (_dataIndex >= _dataLength || _sectorEnd[0] == EndOfFile)
                        {
                            _reader = ReaderState.Idle;
                            _state = DecoderState.Idle;
                            _sectorEndPeriods = 0;
                            if (_isHeaderValid)
                            {
                                _isHeaderValid = false;
                                return true; // with the length of the header, as TVCTape keeps it
                            }
                        }
                        else
                        {
                            ChangeReader(ReaderState.SectorHeader);
                            _checksum = 0;
                        }
                    }
                }

                break;

            case ReaderState.Data:
                _data[_dataIndex++] = value;
                AddToChecksum(value);
                if (++_byteIndex >= _sectorLength || _dataIndex >= _dataLength)
                {
                    ChangeReader(ReaderState.SectorEnd);
                }

                break;
        }

        return false;
    }

    private bool IsBlockHeaderValid() =>
        _blockHeader[0] == 0 && _blockHeader[1] == BlockMark && _blockHeader[3] == Unbuffered &&
        (_blockHeader[2] == DataBlock || _blockHeader[2] == HeaderBlock && _blockHeader[5] == 1);

    private void ChangeReader(ReaderState state)
    {
        _byteIndex = 0;
        _reader = state;
    }

    private bool Collect(byte value, byte[] target, bool addToChecksum)
    {
        if (_byteIndex < target.Length)
        {
            target[_byteIndex++] = value;
            if (addToChecksum)
            {
                AddToChecksum(value);
            }

            return _byteIndex == target.Length;
        }

        return true;
    }

    private void AddToChecksum(ReadOnlySpan<byte> values)
    {
        foreach (byte value in values)
        {
            AddToChecksum(value);
        }
    }

    // The ROM's: a bit at a time, from bit 0
    private void AddToChecksum(byte value)
    {
        int checksum = _checksum;
        for (int bit = 0; bit < 8; bit++)
        {
            bool carry = (((value >> bit) & 1) << 7 ^ (checksum >> 8) & 0x80) != 0;
            checksum = (carry ? (checksum ^ 0x0810) << 1 | 1 : checksum << 1) & 0xffff;
        }

        _checksum = (ushort)checksum;
    }
}
