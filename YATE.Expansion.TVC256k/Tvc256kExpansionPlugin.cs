using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.TVC256k;

public sealed class Tvc256kExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => Tvc256kExpansion.ExpansionId;
    public string DisplayName => "TVC256k++ Card";
    public string Version => typeof(Tvc256kExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(Tvc256kExpansion.SlotIndexSettingName, out string? slotValue))
        {
            int.TryParse(slotValue, out slotIndex);
        }

        Tvc256kCardConfig config = Tvc256kSetupViewModel
            .FromSettings(new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase))
            .ToCardConfig();

        // USB mode is a live runtime toggle (Config menu), persisted directly into the expansion
        // Properties rather than exposed on the Setup screen.
        settings.TryGetValue(Tvc256kExpansion.UsbModeSettingName, out string? usbModeValue);
        Tvc256kUsbMode initialUsbMode = Tvc256kUsbModeState.Parse(usbModeValue);

        // The mouse speed ($D5) is written by the guest and persists in the card flash.
        byte initialMouseSpeed = Tvc256kMouse.DefaultSpeed;
        if (settings.TryGetValue(Tvc256kExpansion.MouseSpeedSettingName, out string? speedValue) &&
            byte.TryParse(speedValue, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out byte parsedSpeed))
        {
            initialMouseSpeed = parsedSpeed;
        }

        return new Tvc256kExpansion(slotIndex, config, hostServices.FileSystem, initialUsbMode, initialMouseSpeed);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(Tvc256kSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(Tvc256kInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(Tvc256kAboutPage))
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
                Title = "TVC256k++ Status",
                MenuText = "TVC256k++",
                IsVisibleByDefault = false,
                CreateContent = () => new Tvc256kStatusPane()
            }
        ];
    }
}
