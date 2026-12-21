using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SDDual;

public sealed class SDDualExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => SDDualExpansion.ExpansionId;
    public string DisplayName => "SD Dual";
    public string Version => typeof(SDDualExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Cartridge;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        SDDualSetupViewModel setup = SDDualSetupViewModel.FromSettings(settings);

        return new SDDualExpansion(setup.RomFileName, [.. setup.Sockets.Select(socket => socket.ToSettings())], hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages() =>
    [
        new AvaloniaSetupPageInfo("Config", typeof(SDDualSetupPage)),
        new AvaloniaSetupPageInfo("Information", typeof(SDDualInformationPage)),
        new AvaloniaSetupPageInfo("About", typeof(SDDualAboutPage))
    ];
}
