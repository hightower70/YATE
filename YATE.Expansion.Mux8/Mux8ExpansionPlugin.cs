using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.Mux8;

public sealed class Mux8ExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => Mux8Expansion.ExpansionId;
    public string DisplayName => "8-Line Multiplexer Card";
    public string Version => typeof(Mux8ExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(Mux8Expansion.SlotIndexSettingName, out string? value))
        {
            int.TryParse(value, out slotIndex);
        }

        return new Mux8Expansion(slotIndex, [.. Enumerable.Range(0, Mux8Expansion.LineCount).Select(i => Mux8LineSettings.Read(settings, i))]);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Configuration", typeof(Mux8ConfigurationPage)),
            new AvaloniaSetupPageInfo("Information", typeof(Mux8InformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(Mux8AboutPage))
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
                Title = "Multiplexer Status",
                MenuText = "Multiplexer",
                CreateContent = () => new Mux8StatusPane()
            }
        ];
    }
}
