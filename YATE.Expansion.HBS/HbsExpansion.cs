using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;
using System.IO;

namespace YATE.Expansion.HBS;

public sealed class HbsExpansion : IPortableTvcExpansion, IPortableTvcDisplayMouseInputReceiver, IPortableTvcDisplayMouseInputSubscriptionProvider, IPortableTvcState
{
    public const string ExpansionId = "HBS";
    public const byte SerialCardId = 0x00;
    public const string SlotIndexSettingName = "SlotIndex";
    public const string ModeSettingName = "Mode";
    public const string MouseProtocolSettingName = "MouseProtocol";
    public const string SerialPortNameSettingName = "SerialPortName";
    public const string MouseSensitivityDivisorXSettingName = "MouseSensitivityDivisorX";
    public const string MouseSensitivityDivisorYSettingName = "MouseSensitivityDivisorY";
    // Legacy single-axis key kept for backward compatibility.
    public const string MouseSensitivityDivisorSettingName = "MouseSensitivityDivisor";

    private readonly int _slotIndex;
    private readonly HbsOperationMode _mode;
    private readonly HbsMouseProtocol _mouseProtocol;
    private readonly string _serialPortName;
    private readonly HbsCard _card;

    public HbsExpansion(int slotIndex, HbsOperationMode mode, HbsMouseProtocol mouseProtocol, string serialPortName, int mouseSensitivityDivisorX, int mouseSensitivityDivisorY)
    {
        _slotIndex = Math.Clamp(slotIndex, 0, 3);
        _mode = mode;
        _mouseProtocol = mouseProtocol;
        _serialPortName = serialPortName;
        HbsRuntimeMouseSettings.Update(mouseSensitivityDivisorX, mouseSensitivityDivisorY);
        _card = new HbsCard(_mode, _mouseProtocol, _serialPortName);
    }

    public string Id => ExpansionId;
    public string DisplayName => "Serial Interface Card";
    public bool IsDisplayMouseInputSubscribed => _mode == HbsOperationMode.MousePort;

    public void Install(PortableTvcCore core)
    {
        HbsStatusStore.SetProvider(() => new HbsStatusSnapshot(
            _mode,
            _mouseProtocol,
            _serialPortName,
            _slotIndex,
            "Status screen ready",
            _card.CalculateEffectiveBaudRate(core.Sound.CurrentBaudRate),
            _card.CreateUartSnapshot()));
        _card.HostInput = core.HostInput;
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        _card.HostInput = null;
        HbsStatusStore.ClearProvider();
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        _card.SyncState(archive);
    }

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input)
    {
        _card.OnDisplayMouseInput(input);
    }
}

public enum HbsOperationMode
{
    SerialPort,
    MousePort
}

public enum HbsMouseProtocol
{
    Microsoft,
    Logitech
}

internal sealed class HbsCard : IPortableTvcCard, IPortableTvcState
{
    private const byte MouseIdentificationByte = 0x45;
    private const int MaxMouseBytes = 8192; // as many as the UART keeps

    private readonly HbsOperationMode _mode;
    private readonly HbsMouseProtocol _mouseProtocol;
    private readonly string _serialPortName;
    private readonly I8251 _uart = new();
    private readonly Queue<byte> _mouseBytes = new(); // sent by the mouse of the host, on their way to the UART
    private readonly Func<byte[]> _takeMouseBytes;
    private PortableTvcDisplayMouseButtons _lastButtons;
    private byte _lastInjectedReceiveByte = 0xff;
    private int _mouseIdentificationByteCount;
    private double _pendingScaledDx;
    private double _pendingScaledDy;

    public HbsCard(HbsOperationMode mode, HbsMouseProtocol mouseProtocol, string serialPortName)
    {
        _mode = mode;
        _mouseProtocol = mouseProtocol;
        _serialPortName = serialPortName;
        _takeMouseBytes = TakeMouseBytes;
        _uart.Reset(TextReader.Null, TextWriter.Null);
    }

    /// <summary>Set it while the card is installed: the mouse belongs to the host.</summary>
    public PortableTvcHostInput? HostInput { get; set; }

    public HbsUartRegisterSnapshot CreateUartSnapshot()
    {
        return new HbsUartRegisterSnapshot(
            _uart.Control,
            _uart.Command,
            _uart.Flow,
            _uart.InterruptFlags,
            _uart.IsModeWritePending,
            _uart.BaudRateFactor,
            _uart.RequestToSend,
            _uart.DataTerminalReady,
            _uart.ReceiveEnabled,
            _uart.TransmitEnabled,
            _uart.BreakEnabled,
            _uart.HasBufferedInput,
            _uart.BufferedInput,
            _uart.PendingReceivedByteCount,
            _lastInjectedReceiveByte,
            _mouseIdentificationByteCount);
    }

