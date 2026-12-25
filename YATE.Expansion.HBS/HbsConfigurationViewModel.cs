using System.ComponentModel;
using System.Runtime.CompilerServices;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Serial;

namespace YATE.Expansion.HBS;

public sealed class HbsConfigurationViewModel : INotifyPropertyChanged
{
    private const int MinSensitivityDivisor = 1;
    private const int MaxSensitivityDivisor = 32;

    private HbsOperationMode _mode = HbsOperationMode.SerialPort;
    private HbsMouseProtocol _mouseProtocol = HbsMouseProtocol.Microsoft;
    private string _serialPortName = string.Empty;
    private int _mouseSensitivityDivisorX = 4;
    private int _mouseSensitivityDivisorY = 4;
    private ExpansionSerialPortInfo? _selectedSerialPort;
    private readonly List<ExpansionSerialPortInfo> _serialPorts = [];
    private HbsLineChoice _selectedLine;
    private int _tcpPort = SerialLine.DefaultPort;
    private bool _rtsFlow = true;

    public HbsConfigurationViewModel()
    {
        _selectedLine = Lines[0];
    }

    public IReadOnlyList<ExpansionSerialPortInfo> SerialPorts => _serialPorts;

    public IReadOnlyList<HbsOperationMode> Modes { get; } = Enum.GetValues<HbsOperationMode>();
    public IReadOnlyList<HbsMouseProtocol> MouseProtocols { get; } = Enum.GetValues<HbsMouseProtocol>();

