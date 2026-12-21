using System.Collections.Generic;
using System.ComponentModel;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class InputSetupViewModel : INotifyPropertyChanged
{
    private string _keyboardMapping = "default";
    private bool _captureCtrlEsc;
    private JoystickDeviceInfo? _joystick1Controller;
    private HostJoystickChannel _joystick1LeftChannel;
    private int _joystick1LeftThreshold = 50;
    private HostJoystickChannel _joystick1RightChannel;
    private int _joystick1RightThreshold = 50;
    private HostJoystickChannel _joystick1UpChannel;
    private int _joystick1UpThreshold = 50;
    private HostJoystickChannel _joystick1DownChannel;
    private int _joystick1DownThreshold = 50;
    private HostJoystickChannel _joystick1FireChannel;
    private int _joystick1FireThreshold = 50;
    private HostJoystickChannel _joystick1AccelerationChannel;
    private int _joystick1AccelerationThreshold = 50;

    private JoystickDeviceInfo? _joystick2Controller;
    private HostJoystickChannel _joystick2LeftChannel;
    private int _joystick2LeftThreshold = 50;
    private HostJoystickChannel _joystick2RightChannel;
    private int _joystick2RightThreshold = 50;
    private HostJoystickChannel _joystick2UpChannel;
    private int _joystick2UpThreshold = 50;
    private HostJoystickChannel _joystick2DownChannel;
    private int _joystick2DownThreshold = 50;
    private HostJoystickChannel _joystick2FireChannel;
    private int _joystick2FireThreshold = 50;
    private HostJoystickChannel _joystick2AccelerationChannel;
    private int _joystick2AccelerationThreshold = 50;

    private bool _joystick1Left;
    private bool _joystick1Right;
    private bool _joystick1Up;
    private bool _joystick1Down;
    private bool _joystick1Fire;
    private bool _joystick1Acceleration;

    private bool _joystick2Left;
    private bool _joystick2Right;
    private bool _joystick2Up;
    private bool _joystick2Down;
    private bool _joystick2Fire;
    private bool _joystick2Acceleration;

    public event PropertyChangedEventHandler? PropertyChanged;

    public List<string> KeyboardMappings { get; } = new() { "default" };
    public IReadOnlyList<HostJoystickChannel> JoystickChannels { get; } =
        Enum.GetValues<HostJoystickChannel>();

    // Available joysticks
    public List<JoystickDeviceInfo> InstalledJoysticks { get; set; } = new();

    // Joystick 1 settings
    public JoystickDeviceInfo? Joystick1Controller
    {
        get => _joystick1Controller;
        set => SetField(ref _joystick1Controller, value);
    }
    public HostJoystickChannel Joystick1LeftChannel
    {
        get => _joystick1LeftChannel;
        set => SetField(ref _joystick1LeftChannel, value);
    }
    public int Joystick1LeftThreshold
    {
        get => _joystick1LeftThreshold;
        set => SetField(ref _joystick1LeftThreshold, value);
    }
    public HostJoystickChannel Joystick1RightChannel
    {
        get => _joystick1RightChannel;
        set => SetField(ref _joystick1RightChannel, value);
    }
    public int Joystick1RightThreshold
    {
        get => _joystick1RightThreshold;
        set => SetField(ref _joystick1RightThreshold, value);
    }
    public HostJoystickChannel Joystick1UpChannel
    {
        get => _joystick1UpChannel;
        set => SetField(ref _joystick1UpChannel, value);
    }
    public int Joystick1UpThreshold
    {
        get => _joystick1UpThreshold;
        set => SetField(ref _joystick1UpThreshold, value);
    }
    public HostJoystickChannel Joystick1DownChannel
    {
        get => _joystick1DownChannel;
        set => SetField(ref _joystick1DownChannel, value);
    }
    public int Joystick1DownThreshold
    {
        get => _joystick1DownThreshold;
        set => SetField(ref _joystick1DownThreshold, value);
    }
    public HostJoystickChannel Joystick1FireChannel
    {
        get => _joystick1FireChannel;
        set => SetField(ref _joystick1FireChannel, value);
    }
    public int Joystick1FireThreshold
    {
        get => _joystick1FireThreshold;
        set => SetField(ref _joystick1FireThreshold, value);
    }
    public HostJoystickChannel Joystick1AccelerationChannel
    {
        get => _joystick1AccelerationChannel;
        set => SetField(ref _joystick1AccelerationChannel, value);
    }
    public int Joystick1AccelerationThreshold
    {
        get => _joystick1AccelerationThreshold;
        set => SetField(ref _joystick1AccelerationThreshold, value);
    }

    // Joystick 2 settings
    public JoystickDeviceInfo? Joystick2Controller
    {
        get => _joystick2Controller;
        set => SetField(ref _joystick2Controller, value);
    }
    public HostJoystickChannel Joystick2LeftChannel
    {
        get => _joystick2LeftChannel;
        set => SetField(ref _joystick2LeftChannel, value);
    }
    public int Joystick2LeftThreshold
    {
        get => _joystick2LeftThreshold;
        set => SetField(ref _joystick2LeftThreshold, value);
    }
    public HostJoystickChannel Joystick2RightChannel
    {
        get => _joystick2RightChannel;
        set => SetField(ref _joystick2RightChannel, value);
    }
    public int Joystick2RightThreshold
    {
        get => _joystick2RightThreshold;
        set => SetField(ref _joystick2RightThreshold, value);
    }
    public HostJoystickChannel Joystick2UpChannel
    {
        get => _joystick2UpChannel;
        set => SetField(ref _joystick2UpChannel, value);
    }
    public int Joystick2UpThreshold
    {
        get => _joystick2UpThreshold;
        set => SetField(ref _joystick2UpThreshold, value);
    }
    public HostJoystickChannel Joystick2DownChannel
    {
        get => _joystick2DownChannel;
        set => SetField(ref _joystick2DownChannel, value);
    }
    public int Joystick2DownThreshold
    {
        get => _joystick2DownThreshold;
        set => SetField(ref _joystick2DownThreshold, value);
    }
    public HostJoystickChannel Joystick2FireChannel
    {
        get => _joystick2FireChannel;
        set => SetField(ref _joystick2FireChannel, value);
    }
    public int Joystick2FireThreshold
    {
        get => _joystick2FireThreshold;
        set => SetField(ref _joystick2FireThreshold, value);
    }
    public HostJoystickChannel Joystick2AccelerationChannel
    {
        get => _joystick2AccelerationChannel;
        set => SetField(ref _joystick2AccelerationChannel, value);
    }
    public int Joystick2AccelerationThreshold
    {
        get => _joystick2AccelerationThreshold;
        set => SetField(ref _joystick2AccelerationThreshold, value);
    }

    // Live feedback properties
    public bool Joystick1Left
    {
        get => _joystick1Left;
        set => SetField(ref _joystick1Left, value);
    }
    public bool Joystick1Right
    {
        get => _joystick1Right;
        set => SetField(ref _joystick1Right, value);
    }
    public bool Joystick1Up
    {
        get => _joystick1Up;
        set => SetField(ref _joystick1Up, value);
    }
    public bool Joystick1Down
    {
        get => _joystick1Down;
        set => SetField(ref _joystick1Down, value);
    }
    public bool Joystick1Fire
    {
        get => _joystick1Fire;
        set => SetField(ref _joystick1Fire, value);
    }
    public bool Joystick1Acceleration
    {
        get => _joystick1Acceleration;
        set => SetField(ref _joystick1Acceleration, value);
    }

    public bool Joystick2Left
    {
        get => _joystick2Left;
        set => SetField(ref _joystick2Left, value);
    }
    public bool Joystick2Right
    {
        get => _joystick2Right;
        set => SetField(ref _joystick2Right, value);
    }
    public bool Joystick2Up
    {
        get => _joystick2Up;
        set => SetField(ref _joystick2Up, value);
    }
    public bool Joystick2Down
    {
        get => _joystick2Down;
        set => SetField(ref _joystick2Down, value);
    }
    public bool Joystick2Fire
    {
        get => _joystick2Fire;
        set => SetField(ref _joystick2Fire, value);
    }
    public bool Joystick2Acceleration
    {
        get => _joystick2Acceleration;
        set => SetField(ref _joystick2Acceleration, value);
    }

    public string KeyboardMapping
    {
        get => _keyboardMapping;
        set => SetField(ref _keyboardMapping, value);
    }

    public bool CaptureCtrlEsc
    {
        get => _captureCtrlEsc;
        set => SetField(ref _captureCtrlEsc, value);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public static InputSetupViewModel FromSettings(string keyboardMapping)
    {
        return new InputSetupViewModel
        {
            KeyboardMapping = keyboardMapping
        };
    }
}

/// <summary>
/// UI-friendly joystick device info
/// </summary>
public sealed class JoystickDeviceInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required int DeviceIndex { get; init; }

    public override string ToString() => Name;
}
