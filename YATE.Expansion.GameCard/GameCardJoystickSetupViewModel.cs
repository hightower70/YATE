using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using YATE.Core.Platform;

namespace YATE.Expansion.GameCard;

public sealed class InputModeOption
{
    public InputModeOption(GameCardJoystickInputMode mode, string displayName)
    {
        Mode = mode;
        DisplayName = displayName;
    }

    public GameCardJoystickInputMode Mode { get; }
    public string DisplayName { get; }
}

public sealed class GameCardJoystickSetupViewModel : INotifyPropertyChanged
{
    private JoystickDeviceInfo? _joystick3Controller;
    private JoystickDeviceInfo? _joystick4Controller;

    private bool _joystick3Left;
    private bool _joystick3Right;
    private bool _joystick3Up;
    private bool _joystick3Down;
    private bool _joystick3Fire;
    private bool _joystick3Acceleration;

    private bool _joystick4Left;
    private bool _joystick4Right;
    private bool _joystick4Up;
    private bool _joystick4Down;
    private bool _joystick4Fire;
    private bool _joystick4Acceleration;
    private GameCardJoystickInputMode _joystick3InputMode = GameCardJoystickInputMode.Joystick;
    private GameCardJoystickInputMode _joystick4InputMode = GameCardJoystickInputMode.Joystick;

    public event PropertyChangedEventHandler? PropertyChanged;

    public List<JoystickDeviceInfo> InstalledJoysticks { get; set; } = new();
    public IReadOnlyList<HostJoystickChannel> JoystickChannels { get; } = Enum.GetValues<HostJoystickChannel>();
    public IReadOnlyList<InputModeOption> InputModes { get; } =
    [
        new InputModeOption(GameCardJoystickInputMode.Joystick, "Joystick"),
        new InputModeOption(GameCardJoystickInputMode.QuadratureMouse, "Amiga Mouse"),
        new InputModeOption(GameCardJoystickInputMode.JoystickPulseMouse, "Joystick Emulation Mouse")
    ];

    public GameCardJoystickInputMode Joystick3InputMode
    {
        get => _joystick3InputMode;
        set
        {
            if (SetField(ref _joystick3InputMode, value))
            {
                OnPropertyChanged(nameof(Joystick3InputModeOption));
            }
        }
    }

    public GameCardJoystickInputMode Joystick4InputMode
    {
        get => _joystick4InputMode;
        set
        {
            if (SetField(ref _joystick4InputMode, value))
            {
                OnPropertyChanged(nameof(Joystick4InputModeOption));
            }
        }
    }

    public InputModeOption? Joystick3InputModeOption
    {
        get => InputModes.FirstOrDefault(option => option.Mode == Joystick3InputMode);
        set
        {
            if (value is not null)
            {
                Joystick3InputMode = value.Mode;
            }
        }
    }

    public InputModeOption? Joystick4InputModeOption
    {
        get => InputModes.FirstOrDefault(option => option.Mode == Joystick4InputMode);
        set
        {
            if (value is not null)
            {
                Joystick4InputMode = value.Mode;
            }
        }
    }

    public int Joystick3MouseSensitivityDivisor { get; set; } = 2;
    public int Joystick4MouseSensitivityDivisor { get; set; } = 2;

    public JoystickDeviceInfo? Joystick3Controller
    {
        get => _joystick3Controller;
        set => SetField(ref _joystick3Controller, value);
    }

    public HostJoystickChannel Joystick3LeftChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick3LeftThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick3RightChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick3RightThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick3UpChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick3UpThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick3DownChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick3DownThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick3FireChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick3FireThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick3AccelerationChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick3AccelerationThreshold { get; set; } = 50;

    public JoystickDeviceInfo? Joystick4Controller
    {
        get => _joystick4Controller;
        set => SetField(ref _joystick4Controller, value);
    }

    public HostJoystickChannel Joystick4LeftChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick4LeftThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick4RightChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick4RightThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick4UpChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick4UpThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick4DownChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick4DownThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick4FireChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick4FireThreshold { get; set; } = 50;
    public HostJoystickChannel Joystick4AccelerationChannel { get; set; } = HostJoystickChannel.Undefined;
    public int Joystick4AccelerationThreshold { get; set; } = 50;

    public bool Joystick3Left
    {
        get => _joystick3Left;
        set => SetField(ref _joystick3Left, value);
    }

    public bool Joystick3Right
    {
        get => _joystick3Right;
        set => SetField(ref _joystick3Right, value);
    }

    public bool Joystick3Up
    {
        get => _joystick3Up;
        set => SetField(ref _joystick3Up, value);
    }