    public double CalculateEffectiveBaudRate(double sourceBaudRate)
    {
        int factor = _uart.BaudRateFactor;
        if (factor <= 0)
        {
            return 0.0;
        }

        return sourceBaudRate / factor;
    }

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input)
    {
        if (_mode != HbsOperationMode.MousePort)
        {
            return;
        }

        bool left = (input.Buttons & PortableTvcDisplayMouseButtons.Left) != 0;
        bool right = (input.Buttons & PortableTvcDisplayMouseButtons.Right) != 0;
        bool middle = (input.Buttons & PortableTvcDisplayMouseButtons.Middle) != 0;
        bool buttonChanged = input.Buttons != _lastButtons;
        _lastButtons = input.Buttons;

        int dx = 0;
        int dy = 0;

        if (input.Kind == PortableTvcDisplayMouseEventKind.Move)
        {
            int divisorX = HbsRuntimeMouseSettings.SensitivityDivisorX;
            int divisorY = HbsRuntimeMouseSettings.SensitivityDivisorY;
            _pendingScaledDx += input.DeltaX / divisorX;
            _pendingScaledDy += input.DeltaY / divisorY;

            // Preserve sub-pixel movement in the accumulator and only emit whole steps.
            dx = (int)Math.Truncate(_pendingScaledDx);
            dy = (int)Math.Truncate(_pendingScaledDy);
            _pendingScaledDx -= dx;
            _pendingScaledDy -= dy;
        }

        if (!buttonChanged && dx == 0 && dy == 0)
        {
            return;
        }

        while (dx != 0 || dy != 0)
        {
            int packetDx = Math.Clamp(dx, -128, 127);
            int packetDy = Math.Clamp(dy, -128, 127);
            EnqueueMousePacket(packetDx, packetDy, left, right, middle);
            dx -= packetDx;
            dy -= packetDy;
        }

        if (buttonChanged && input.Kind != PortableTvcDisplayMouseEventKind.Move)
        {
            EnqueueMousePacket(0, 0, left, right, middle);
        }
    }

    private void EnqueueMousePacket(int dx, int dy, bool left, bool right, bool middle)
    {
        byte[] packet = _mouseProtocol == HbsMouseProtocol.Logitech
            ? HbsMouseProtocolEncoder.EncodeLogitech(dx, dy, left, right, middle)
            : HbsMouseProtocolEncoder.EncodeMicrosoft(dx, dy, left, right);

        lock (_mouseBytes)
        {
            foreach (byte value in packet)
            {
                if (_mouseBytes.Count == MaxMouseBytes)
                {
                    _mouseBytes.Dequeue();
                }

                _mouseBytes.Enqueue(value);
            }
        }
    }

    private byte[] TakeMouseBytes()
    {
        lock (_mouseBytes)
        {
            byte[] bytes = _mouseBytes.Count > 0 ? [.. _mouseBytes] : [];
            _mouseBytes.Clear();

            return bytes;
        }
    }

    public byte MemoryRead(ushort pageAddress) => 0xff;

    public void MemoryWrite(ushort pageAddress, byte data)
    {
    }

    public void PortRead(ushort address, ref byte data)
    {
        data = _uart.PortRead((ushort)(address & 0x07));
    }

    public void PortWrite(ushort address, byte data)
    {
        ushort register = (ushort)(address & 0x07);
        bool modeWritePending = _uart.IsModeWritePending;
        bool previousRequestToSend = _uart.RequestToSend;
        bool previousDataTerminalReady = _uart.DataTerminalReady;

        _uart.PortWrite((ushort)(address & 0x07), data);

        if (register == 1 && !modeWritePending)
        {
            HandleMouseControlLines(previousRequestToSend, previousDataTerminalReady, (data & 0x40) != 0);
        }
    }

    /// <summary>Gives the UART what the mouse has sent, at a moment of the emulated time that can be repeated.</summary>
    public void PeriodicCallback(ulong cpuTStates)
    {
        if (_mode != HbsOperationMode.MousePort)
        {
            return;
        }

        foreach (byte value in HostInput?.Read(_takeMouseBytes) ?? TakeMouseBytes())
        {
            _uart.EnqueueReceivedByte(value);
            _lastInjectedReceiveByte = value;
        }
    }

    public void SyncState(StateArchive archive)
    {
        _uart.SyncState(archive);
        archive.Sync(ref _lastInjectedReceiveByte);
        archive.Sync(ref _mouseIdentificationByteCount);
    }

    public void Reset()
    {
        _lastButtons = PortableTvcDisplayMouseButtons.None;
        _lastInjectedReceiveByte = 0xff;
        _mouseIdentificationByteCount = 0;
        _pendingScaledDx = 0;
        _pendingScaledDy = 0;
        TakeMouseBytes();
        _uart.Reset(TextReader.Null, TextWriter.Null);
    }

    public byte GetId() => HbsExpansion.SerialCardId;

    private void HandleMouseControlLines(bool previousRequestToSend, bool previousDataTerminalReady, bool internalReset)
    {
        if (_mode != HbsOperationMode.MousePort)
        {
            return;
        }

        if (HostInput?.IsReplaying != true && (internalReset || (previousRequestToSend && !_uart.RequestToSend)))
        {
            _lastButtons = PortableTvcDisplayMouseButtons.None;
        }

        if (previousDataTerminalReady != _uart.DataTerminalReady)
        {
            _uart.EnqueueReceivedByte(MouseIdentificationByte);
            _lastInjectedReceiveByte = MouseIdentificationByte;
            _mouseIdentificationByteCount++;
        }
    }
}

