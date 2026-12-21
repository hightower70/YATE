using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.MegaCart;

public sealed class MegaCartExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => MegaCartExpansion.ExpansionId;
    public string DisplayName => "MegaCart 1Mb Cart";
    public string Version => typeof(MegaCartExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Cartridge;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        settings.TryGetValue(MegaCartExpansion.RomFileNameSettingName, out string? romFileName);
        return new MegaCartExpansion(romFileName ?? string.Empty, hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(MegaCartSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(MegaCartInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(MegaCartAboutPage))
        ];
    }
}
