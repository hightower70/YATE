using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.HBU;

public sealed class HbuExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => HbuExpansion.ExpansionId;
    public string DisplayName => "Parallel Interface Card";
    public string Version => typeof(HbuExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(HbuExpansion.SlotIndexSettingName, out string? value))
        {
            int.TryParse(value, out slotIndex);
        }

        return new HbuExpansion(slotIndex);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Information", typeof(HbuInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(HbuAboutPage))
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
                Title = "HBU Status",
                MenuText = "HBU",
                CreateContent = () => new HbuStatusPane()
            }
        ];
    }
}
