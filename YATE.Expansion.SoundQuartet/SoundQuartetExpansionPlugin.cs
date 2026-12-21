using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SoundQuartet;

public sealed class SoundQuartetExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => SoundQuartetExpansion.ExpansionId;
    public string DisplayName => "SoundQuartet Four Channel Sound card";
    public string Version => typeof(SoundQuartetExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        return new SoundQuartetExpansion(SoundQuartetCard.ReadSlotIndex(settings));
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Information", typeof(SoundQuartetInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(SoundQuartetAboutPage))
        ];
    }
}
