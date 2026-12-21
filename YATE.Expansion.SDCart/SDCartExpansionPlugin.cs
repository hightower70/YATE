using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SDCart;

public sealed class SDCartExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => SDCartExpansion.ExpansionId;
    public string DisplayName => "SD Cart Extender";
    public string Version => typeof(SDCartExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Cartridge;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        settings.TryGetValue(SDCartExpansion.FilesystemFolderSettingName, out string? filesystemFolder);
        return new SDCartExpansion(filesystemFolder ?? string.Empty, hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(SDCartSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(SDCartInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(SDCartAboutPage))
        ];
    }
}
