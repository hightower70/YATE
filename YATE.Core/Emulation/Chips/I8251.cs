#nullable enable

using System.IO;
using System.Collections.Generic;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Chips;

/// <summary>The far end of the cable, as the USART sees it.</summary>
public interface II8251Line
{
    /// <summary>A peer is at the end of the cable: CTS and DSR are on.</summary>
    bool IsConnected { get; }

    /// <summary>The peer sends only while the TVC's RTS is on.</summary>
    bool WaitsForRequestToSend { get; }

    /// <summary>The peer's next byte, taken when its start bit begins.</summary>
    bool TryTake(out byte value);

    /// <summary>A character the USART has finished sending.</summary>
    void Send(byte value);
}

/// <summary>
/// Intel 8251A USART, from its data sheet, in its asynchronous modes. Time is counted in rising edges of TxC and RxC,
/// which are one clock on the TVC's card. A sync mode takes its sync characters, then sends and receives nothing.
/// </summary>
public sealed class I8251 : IPortableTvcState
{
  private const int MaxReceiveQueueSize = 8192;

  private const byte StatusTxReady = 0x01;
  private const byte StatusRxReady = 0x02;
  private const byte StatusTxEmpty = 0x04;
  private const byte StatusErrors = 0x38; // parity, overrun, framing
  private const byte StatusOverrunError = 0x10;
  private const byte StatusDsr = 0x80;

  private const byte CommandErrorReset = 0x10;

  private int _nextChar = -1; // the data register; -1 while it holds nothing new
  private byte _lastChar = 0xff;
  private int _syncBytesRemaining;
  private readonly Queue<byte> _receiveQueue = new(); // bytes that arrive at once, without timing (the mouse)
  private byte _errors;
  private byte _txBuffer;
  private bool _txFull;
  private byte _txShift;
  private long _txLeft = -1; // clocks until the character being sent is out; -1 while none is
  private byte _rxShift;
  private long _rxLeft = -1;

  public bool IsModeWritePending { get; private set; }
  public byte Control { get; private set; }
  public byte Command { get; private set; }
  public byte Flow => RequestToSend ? (byte)0x02 : (byte)0x00;
  public bool RequestToSend { get; private set; }
  public bool DataTerminalReady { get; private set; }
  public bool ReceiveEnabled { get; private set; }
  public bool TransmitEnabled { get; private set; }
  public bool BreakEnabled { get; private set; }
  public int BaudRateFactor => DecodeBaudRateFactor(Control);
  public bool HasBufferedInput => _nextChar >= 0;
  public byte BufferedInput => (byte)(_nextChar < 0 ? 0xff : _nextChar);
  public int PendingReceivedByteCount => _receiveQueue.Count + (_nextChar >= 0 ? 1 : 0);

  /// <summary>The status register without DSR.</summary>
  public byte InterruptFlags =>
    (byte)((_txFull ? 0 : StatusTxReady | (_txLeft < 0 ? StatusTxEmpty : 0)) | (_nextChar >= 0 ? StatusRxReady : 0) | _errors);

  /// <summary>A character is on its way out or in.</summary>
  public bool IsBusy => _txLeft >= 0 || _rxLeft >= 0 || _txFull;

  /// <summary>The reset pin: the next control write is the mode.</summary>
  public void Reset(TextReader? input = null, TextWriter? output = null)
  {
    IsModeWritePending = true;
    Control = 0x00;
    Command = 0x00;
    SetCommandLines(0x00);
    _syncBytesRemaining = 0;
    _nextChar = -1;
    _lastChar = 0xff;
    _receiveQueue.Clear();
    _errors = 0;
    ClearSides();
  }

  public void SyncState(StateArchive archive)
  {
    // The first part is the layout of format 2, which had no timing.
    byte status = archive.Sync(InterruptFlags);
    IsModeWritePending = archive.Sync(IsModeWritePending);
    Control = archive.Sync(Control);
    Command = archive.Sync(Command);
    archive.Sync(Flow);
    RequestToSend = archive.Sync(RequestToSend);
    DataTerminalReady = archive.Sync(DataTerminalReady);
    ReceiveEnabled = archive.Sync(ReceiveEnabled);
    TransmitEnabled = archive.Sync(TransmitEnabled);
    BreakEnabled = archive.Sync(BreakEnabled);
    archive.Sync(ref _nextChar);
    archive.Sync(ref _syncBytesRemaining);
    byte[] received = archive.Sync(_receiveQueue.ToArray(), MaxReceiveQueueSize);
    if (archive.IsLoading)
    {
      _receiveQueue.Clear();
      foreach (byte value in received)
      {
        _receiveQueue.Enqueue(value);
      }
    }

    if (archive.Format < 3)
    {
      ClearSides();
      _errors = (byte)(status & StatusErrors);
      return;
    }

    archive.Sync(ref _lastChar);
    archive.Sync(ref _errors);
    archive.Sync(ref _txBuffer);
    archive.Sync(ref _txFull);
    archive.Sync(ref _txShift);
    archive.Sync(ref _txLeft);
    archive.Sync(ref _rxShift);
    archive.Sync(ref _rxLeft);
  }

