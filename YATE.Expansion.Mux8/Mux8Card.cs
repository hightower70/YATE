using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Serial;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.Mux8;

internal sealed class Mux8Card : IPortableTvcCard, IPortableTvcState, II8251Line
{
    private const int LineCount = Mux8Expansion.LineCount;
    private const byte SerialCardId = 0x00; // to the TVC it is a serial card
    private const byte StatusTxEmpty = 0x04;
    private const int MaxLineBytes = 256; // taken from the host ahead of the UART
    private const byte AnswerReady = 0x01;
    private const byte AnswerWaits = 0x02;

    private readonly I8251 _uart = new();
    private readonly Queue<byte>[] _received = [.. Enumerable.Range(0, LineCount).Select(_ => new Queue<byte>())];
    private readonly Func<byte[]> _pollLine;
    private byte _receiveLine;
    private byte _disabledLines;
    private byte _disabledWhileSending; // lines that were off for some of the character that is being sent
    private byte _readyLines;
    private byte _waitingLines = 0xff; // those whose other end sends only when it may
    private byte _polledLine;
    private ulong _lastClockEdges;

    public Mux8Card()
    {
        _pollLine = PollLine;
        _uart.Reset();
    }

    public SerialLine?[] Lines { get; } = new SerialLine?[LineCount];
    public PortableTvcHostInput? HostInput { get; set; }
    public PortableTvcSound? Sound { get; set; }
    public Func<ulong>? Now { get; set; }

    public I8251 Uart => _uart;
    public int ReceiveLine => _receiveLine;
    public byte DisabledLines => _disabledLines;
    public byte ReadyLines => _readyLines;
    public double BaudRate => _uart.BaudRateFactor > 0 && Sound is { } sound ? sound.CurrentBaudRate / _uart.BaudRateFactor : 0;

    /// <summary>DSR: none of the lines that get what is sent holds it up.</summary>
    public bool IsDataSetReady => (byte)(~_disabledLines & ~_readyLines) == 0;

    // CTS is not on the manual's drawing: the 8251A sends whether anyone listens or not, and programs look at DSR.
    bool II8251Line.IsConnected => true;
    bool II8251Line.WaitsForRequestToSend => (_waitingLines & (1 << _receiveLine)) != 0;
    bool II8251Line.TryTake(out byte value) => _received[_receiveLine].TryDequeue(out value);

    void II8251Line.Send(byte value)
    {
        int disabled = _disabledLines | _disabledWhileSending;
        _disabledWhileSending = _disabledLines;
        if (HostInput?.IsReplaying == true)
        {
            return;
        }

        for (int i = 0; i < LineCount; i++)
        {
            if ((disabled & (1 << i)) == 0)
            {
                Lines[i]?.Send(value);
            }
        }
    }

    public byte MemoryRead(ushort pageAddress) => 0xff;

    public void MemoryWrite(ushort pageAddress, byte data)
    {
    }

    public void PortRead(ushort address, ref byte data)
    {
        if ((address & 0x0c) == 0) // the registers of the multiplexer cannot be read
        {
            CatchUp();
            data = _uart.PortRead((ushort)(address & 0x01), IsDataSetReady);
        }
    }

    public void PortWrite(ushort address, byte data)
    {
        CatchUp();
        switch (address & 0x0c)
        {
            case 0x00:
                _uart.PortWrite((ushort)(address & 0x01), data, this);
                break;

            case 0x04:
                SelectReceiveLine((byte)(data & 0x07));
                break;

            case 0x08:
                bool isIdle = (_uart.InterruptFlags & StatusTxEmpty) != 0;
                _disabledLines = data;
                _disabledWhileSending = isIdle ? data : (byte)(_disabledWhileSending | data);
                break;
        }
    }

    /// <summary>Asks one line after the other, each about 2000 times in a second.</summary>
    public void PeriodicCallback(ulong cpuTStates)
    {
        byte[] answer = HostInput?.Read(_pollLine) ?? PollLine();
        int line = _polledLine;
        _polledLine = (byte)((_polledLine + 1) % LineCount);
        if (answer.Length > 0)
        {
            byte bit = (byte)(1 << line);
            _readyLines = (byte)((answer[0] & AnswerReady) != 0 ? _readyLines | bit : _readyLines & ~bit);
            _waitingLines = (byte)((answer[0] & AnswerWaits) != 0 ? _waitingLines | bit : _waitingLines & ~bit);

            // Without flow control the other end sends to a card that does not listen.
            if (line == _receiveLine || (_waitingLines & bit) != 0)
            {
                foreach (byte value in answer.AsSpan(1))
                {
                    _received[line].Enqueue(value);
                }
            }
        }

        CatchUp();
    }

    /// <summary>The lines all go on after power on, and line 0 is received.</summary>
    public void Reset()
    {
        _uart.Reset();
        _receiveLine = 0;
        _disabledLines = 0;
        _disabledWhileSending = 0;
    }

    public byte GetId() => SerialCardId;

    public void SyncState(StateArchive archive)
    {
        _uart.SyncState(archive);
        archive.Sync(ref _receiveLine);
        _receiveLine &= 0x07;
        archive.Sync(ref _disabledLines);
        archive.Sync(ref _disabledWhileSending);
        archive.Sync(ref _readyLines);
        archive.Sync(ref _waitingLines);
        archive.Sync(ref _polledLine);
        _polledLine &= 0x07;
        foreach (Queue<byte> received in _received)
        {
            byte[] bytes = archive.Sync(received.ToArray(), MaxLineBytes);
            if (archive.IsLoading)
            {
                received.Clear();
                foreach (byte value in bytes)
                {
                    received.Enqueue(value);
                }
            }
        }

        if (archive.IsLoading)
        {
            _lastClockEdges = Sound?.TxRxClockEdges ?? 0; // the count itself is not kept
        }
    }

    private void SelectReceiveLine(byte line)
    {
        if (line != _receiveLine && (_waitingLines & (1 << _receiveLine)) == 0)
        {
            _received[_receiveLine].Clear(); // they would have come while the card listens to another line
        }

        _receiveLine = line;
    }

    /// <summary>
    /// What changed at a line of the host since the last look: empty if nothing, else the flags and the bytes that came.
    /// It also tells the line what the TVC wants from it.
    /// </summary>
    private byte[] PollLine()
    {
        int index = _polledLine;
        if (Lines[index] is not { } line)
        {
            return (_readyLines & (1 << index)) != 0 ? [AnswerWaits] : [];
        }

        line.FollowUsart(_uart, BaudRate, isReceived: index == _receiveLine);
        bool isReady = line.IsReady;
        bool waits = line.WaitsForRequestToSend;
        byte[] bytes = line.IsConnected ? line.Take(MaxLineBytes - _received[index].Count) : [];
        if (bytes.Length == 0 && isReady == ((_readyLines & (1 << index)) != 0) && waits == ((_waitingLines & (1 << index)) != 0))
        {
            return [];
        }

        return [(byte)((isReady ? AnswerReady : 0) | (waits ? AnswerWaits : 0)), .. bytes];
    }

    /// <summary>Runs the UART up to now on the bus clock.</summary>
    private void CatchUp()
    {
        if (Sound is null || Now is null)
        {
            return;
        }

        Sound.AdvanceTo(Now());
        ulong edges = Sound.TxRxClockEdges;
        long clocks = (long)(edges - _lastClockEdges);
        _lastClockEdges = edges;
        _uart.Advance(clocks, this);
    }
}
