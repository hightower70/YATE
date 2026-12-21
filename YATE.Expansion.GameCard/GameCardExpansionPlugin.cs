using System.Globalization;
using Avalonia.Controls;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Platform;

namespace YATE.Expansion.GameCard;

public sealed class GameCardExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => GameCardExpansion.ExpansionId;
    public string DisplayName => "Game Card";
    public string Version => typeof(GameCardExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        settings.TryGetValue(GameCardExpansion.RomFileNameSettingName, out string? romFileName);
        int slotIndex = ReadInt(settings, GameCardExpansion.SlotIndexSettingName, -1);
        GameCardJoystickInputMode joystick3InputMode = ParseInputMode(
            ReadString(settings, GameCardExpansion.Joystick3InputModeSettingName, nameof(GameCardJoystickInputMode.Joystick)));
        GameCardJoystickInputMode joystick4InputMode = ParseInputMode(
            ReadString(settings, GameCardExpansion.Joystick4InputModeSettingName, nameof(GameCardJoystickInputMode.Joystick)));
        int joystick3MouseSensitivityDivisor = ReadInt(settings, GameCardExpansion.Joystick3MouseSensitivityDivisorSettingName, 2);
        int joystick4MouseSensitivityDivisor = ReadInt(settings, GameCardExpansion.Joystick4MouseSensitivityDivisorSettingName, 2);

        // Load Joystick 3 settings
        var joystick3Settings = new PortableTvcJoystickSettings
        {
            DeviceId = ReadString(settings, GameCardExpansion.Joystick3DeviceIdSettingName, "none"),
            DeviceIndex = ReadJoystickDeviceIndex(settings, GameCardExpansion.Joystick3DeviceIndexSettingName, GameCardExpansion.Joystick3DeviceIdSettingName),
            LeftChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3LeftChannelSettingName, (int)HostJoystickChannel.Undefined),
            LeftThreshold = ReadInt(settings, GameCardExpansion.Joystick3LeftThresholdSettingName, 50),
            RightChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3RightChannelSettingName, (int)HostJoystickChannel.Undefined),
            RightThreshold = ReadInt(settings, GameCardExpansion.Joystick3RightThresholdSettingName, 50),
            UpChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3UpChannelSettingName, (int)HostJoystickChannel.Undefined),
            UpThreshold = ReadInt(settings, GameCardExpansion.Joystick3UpThresholdSettingName, 50),
            DownChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3DownChannelSettingName, (int)HostJoystickChannel.Undefined),
            DownThreshold = ReadInt(settings, GameCardExpansion.Joystick3DownThresholdSettingName, 50),
            FireChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3FireChannelSettingName, (int)HostJoystickChannel.Undefined),
            FireThreshold = ReadInt(settings, GameCardExpansion.Joystick3FireThresholdSettingName, 50),
            AccelerationChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick3AccelerationChannelSettingName, (int)HostJoystickChannel.Undefined),
            AccelerationThreshold = ReadInt(settings, GameCardExpansion.Joystick3AccelerationThresholdSettingName, 50)
        };

        // Load Joystick 4 settings
        var joystick4Settings = new PortableTvcJoystickSettings
        {
            DeviceId = ReadString(settings, GameCardExpansion.Joystick4DeviceIdSettingName, "none"),
            DeviceIndex = ReadJoystickDeviceIndex(settings, GameCardExpansion.Joystick4DeviceIndexSettingName, GameCardExpansion.Joystick4DeviceIdSettingName),
            LeftChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4LeftChannelSettingName, (int)HostJoystickChannel.Undefined),
            LeftThreshold = ReadInt(settings, GameCardExpansion.Joystick4LeftThresholdSettingName, 50),
            RightChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4RightChannelSettingName, (int)HostJoystickChannel.Undefined),
            RightThreshold = ReadInt(settings, GameCardExpansion.Joystick4RightThresholdSettingName, 50),
            UpChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4UpChannelSettingName, (int)HostJoystickChannel.Undefined),
            UpThreshold = ReadInt(settings, GameCardExpansion.Joystick4UpThresholdSettingName, 50),
            DownChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4DownChannelSettingName, (int)HostJoystickChannel.Undefined),
            DownThreshold = ReadInt(settings, GameCardExpansion.Joystick4DownThresholdSettingName, 50),
            FireChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4FireChannelSettingName, (int)HostJoystickChannel.Undefined),
            FireThreshold = ReadInt(settings, GameCardExpansion.Joystick4FireThresholdSettingName, 50),
            AccelerationChannel = (HostJoystickChannel)ReadInt(settings, GameCardExpansion.Joystick4AccelerationChannelSettingName, (int)HostJoystickChannel.Undefined),
            AccelerationThreshold = ReadInt(settings, GameCardExpansion.Joystick4AccelerationThresholdSettingName, 50)
        };

        return new GameCardExpansion(
            romFileName ?? string.Empty,
            slotIndex,
            joystick3Settings,
            joystick4Settings,
            joystick3InputMode,
            joystick4InputMode,
            joystick3MouseSensitivityDivisor,
            joystick4MouseSensitivityDivisor,
            hostServices.JoystickInput,
            hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(GameCardConfigSetupPage)),
            new AvaloniaSetupPageInfo("Joystick", typeof(GameCardJoystickSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(GameCardInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(GameCardAboutPage))
        ];
    }

    public IEnumerable<AvaloniaExpansionToolWindowInfo> GetToolWindows(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        return
        [
            new AvaloniaExpansionToolWindowInfo
            {
                Id = "Status",
                Title = "Game Card Status",
                MenuText = "Game Card",
                IsVisibleByDefault = false,
                CreateContent = () => new GameCardStatusPane()
            }
        ];
    }

    private static string ReadString(IReadOnlyDictionary<string, string> settings, string key, string fallback)
    {
        return settings.TryGetValue(key, out string? value) ? value : fallback;
    }

    private static int ReadInt(IReadOnlyDictionary<string, string> settings, string key, int fallback)
    {
        return settings.TryGetValue(key, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            ? result
            : fallback;
    }

    private static int ReadJoystickDeviceIndex(IReadOnlyDictionary<string, string> settings, string indexKey, string idKey)
    {
        int deviceIndex = ReadInt(settings, indexKey, -1);
        if (deviceIndex >= 0)
        {
            return deviceIndex;
        }

        if (settings.TryGetValue(idKey, out string? legacyDeviceValue) &&
            int.TryParse(legacyDeviceValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out deviceIndex))
        {
            return deviceIndex;
        }

        return -1;
    }

    private static GameCardJoystickInputMode ParseInputMode(string? value)
    {
        return Enum.TryParse(value, ignoreCase: true, out GameCardJoystickInputMode parsed)
            ? parsed
            : GameCardJoystickInputMode.Joystick;
    }
}