    public bool Joystick3Down
    {
        get => _joystick3Down;
        set => SetField(ref _joystick3Down, value);
    }

    public bool Joystick3Fire
    {
        get => _joystick3Fire;
        set => SetField(ref _joystick3Fire, value);
    }

    public bool Joystick3Acceleration
    {
        get => _joystick3Acceleration;
        set => SetField(ref _joystick3Acceleration, value);
    }

    public bool Joystick4Left
    {
        get => _joystick4Left;
        set => SetField(ref _joystick4Left, value);
    }

    public bool Joystick4Right
    {
        get => _joystick4Right;
        set => SetField(ref _joystick4Right, value);
    }

    public bool Joystick4Up
    {
        get => _joystick4Up;
        set => SetField(ref _joystick4Up, value);
    }

    public bool Joystick4Down
    {
        get => _joystick4Down;
        set => SetField(ref _joystick4Down, value);
    }

    public bool Joystick4Fire
    {
        get => _joystick4Fire;
        set => SetField(ref _joystick4Fire, value);
    }

    public bool Joystick4Acceleration
    {
        get => _joystick4Acceleration;
        set => SetField(ref _joystick4Acceleration, value);
    }

    public static GameCardJoystickSetupViewModel FromSettings(
        IDictionary<string, string> settings,
        IReadOnlyList<HostJoystickInfo> availableJoysticks)
    {
        var installed = availableJoysticks
            .Select(joystick => new JoystickDeviceInfo
            {
                Id = joystick.Id,
                Name = joystick.Name,
                DeviceIndex = joystick.DeviceIndex
            })
            .ToList();

        var viewModel = new GameCardJoystickSetupViewModel
        {
            InstalledJoysticks = installed,

            Joystick3LeftChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3LeftChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick3LeftThreshold = ReadInt(settings, GameCardExpansion.Joystick3LeftThresholdSettingName, 50),
            Joystick3RightChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3RightChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick3RightThreshold = ReadInt(settings, GameCardExpansion.Joystick3RightThresholdSettingName, 50),
            Joystick3UpChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3UpChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick3UpThreshold = ReadInt(settings, GameCardExpansion.Joystick3UpThresholdSettingName, 50),
            Joystick3DownChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3DownChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick3DownThreshold = ReadInt(settings, GameCardExpansion.Joystick3DownThresholdSettingName, 50),
            Joystick3FireChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3FireChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick3FireThreshold = ReadInt(settings, GameCardExpansion.Joystick3FireThresholdSettingName, 50),
            Joystick3AccelerationChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3AccelerationChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick3AccelerationThreshold = ReadInt(settings, GameCardExpansion.Joystick3AccelerationThresholdSettingName, 50),
            Joystick3InputMode = ParseInputMode(ReadString(settings, GameCardExpansion.Joystick3InputModeSettingName, nameof(GameCardJoystickInputMode.Joystick))),
            Joystick3MouseSensitivityDivisor = ReadInt(settings, GameCardExpansion.Joystick3MouseSensitivityDivisorSettingName, 2),

            Joystick4LeftChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4LeftChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick4LeftThreshold = ReadInt(settings, GameCardExpansion.Joystick4LeftThresholdSettingName, 50),
            Joystick4RightChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4RightChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick4RightThreshold = ReadInt(settings, GameCardExpansion.Joystick4RightThresholdSettingName, 50),
            Joystick4UpChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4UpChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick4UpThreshold = ReadInt(settings, GameCardExpansion.Joystick4UpThresholdSettingName, 50),
            Joystick4DownChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4DownChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick4DownThreshold = ReadInt(settings, GameCardExpansion.Joystick4DownThresholdSettingName, 50),
            Joystick4FireChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4FireChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick4FireThreshold = ReadInt(settings, GameCardExpansion.Joystick4FireThresholdSettingName, 50),
            Joystick4AccelerationChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4AccelerationChannelSettingName, (int)HostJoystickChannel.Undefined),
            Joystick4AccelerationThreshold = ReadInt(settings, GameCardExpansion.Joystick4AccelerationThresholdSettingName, 50),
            Joystick4InputMode = ParseInputMode(ReadString(settings, GameCardExpansion.Joystick4InputModeSettingName, nameof(GameCardJoystickInputMode.Joystick))),
            Joystick4MouseSensitivityDivisor = ReadInt(settings, GameCardExpansion.Joystick4MouseSensitivityDivisorSettingName, 2)
        };

        string joystick3DeviceId = ReadString(settings, GameCardExpansion.Joystick3DeviceIdSettingName, "none");
        int joystick3DeviceIndex = ReadInt(settings, GameCardExpansion.Joystick3DeviceIndexSettingName, -1);
        viewModel.Joystick3Controller = ResolveJoystick(installed, joystick3DeviceId, joystick3DeviceIndex);

