using System.Globalization;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.TwoDfx;

public sealed class TwoDfxExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => TwoDfxExpansion.ExpansionId;
    public string DisplayName => "2dfx Graphics Card";
    public string Version => typeof(TwoDfxExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = settings.TryGetValue(TwoDfxExpansion.SlotIndexSettingName, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot)
            ? slot
            : 0;

        return new TwoDfxExpansion(slotIndex);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages() =>
    [
        new AvaloniaSetupPageInfo("Information", typeof(TwoDfxInformationPage)),
        new AvaloniaSetupPageInfo("About", typeof(TwoDfxAboutPage))
    ];
}
