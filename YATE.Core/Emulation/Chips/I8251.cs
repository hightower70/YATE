using System.IO;
using System.Collections.Generic;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Chips;

/// <summary>
/// Minimal Intel 8251 UART model used by the HBS serial card.
/// The model keeps the writable mode/command split and a real status byte,
/// but intentionally omits synchronous mode and event-driven timing.
/// </summary>
public sealed class I8251 : IPortableTvcState
{
  private const int MaxReceiveQueueSize = 8192;

  private const byte StatusTxReady = 0x01;
  private const byte StatusRxReady = 0x02;
  private const byte StatusTxEmpty = 0x04;
  private const byte StatusParityError = 0x08;
  private const byte StatusOverrunError = 0x10;
  private const byte StatusFramingError = 0x20;
  private const byte StatusSyncDetect = 0x40;
  private const byte StatusDsr = 0x80;

  private TextReader _input = TextReader.Null;
  private TextWriter _output = TextWriter.Null;
  private int _nextChar = -1;
  private int _syncBytesRemaining;
  private readonly Queue<byte> _receiveQueue = new();

  public byte InterruptFlags { get; private set; }
  public bool IsModeWritePending { get; private set; }
  public byte Control { get; private set; }
  public byte Command { get; private set; }
  public byte Flow { get; private set; }
  public bool RequestToSend { get; private set; }
  public bool DataTerminalReady { get; private set; }
  public bool ReceiveEnabled { get; private set; }
  public bool TransmitEnabled { get; private set; }
  public bool BreakEnabled { get; private set; }
  public int BaudRateFactor => DecodeBaudRateFactor(Control);
  public bool HasBufferedInput => _nextChar >= 0;
  public byte BufferedInput => (byte)(_nextChar < 0 ? 0xff : _nextChar);
  public int PendingReceivedByteCount => _receiveQueue.Count + (_nextChar >= 0 ? 1 : 0);

  public void Reset(TextReader? input = null, TextWriter? output = null)
  {
    InterruptFlags = (byte)(StatusTxReady | StatusTxEmpty | StatusDsr);
    IsModeWritePending = true;
    Flow = 0x00;
    Control = 0x00;
    Command = 0x00;
    RequestToSend = false;
    DataTerminalReady = false;
    ReceiveEnabled = false;
    TransmitEnabled = false;
    BreakEnabled = false;
    _syncBytesRemaining = 0;
    _nextChar = -1;
    _receiveQueue.Clear();

    _input = input ?? TextReader.Null;
    _output = output ?? TextWriter.Null;
  }

  /// <summary>The received bytes that wait are part of the state; the streams are not.</summary>
  public void SyncState(StateArchive archive)
  {
    InterruptFlags = archive.Sync(InterruptFlags);
    IsModeWritePending = archive.Sync(IsModeWritePending);
    Control = archive.Sync(Control);
    Command = archive.Sync(Command);
    Flow = archive.Sync(Flow);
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
  }

  public void EnqueueReceivedByte(byte value)
  {
    while (_receiveQueue.Count >= MaxReceiveQueueSize)
    {
      _receiveQueue.Dequeue();
    }

    _receiveQueue.Enqueue(value);
    SyncReceiveReadyState();
  }

  public byte PortRead(ushort address)
  {
    switch (address & 0x01)
    {
      case 0: // Data
        if (ReceiveEnabled)
        {
          if (!HasBufferedInput)
          {
            SyncReceiveReadyState();
          }

          if (!HasBufferedInput && TryReadInputByte())
          {
            // Loaded directly from the backing text stream.
          }

          int value = _nextChar;
          _nextChar = -1;
          SyncReceiveReadyState();
          return (byte)(value < 0 ? 0xff : value);
        }

        return 0xff;

      case 1: // Status
        return TransmitEnabled ? InterruptFlags : (byte)(InterruptFlags & ~(StatusTxReady | StatusTxEmpty));

      default:
        return 0xff;
    }
  }

  public void PortWrite(ushort address, byte value)
  {
    switch (address & 0x01)
    {
      case 0: // Data
        {
          if (TransmitEnabled)
          {
            _output.Write((char)value);
            _output.Flush();
          }
          break;
        }

      case 1: // Command or mode
        if (IsModeWritePending)
        {
          Control = value;
          _syncBytesRemaining = 0;

          // Keep sync mode support minimal: only consume the required
          // sync character writes so startup init sequences are parsed correctly.
          if ((Control & 0x03) == 0)
          {
            _syncBytesRemaining = (Control & 0x80) != 0 ? 1 : 2;
          }

          // The common-src model supports sync modes, but the HBS path only
          // needs the async command sequence, so we treat the first write as armed.
          ReceiveEnabled = false;
          TransmitEnabled = false;
          BreakEnabled = false;
          RequestToSend = false;
          DataTerminalReady = false;
          Flow = 0x00;
          IsModeWritePending = false;
        }
        else
        {
          if (_syncBytesRemaining > 0)
          {
            _syncBytesRemaining--;
            return;
          }

          Command = value;

          bool internalReset = (value & 0x40) != 0;

          RequestToSend = (value & 0x20) != 0;
          BreakEnabled = (value & 0x08) != 0;
          ReceiveEnabled = (value & 0x04) != 0;
          DataTerminalReady = (value & 0x02) != 0;
          TransmitEnabled = (value & 0x01) != 0;
          Flow = RequestToSend ? (byte)0x02 : (byte)0x00;

          if (internalReset)
          {
            // Keep this close to common-src style: internal reset returns
            // to mode-write state and clears command-side enables.
            IsModeWritePending = true;
            Command = 0x00;
            ReceiveEnabled = false;
            TransmitEnabled = false;
            BreakEnabled = false;
            _syncBytesRemaining = 0;
            RequestToSend = false;
            DataTerminalReady = false;
            Flow = 0x00;
            InterruptFlags = (byte)((InterruptFlags & StatusDsr) | StatusTxReady | StatusTxEmpty);
            SyncReceiveReadyState();
            return;
          }

          SyncReceiveReadyState();
        }
        break;
    }
  }

  private bool TryReadInputByte()
  {
    if (_input == TextReader.Null)
    {
      return false;
    }

    int value = _input.Read();
    if (value < 0)
    {
      return false;
    }

    _nextChar = value;
    InterruptFlags |= StatusRxReady;
    return true;
  }

  private void SyncReceiveReadyState()
  {
    if (!ReceiveEnabled)
    {
      InterruptFlags = (byte)(InterruptFlags & ~StatusRxReady);
      return;
    }

    if (_nextChar < 0 && _receiveQueue.Count > 0)
    {
      _nextChar = _receiveQueue.Dequeue();
    }

    if (_nextChar >= 0)
    {
      InterruptFlags |= StatusRxReady;
    }
    else
    {
      InterruptFlags = (byte)(InterruptFlags & ~StatusRxReady);
    }
  }

  public static int DecodeBaudRateFactor(byte modeRegister)
  {
    return modeRegister & 0x03 switch
    {
      0x01 => 1,
      0x02 => 16,
      0x03 => 64,
      _ => 0 // sync mode
    };
  }
}