public sealed record HbsStatusSnapshot(
    HbsOperationMode Mode,
    HbsMouseProtocol MouseProtocol,
    string SerialPortName,
    int SlotIndex,
    string StatusText,
    double BaudRate,
    HbsUartRegisterSnapshot Uart);

public sealed record HbsUartRegisterSnapshot(
    byte Control,
    byte Command,
    byte Flow,
    byte InterruptFlags,
    bool IsModeWritePending,
    int BaudRateFactor,
    bool RequestToSend,
    bool DataTerminalReady,
    bool ReceiveEnabled,
    bool TransmitEnabled,
    bool BreakEnabled,
    bool HasBufferedInput,
    byte BufferedInput,
    int PendingInputCount,
    byte LastInjectedReceiveByte,
    int MouseIdentificationByteCount);

internal static class HbsMouseProtocolEncoder
{
    public static byte[] EncodeMicrosoft(int dx, int dy, bool left, bool right)
    {
        int x = dx & 0xff;
        int y = dy & 0xff;

        byte b1 = (byte)(0x40 |
            (left ? 0x20 : 0x00) |
            (right ? 0x10 : 0x00) |
            ((y >> 4) & 0x0c) |
            ((x >> 6) & 0x03));
        byte b2 = (byte)(x & 0x3f);
        byte b3 = (byte)(y & 0x3f);

        return [b1, b2, b3];
    }

    public static byte[] EncodeLogitech(int dx, int dy, bool left, bool right, bool middle)
    {
        byte[] basePacket = EncodeMicrosoft(dx, dy, left, right);
        byte b4 = (byte)(middle ? 0x20 : 0x00);
        return [basePacket[0], basePacket[1], basePacket[2], b4];
    }
}

public static class HbsStatusStore
{
    private static readonly object SyncRoot = new();
    private static Func<HbsStatusSnapshot>? _provider;

    public static void SetProvider(Func<HbsStatusSnapshot> provider)
    {
        lock (SyncRoot)
        {
            _provider = provider;
        }
    }

    public static void ClearProvider()
    {
        lock (SyncRoot)
        {
            _provider = null;
        }
    }

    public static HbsStatusSnapshot? CreateSnapshot()
    {
        lock (SyncRoot)
        {
            try
            {
                return _provider?.Invoke();
            }
            catch
            {
                return null;
            }
        }
    }
}

internal static class HbsRuntimeMouseSettings
{
    private const int MinDivisor = 1;
    private const int MaxDivisor = 32;

    private static volatile int _sensitivityDivisorX = 4;
    private static volatile int _sensitivityDivisorY = 4;

    public static int SensitivityDivisorX => _sensitivityDivisorX;
    public static int SensitivityDivisorY => _sensitivityDivisorY;

    public static void Update(int sensitivityDivisorX, int sensitivityDivisorY)
    {
        _sensitivityDivisorX = Math.Clamp(sensitivityDivisorX, MinDivisor, MaxDivisor);
        _sensitivityDivisorY = Math.Clamp(sensitivityDivisorY, MinDivisor, MaxDivisor);
    }
}