        string joystick4DeviceId = ReadString(settings, GameCardExpansion.Joystick4DeviceIdSettingName, "none");
        int joystick4DeviceIndex = ReadInt(settings, GameCardExpansion.Joystick4DeviceIndexSettingName, -1);
        viewModel.Joystick4Controller = ResolveJoystick(installed, joystick4DeviceId, joystick4DeviceIndex);

        return viewModel;
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[GameCardExpansion.Joystick3DeviceIdSettingName] = Joystick3Controller?.Id ?? "none";
        settings[GameCardExpansion.Joystick3DeviceIndexSettingName] = (Joystick3Controller?.DeviceIndex ?? -1).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3LeftChannelSettingName] = ((int)Joystick3LeftChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3LeftThresholdSettingName] = Joystick3LeftThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3RightChannelSettingName] = ((int)Joystick3RightChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3RightThresholdSettingName] = Joystick3RightThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3UpChannelSettingName] = ((int)Joystick3UpChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3UpThresholdSettingName] = Joystick3UpThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3DownChannelSettingName] = ((int)Joystick3DownChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3DownThresholdSettingName] = Joystick3DownThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3FireChannelSettingName] = ((int)Joystick3FireChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3FireThresholdSettingName] = Joystick3FireThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3AccelerationChannelSettingName] = ((int)Joystick3AccelerationChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3AccelerationThresholdSettingName] = Joystick3AccelerationThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick3InputModeSettingName] = Joystick3InputMode.ToString();
        settings[GameCardExpansion.Joystick3MouseSensitivityDivisorSettingName] = Joystick3MouseSensitivityDivisor.ToString(CultureInfo.InvariantCulture);

        settings[GameCardExpansion.Joystick4DeviceIdSettingName] = Joystick4Controller?.Id ?? "none";
        settings[GameCardExpansion.Joystick4DeviceIndexSettingName] = (Joystick4Controller?.DeviceIndex ?? -1).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4LeftChannelSettingName] = ((int)Joystick4LeftChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4LeftThresholdSettingName] = Joystick4LeftThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4RightChannelSettingName] = ((int)Joystick4RightChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4RightThresholdSettingName] = Joystick4RightThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4UpChannelSettingName] = ((int)Joystick4UpChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4UpThresholdSettingName] = Joystick4UpThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4DownChannelSettingName] = ((int)Joystick4DownChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4DownThresholdSettingName] = Joystick4DownThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4FireChannelSettingName] = ((int)Joystick4FireChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4FireThresholdSettingName] = Joystick4FireThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4AccelerationChannelSettingName] = ((int)Joystick4AccelerationChannel).ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4AccelerationThresholdSettingName] = Joystick4AccelerationThreshold.ToString(CultureInfo.InvariantCulture);
        settings[GameCardExpansion.Joystick4InputModeSettingName] = Joystick4InputMode.ToString();
        settings[GameCardExpansion.Joystick4MouseSensitivityDivisorSettingName] = Joystick4MouseSensitivityDivisor.ToString(CultureInfo.InvariantCulture);
    }

    private static JoystickDeviceInfo? ResolveJoystick(
        IReadOnlyList<JoystickDeviceInfo> available,
        string configuredId,
        int configuredIndex)
    {
        if (!string.IsNullOrWhiteSpace(configuredId))
        {
            JoystickDeviceInfo? byId = available.FirstOrDefault(joystick =>
                string.Equals(joystick.Id, configuredId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }

            if (int.TryParse(configuredId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int legacyIndex))
            {
                configuredIndex = legacyIndex;
            }
        }

        return configuredIndex < 0
            ? available.FirstOrDefault(joystick => string.Equals(joystick.Id, "none", StringComparison.OrdinalIgnoreCase))
            : available.FirstOrDefault(joystick => joystick.DeviceIndex == configuredIndex);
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

    private static string ReadString(IDictionary<string, string> settings, string key, string fallback)
    {
        return settings.TryGetValue(key, out string? value) ? value : fallback;
    }

    private static int ReadInt(IDictionary<string, string> settings, string key, int fallback)
    {
        return settings.TryGetValue(key, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            ? result
            : fallback;
    }

    private static GameCardJoystickInputMode ParseInputMode(string? value)
    {
        return Enum.TryParse(value, ignoreCase: true, out GameCardJoystickInputMode parsed)
            ? parsed
            : GameCardJoystickInputMode.Joystick;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class JoystickDeviceInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required int DeviceIndex { get; init; }

    public override string ToString() => Name;
}
