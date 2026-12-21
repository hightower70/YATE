using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.KiloCart;

public sealed class KiloCartExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => KiloCartExpansion.ExpansionId;
    public string DisplayName => "KiloCart 64k Cart";
    public string Version => typeof(KiloCartExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Cartridge;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        settings.TryGetValue(KiloCartExpansion.RomFileNameSettingName, out string? romFileName);
        return new KiloCartExpansion(romFileName ?? string.Empty, hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(KiloCartSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(KiloCartInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(KiloCartAboutPage))
        ];
    }
}
