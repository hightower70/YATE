using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.HBS;

public sealed class HbsStatusPaneViewModel : INotifyPropertyChanged
{
    private string _mode = "SerialPort";
    private string _mouseProtocol = "Microsoft";
    private string _serialPortName = string.Empty;
    private string _slotIndex = "0";
    private string _statusText = "-";
    private string _uartBaudRate = "0";
    private string _uartControl = "00";
    private string _uartCommand = "00";
    private string _uartFlow = "00";
    private string _uartInterruptFlags = "00";
    private string _uartBaudRateFactor = "0";
    private string _uartModePending = "0";
    private string _uartRequestToSend = "0";
    private string _uartDataTerminalReady = "0";
    private string _uartReceiveEnabled = "0";
    private string _uartTransmitEnabled = "0";
    private string _uartBreakEnabled = "0";
    private string _uartBufferedState = "0";
    private string _uartBufferedData = "FF";
    private string _uartPendingInputCount = "0";
    private string _uartLastInjectedReceiveByte = "FF";
    private string _mouseIdentificationByteCount = "0";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Mode { get => _mode; private set => SetProperty(ref _mode, value); }
    public string MouseProtocol { get => _mouseProtocol; private set => SetProperty(ref _mouseProtocol, value); }
    public string SerialPortName { get => _serialPortName; private set => SetProperty(ref _serialPortName, value); }
    public string SlotIndex { get => _slotIndex; private set => SetProperty(ref _slotIndex, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string UartBaudRate { get => _uartBaudRate; private set => SetProperty(ref _uartBaudRate, value); }
    public string UartControl { get => _uartControl; private set => SetProperty(ref _uartControl, value); }
    public string UartCommand { get => _uartCommand; private set => SetProperty(ref _uartCommand, value); }
    public string UartFlow { get => _uartFlow; private set => SetProperty(ref _uartFlow, value); }
    public string UartInterruptFlags { get => _uartInterruptFlags; private set => SetProperty(ref _uartInterruptFlags, value); }
    public string UartBaudRateFactor { get => _uartBaudRateFactor; private set => SetProperty(ref _uartBaudRateFactor, value); }
    public string UartModePending { get => _uartModePending; private set => SetProperty(ref _uartModePending, value); }
    public string UartRequestToSend { get => _uartRequestToSend; private set => SetProperty(ref _uartRequestToSend, value); }
    public string UartDataTerminalReady { get => _uartDataTerminalReady; private set => SetProperty(ref _uartDataTerminalReady, value); }
    public string UartReceiveEnabled { get => _uartReceiveEnabled; private set => SetProperty(ref _uartReceiveEnabled, value); }
    public string UartTransmitEnabled { get => _uartTransmitEnabled; private set => SetProperty(ref _uartTransmitEnabled, value); }
    public string UartBreakEnabled { get => _uartBreakEnabled; private set => SetProperty(ref _uartBreakEnabled, value); }
    public string UartBufferedState { get => _uartBufferedState; private set => SetProperty(ref _uartBufferedState, value); }
    public string UartBufferedData { get => _uartBufferedData; private set => SetProperty(ref _uartBufferedData, value); }
    public string UartPendingInputCount { get => _uartPendingInputCount; private set => SetProperty(ref _uartPendingInputCount, value); }
    public string UartLastInjectedReceiveByte { get => _uartLastInjectedReceiveByte; private set => SetProperty(ref _uartLastInjectedReceiveByte, value); }
    public string MouseIdentificationByteCount { get => _mouseIdentificationByteCount; private set => SetProperty(ref _mouseIdentificationByteCount, value); }

    public void Refresh()
    {
        HbsStatusSnapshot? snapshot = HbsStatusStore.CreateSnapshot();
        if (snapshot is null)
        {
            Mode = "-";
            MouseProtocol = "-";
            SerialPortName = "-";
            SlotIndex = "-";
            StatusText = "Card not installed";
            UartBaudRate = "--";
            UartControl = "--";
            UartCommand = "--";
            UartFlow = "--";
            UartInterruptFlags = "--";
            UartBaudRateFactor = "-";
            UartModePending = "-";
            UartRequestToSend = "-";
            UartDataTerminalReady = "-";
            UartReceiveEnabled = "-";
            UartTransmitEnabled = "-";
            UartBreakEnabled = "-";
            UartBufferedState = "-";
            UartBufferedData = "--";
            UartPendingInputCount = "-";
            UartLastInjectedReceiveByte = "--";
            MouseIdentificationByteCount = "-";
            return;
        }

        Mode = snapshot.Mode.ToString();
        MouseProtocol = snapshot.MouseProtocol.ToString();
        SerialPortName = snapshot.Mode == HbsOperationMode.MousePort ? "mouse" : HbsSerialLineStore.Line?.IsConnected == true ? "on" : "off";
        SlotIndex = snapshot.SlotIndex.ToString();
        StatusText = snapshot.StatusText;
        UartBaudRate = Math.Round(snapshot.BaudRate).ToString("0");

        UartControl = snapshot.Uart.Control.ToString("X2");
        UartCommand = snapshot.Uart.Command.ToString("X2");
        UartFlow = snapshot.Uart.Flow.ToString("X2");
        UartInterruptFlags = snapshot.Uart.InterruptFlags.ToString("X2");
        UartBaudRateFactor = snapshot.Uart.BaudRateFactor > 0 ? snapshot.Uart.BaudRateFactor.ToString() : "sync";
        UartModePending = snapshot.Uart.IsModeWritePending ? "1" : "0";
        UartRequestToSend = snapshot.Uart.RequestToSend ? "1" : "0";
        UartDataTerminalReady = snapshot.Uart.DataTerminalReady ? "1" : "0";
        UartReceiveEnabled = snapshot.Uart.ReceiveEnabled ? "1" : "0";
        UartTransmitEnabled = snapshot.Uart.TransmitEnabled ? "1" : "0";
        UartBreakEnabled = snapshot.Uart.BreakEnabled ? "1" : "0";
        UartBufferedState = snapshot.Uart.HasBufferedInput ? "1" : "0";
        UartBufferedData = snapshot.Uart.BufferedInput.ToString("X2");
        UartPendingInputCount = snapshot.Uart.PendingInputCount.ToString();
        UartLastInjectedReceiveByte = snapshot.Uart.LastInjectedReceiveByte.ToString("X2");
        MouseIdentificationByteCount = snapshot.Uart.MouseIdentificationByteCount.ToString();
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}