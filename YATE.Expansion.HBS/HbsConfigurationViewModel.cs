using System.ComponentModel;
using System.Runtime.CompilerServices;
using YATE.AvaloniaExpansion;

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
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}