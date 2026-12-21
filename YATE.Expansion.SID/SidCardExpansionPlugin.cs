using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SID;

public sealed class SidCardExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => SidCardExpansion.ExpansionId;
    public string DisplayName => "SID Sound Card";
    public string Version => typeof(SidCardExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Hardware;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        settings.TryGetValue(SidCardExpansion.ModelSettingName, out string? model);
        settings.TryGetValue(SidCardExpansion.ClockSettingName, out string? clock);
        return new SidCardExpansion(SidCardExpansion.ParseModel(model), SidCardExpansion.ParseClock(clock));
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages() =>
    [
        new AvaloniaSetupPageInfo("Config", typeof(SidCardConfigPage)),
        new AvaloniaSetupPageInfo("Information", typeof(SidCardInformationPage)),
        new AvaloniaSetupPageInfo("About", typeof(SidCardAboutPage))
    ];
}