  /// <summary>A byte that arrives at once, without the timing of the line (the mouse).</summary>
  public void EnqueueReceivedByte(byte value)
  {
    while (_receiveQueue.Count >= MaxReceiveQueueSize)
    {
      _receiveQueue.Dequeue();
    }

    _receiveQueue.Enqueue(value);
    TakeQueuedByte();
  }

  /// <summary>Runs both sides by this many clocks. A null line is an unplugged cable.</summary>
  public void Advance(long clocks, II8251Line? line)
  {
    StartSending(line);
    StartReceiving(line);
    while (clocks > 0)
    {
      long step = clocks;
      if (_txLeft >= 0)
      {
        step = Math.Min(step, _txLeft);
      }

      if (_rxLeft >= 0)
      {
        step = Math.Min(step, _rxLeft);
      }

      if (_txLeft < 0 && _rxLeft < 0)
      {
        return;
      }

      clocks -= step;
      if (_txLeft >= 0 && (_txLeft -= step) == 0)
      {
        _txLeft = -1;
        line?.Send(_txShift);
        StartSending(line);
      }

      if (_rxLeft >= 0 && (_rxLeft -= step) == 0)
      {
        _rxLeft = -1;
        if (_nextChar >= 0)
        {
          _errors |= StatusOverrunError;
        }

        _nextChar = _rxShift;
        StartReceiving(line);
      }
    }
  }

  /// <summary>Clocks a character takes, sent with all its stop bits or received with one; 0 in a sync mode.</summary>
  public long CharacterClocks(bool receive)
  {
    int factor = BaudRateFactor;
    if (factor == 0)
    {
      return 0;
    }

    int bits = 1 + 5 + ((Control >> 2) & 3) + ((Control & 0x10) != 0 ? 1 : 0);
    int stopHalves = receive ? 2 : ((Control >> 6) & 3) switch { 2 => 3, 3 => 4, _ => 2 };
    return (factor * (2L * bits + stopHalves) + 1) / 2;
  }

  /// <summary>Reads a register. DSR is the line's.</summary>
  public byte PortRead(ushort address, bool dataSetReady = true)
  {
    if ((address & 0x01) != 0)
    {
      return (byte)(InterruptFlags | (dataSetReady ? StatusDsr : 0));
    }

    if (_nextChar >= 0)
    {
      _lastChar = (byte)_nextChar;
      _nextChar = -1;
      TakeQueuedByte();
    }

    return _lastChar;
  }

  public void PortWrite(ushort address, byte value, II8251Line? line = null)
  {
    if ((address & 0x01) == 0)
    {
      _txBuffer = value;
      _txFull = true;
      StartSending(line);
      return;
    }

    if (IsModeWritePending)
    {
      Control = value;
      // A sync mode takes one or two sync characters before the commands.
      _syncBytesRemaining = (Control & 0x03) == 0 ? ((Control & 0x80) != 0 ? 1 : 2) : 0;
      IsModeWritePending = false;
      SetCommandLines(0x00);
      ClearSides();
      return;
    }

    if (_syncBytesRemaining > 0)
    {
      _syncBytesRemaining--;
      return;
    }

    if ((value & 0x40) != 0)
    {
      // Internal reset: back to the mode.
      IsModeWritePending = true;
      Command = 0x00;
      SetCommandLines(0x00);
      _syncBytesRemaining = 0;
      ClearSides();
      return;
    }

    Command = value;
    SetCommandLines(value);
    if ((value & CommandErrorReset) != 0)
    {
      _errors = 0;
    }

    TakeQueuedByte();
    StartSending(line);
    StartReceiving(line);
  }

  private void SetCommandLines(byte value)
  {
    RequestToSend = (value & 0x20) != 0;
    BreakEnabled = (value & 0x08) != 0;
    ReceiveEnabled = (value & 0x04) != 0;
    DataTerminalReady = (value & 0x02) != 0;
    TransmitEnabled = (value & 0x01) != 0;
  }

  private void ClearSides()
  {
    _txFull = false;
    _txLeft = -1;
    _rxLeft = -1;
  }

  private bool IsCommanded => !IsModeWritePending && _syncBytesRemaining == 0 && BaudRateFactor != 0;

  private void StartSending(II8251Line? line)
  {
    if (!_txFull || _txLeft >= 0 || !IsCommanded || !TransmitEnabled || line?.IsConnected != true)
    {
      return;
    }

    _txShift = _txBuffer;
    _txFull = false;
    _txLeft = CharacterClocks(receive: false);
  }

  private void StartReceiving(II8251Line? line)
  {
    if (_rxLeft >= 0 || !IsCommanded || !ReceiveEnabled || line?.IsConnected != true ||
        (line.WaitsForRequestToSend && !RequestToSend) || !line.TryTake(out byte value))
    {
      return;
    }

    _rxShift = (byte)(value & (0xff >> (3 - ((Control >> 2) & 3))));
    _rxLeft = CharacterClocks(receive: true);
  }

  private void TakeQueuedByte()
  {
    if (ReceiveEnabled && _nextChar < 0 && _receiveQueue.Count > 0)
    {
      _nextChar = _receiveQueue.Dequeue();
    }
  }

  public static int DecodeBaudRateFactor(byte modeRegister)
  {
    return (modeRegister & 0x03) switch
    {
      0x01 => 1,
      0x02 => 16,
      0x03 => 64,
      _ => 0 // sync mode
    };
  }
}