    public HbsOperationMode Mode
    {
        get => _mode;
        set
        {
            if (_mode != value)
            {
                _mode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSerialPortMode));
                OnPropertyChanged(nameof(IsMousePortMode));
                OnPropertyChanged(nameof(IsTcpLine));
                OnPropertyChanged(nameof(IsListenLine));
                OnPropertyChanged(nameof(IsConnectLine));
                OnPropertyChanged(nameof(IsSerialPortLine));
            }
        }
    }

    public HbsMouseProtocol MouseProtocol
    {
        get => _mouseProtocol;
        set
        {
            if (_mouseProtocol != value)
            {
                _mouseProtocol = value;
                OnPropertyChanged();
            }
        }
    }

    public string SerialPortName
    {
        get => _serialPortName;
        set
        {
            if (_serialPortName != value)
            {
                _serialPortName = value;
                OnPropertyChanged();
            }
        }
    }

    public int MouseSensitivityDivisorX
    {
        get => _mouseSensitivityDivisorX;
        set
        {
            int clamped = Math.Clamp(value, MinSensitivityDivisor, MaxSensitivityDivisor);
            if (_mouseSensitivityDivisorX != clamped)
            {
                _mouseSensitivityDivisorX = clamped;
                HbsRuntimeMouseSettings.Update(_mouseSensitivityDivisorX, _mouseSensitivityDivisorY);
                OnPropertyChanged();
            }
        }
    }

    public int MouseSensitivityDivisorY
    {
        get => _mouseSensitivityDivisorY;
        set
        {
            int clamped = Math.Clamp(value, MinSensitivityDivisor, MaxSensitivityDivisor);
            if (_mouseSensitivityDivisorY != clamped)
            {
                _mouseSensitivityDivisorY = clamped;
                HbsRuntimeMouseSettings.Update(_mouseSensitivityDivisorX, _mouseSensitivityDivisorY);
                OnPropertyChanged();
            }
        }
    }

    public ExpansionSerialPortInfo? SelectedSerialPort
    {
        get => _selectedSerialPort;
        set
        {
            if (!EqualityComparer<ExpansionSerialPortInfo?>.Default.Equals(_selectedSerialPort, value))
            {
                _selectedSerialPort = value;
                if (value is not null)
                {
                    SerialPortName = value.PortName;
                }

                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<HbsLineChoice> Lines { get; } =
    [
        new(SerialPeerKind.Unplugged, "Nothing (unplugged)"),
        new(SerialPeerKind.Host, "YATE: send files and text, capture what the TVC sends"),
        new(SerialPeerKind.Listen, "TCP: wait for a client"),
        new(SerialPeerKind.Connect, "TCP: connect to server"),
        new(SerialPeerKind.SerialPort, "A serial port of this computer")
    ];

    public HbsLineChoice SelectedLine
    {
        get => _selectedLine;
        set
        {
            if (value is not null && _selectedLine != value)
            {
                _selectedLine = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsTcpLine));
                OnPropertyChanged(nameof(IsListenLine));
                OnPropertyChanged(nameof(IsConnectLine));
                OnPropertyChanged(nameof(IsSerialPortLine));
            }
        }
    }

    public int TcpPort
    {
        get => _tcpPort;
        set
        {
            int clamped = Math.Clamp(value, 1, 65535);
            if (_tcpPort != clamped)
            {
                _tcpPort = clamped;
                OnPropertyChanged();
            }
        }
    }

    public bool RtsFlow
    {
        get => _rtsFlow;
        set
        {
            if (_rtsFlow != value)
            {
                _rtsFlow = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsTcpLine => IsSerialPortMode && SelectedLine.Kind is SerialPeerKind.Listen or SerialPeerKind.Connect;
    public bool IsListenLine => IsSerialPortMode && SelectedLine.Kind == SerialPeerKind.Listen;
    public bool IsConnectLine => IsSerialPortMode && SelectedLine.Kind == SerialPeerKind.Connect;

    /// <summary>The computer to connect to.</summary>
    public string? Host { get; set; } = SerialLine.ThisComputer;

    /// <summary>Other computers can connect when YATE waits for a client.</summary>
    public bool AllowsNetwork { get; set; }

    public string Addresses { get; } = SerialLine.GetAddresses() is { Count: > 0 } addresses
        ? "This computer's address: " + string.Join(", ", addresses)
        : "This computer is not on a network now.";

    public bool IsSerialPortLine => IsSerialPortMode && SelectedLine.Kind == SerialPeerKind.SerialPort;
    public bool IsSerialPortMode => Mode == HbsOperationMode.SerialPort;
    public bool IsMousePortMode => Mode == HbsOperationMode.MousePort;

    public static HbsConfigurationViewModel FromSettings(
        IDictionary<string, string> settings,
        IReadOnlyList<ExpansionSerialPortInfo> serialPorts)
    {
        var viewModel = new HbsConfigurationViewModel();
        viewModel._serialPorts.Clear();
        viewModel._serialPorts.AddRange(serialPorts);

        if (settings.TryGetValue(HbsExpansion.ModeSettingName, out string? modeValue) && Enum.TryParse(modeValue, ignoreCase: true, out HbsOperationMode mode))
        {
            viewModel.Mode = mode;
        }

        if (settings.TryGetValue(HbsExpansion.MouseProtocolSettingName, out string? mouseProtocolValue) && Enum.TryParse(mouseProtocolValue, ignoreCase: true, out HbsMouseProtocol mouseProtocol))
        {
            viewModel.MouseProtocol = mouseProtocol;
        }

        if (settings.TryGetValue(HbsExpansion.SerialPortNameSettingName, out string? serialPortName))
        {
            viewModel.SerialPortName = serialPortName;
            if (!string.IsNullOrWhiteSpace(serialPortName) && viewModel._serialPorts.All(port => !string.Equals(port.PortName, serialPortName, StringComparison.OrdinalIgnoreCase)))
            {
                viewModel._serialPorts.Insert(0, new ExpansionSerialPortInfo(serialPortName, serialPortName));
            }

            viewModel.SelectedSerialPort = viewModel._serialPorts.FirstOrDefault(port => string.Equals(port.PortName, serialPortName, StringComparison.OrdinalIgnoreCase));
        }

        int defaultSensitivity = 4;
        if (settings.TryGetValue(HbsExpansion.MouseSensitivityDivisorSettingName, out string? legacySensitivityValue) && int.TryParse(legacySensitivityValue, out int parsedLegacySensitivity))
        {
            defaultSensitivity = parsedLegacySensitivity;
        }

        viewModel.MouseSensitivityDivisorX = defaultSensitivity;
        viewModel.MouseSensitivityDivisorY = defaultSensitivity;

        if (settings.TryGetValue(HbsExpansion.MouseSensitivityDivisorXSettingName, out string? sensitivityXValue) && int.TryParse(sensitivityXValue, out int parsedSensitivityX))
        {
            viewModel.MouseSensitivityDivisorX = parsedSensitivityX;
        }

        if (settings.TryGetValue(HbsExpansion.MouseSensitivityDivisorYSettingName, out string? sensitivityYValue) && int.TryParse(sensitivityYValue, out int parsedSensitivityY))
        {
            viewModel.MouseSensitivityDivisorY = parsedSensitivityY;
        }

        HbsRuntimeMouseSettings.Update(viewModel.MouseSensitivityDivisorX, viewModel.MouseSensitivityDivisorY);

        if (settings.TryGetValue(HbsExpansion.LineSettingName, out string? lineValue) && Enum.TryParse(lineValue, ignoreCase: true, out SerialPeerKind peer))
        {
            viewModel.SelectedLine = viewModel.Lines.First(line => line.Kind == peer);
        }

        if (settings.TryGetValue(HbsExpansion.TcpPortSettingName, out string? portValue) && int.TryParse(portValue, out int port))
        {
            viewModel.TcpPort = port;
        }

        if (settings.TryGetValue(HbsExpansion.RtsFlowSettingName, out string? flowValue) && bool.TryParse(flowValue, out bool flow))
        {
            viewModel.RtsFlow = flow;
        }

        if (settings.TryGetValue(HbsExpansion.HostSettingName, out string? host) && !string.IsNullOrWhiteSpace(host))
        {
            viewModel.Host = host;
        }

        if (settings.TryGetValue(HbsExpansion.AllowsNetworkSettingName, out string? networkValue) && bool.TryParse(networkValue, out bool allowsNetwork))
        {
            viewModel.AllowsNetwork = allowsNetwork;
        }

        return viewModel;
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[HbsExpansion.ModeSettingName] = Mode.ToString();
        settings[HbsExpansion.MouseProtocolSettingName] = MouseProtocol.ToString();
        settings[HbsExpansion.SerialPortNameSettingName] = SerialPortName ?? string.Empty;
        settings[HbsExpansion.MouseSensitivityDivisorXSettingName] = MouseSensitivityDivisorX.ToString();
        settings[HbsExpansion.MouseSensitivityDivisorYSettingName] = MouseSensitivityDivisorY.ToString();
        settings[HbsExpansion.MouseSensitivityDivisorSettingName] = MouseSensitivityDivisorX.ToString();
        settings[HbsExpansion.LineSettingName] = SelectedLine.Kind.ToString();
        settings[HbsExpansion.TcpPortSettingName] = TcpPort.ToString();
        settings[HbsExpansion.RtsFlowSettingName] = RtsFlow.ToString();
        settings[HbsExpansion.HostSettingName] = string.IsNullOrWhiteSpace(Host) ? SerialLine.ThisComputer : Host.Trim();
        settings[HbsExpansion.AllowsNetworkSettingName] = AllowsNetwork.ToString();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
/// <summary>A choice of what the cable goes to.</summary>
public sealed record HbsLineChoice(SerialPeerKind Kind, string Name);
