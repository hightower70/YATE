using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Serial;

namespace YATE.Expansion.HBS;

public sealed class HbsExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => HbsExpansion.ExpansionId;
    public string DisplayName => "Serial Interface Card";
    public string Version => typeof(HbsExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(HbsExpansion.SlotIndexSettingName, out string? value))
        {
            int.TryParse(value, out slotIndex);
        }

        HbsOperationMode mode = HbsOperationMode.SerialPort;
        if (settings.TryGetValue(HbsExpansion.ModeSettingName, out string? modeValue) && Enum.TryParse(modeValue, ignoreCase: true, out HbsOperationMode parsedMode))
        {
            mode = parsedMode;
        }

        HbsMouseProtocol mouseProtocol = HbsMouseProtocol.Microsoft;
        if (settings.TryGetValue(HbsExpansion.MouseProtocolSettingName, out string? mouseProtocolValue) && Enum.TryParse(mouseProtocolValue, ignoreCase: true, out HbsMouseProtocol parsedProtocol))
        {
            mouseProtocol = parsedProtocol;
        }

        string serialPortName = string.Empty;
        if (settings.TryGetValue(HbsExpansion.SerialPortNameSettingName, out string? serialPortValue))
        {
            serialPortName = serialPortValue;
        }

        int mouseSensitivityDivisorX = 4;
        int mouseSensitivityDivisorY = 4;

        if (settings.TryGetValue(HbsExpansion.MouseSensitivityDivisorSettingName, out string? legacySensitivityValue) && int.TryParse(legacySensitivityValue, out int parsedLegacySensitivity))
        {
            mouseSensitivityDivisorX = parsedLegacySensitivity;
            mouseSensitivityDivisorY = parsedLegacySensitivity;
        }

        if (settings.TryGetValue(HbsExpansion.MouseSensitivityDivisorXSettingName, out string? sensitivityXValue) && int.TryParse(sensitivityXValue, out int parsedSensitivityX))
        {
            mouseSensitivityDivisorX = parsedSensitivityX;
        }

        if (settings.TryGetValue(HbsExpansion.MouseSensitivityDivisorYSettingName, out string? sensitivityYValue) && int.TryParse(sensitivityYValue, out int parsedSensitivityY))
        {
            mouseSensitivityDivisorY = parsedSensitivityY;
        }

        SerialPeerKind peer = SerialPeerKind.Unplugged;
        if (settings.TryGetValue(HbsExpansion.LineSettingName, out string? lineValue) && Enum.TryParse(lineValue, ignoreCase: true, out SerialPeerKind parsedPeer))
        {
            peer = parsedPeer;
        }

        int tcpPort = SerialLine.DefaultPort;
        if (settings.TryGetValue(HbsExpansion.TcpPortSettingName, out string? portValue) && int.TryParse(portValue, out int parsedPort) && parsedPort is > 0 and < 65536)
        {
            tcpPort = parsedPort;
        }

        bool rtsFlow = !settings.TryGetValue(HbsExpansion.RtsFlowSettingName, out string? flowValue) || !bool.TryParse(flowValue, out bool parsedFlow) || parsedFlow;

        settings.TryGetValue(HbsExpansion.HostSettingName, out string? host);
        bool allowsNetwork = settings.TryGetValue(HbsExpansion.AllowsNetworkSettingName, out string? networkValue) && bool.TryParse(networkValue, out bool parsedNetwork) && parsedNetwork;

        return new HbsExpansion(slotIndex, mode, mouseProtocol, serialPortName, mouseSensitivityDivisorX, mouseSensitivityDivisorY, peer, tcpPort, rtsFlow,
            host: host ?? SerialLine.ThisComputer, allowsNetwork: allowsNetwork);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Configuration", typeof(HbsConfigurationPage)),
            new AvaloniaSetupPageInfo("Information", typeof(HbsInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(HbsAboutPage))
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
                Title = "HBS Status",
                MenuText = "HBS",
                IsVisibleByDefault = false,
                CreateContent = () => new HbsStatusPane()
            }
        ];
    }
}
