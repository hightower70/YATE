using System.Globalization;
using Avalonia.Controls;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SoundMagic;

public sealed class SoundMagicExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => SoundMagicExpansion.ExpansionId;
    public string DisplayName => "SoundMagic Multi Chip Sound Card";
    public string Version => typeof(SoundMagicExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        string romFileName = settings.TryGetValue(SoundMagicExpansion.RomFileNameSettingName, out string? value)
            ? value
            : string.Empty;
        int slotIndex = settings.TryGetValue(SoundMagicExpansion.SlotIndexSettingName, out string? slotValue) &&
            int.TryParse(slotValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSlot)
            ? parsedSlot
            : 0;

        return new SoundMagicExpansion(romFileName, slotIndex, hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Configuration", typeof(SoundMagicConfigurationPage)),
            new AvaloniaSetupPageInfo("Information", typeof(SoundMagicInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(SoundMagicAboutPage))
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
                Title = "SoundMagic Status",
                MenuText = "SoundMagic",
                IsVisibleByDefault = false,
                CreateContent = () => new SoundMagicStatusPane()
            }
        ];
    }
}
