using System.Globalization;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.MultiCart;

public sealed class MultiCartExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => MultiCartExpansion.ExpansionId;
    public string DisplayName => "MultiCart ROM Extender";
    public string Version => typeof(MultiCartExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Cartridge;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        settings.TryGetValue(MultiCartExpansion.Rom1FileNameSettingName, out string? rom1FileName);
        settings.TryGetValue(MultiCartExpansion.Rom2FileNameSettingName, out string? rom2FileName);
        int ramSize = ReadInt(settings, MultiCartExpansion.RamSizeSettingName, 3);
        bool autosave = ReadBool(settings, MultiCartExpansion.AutosaveFlashContentSettingName, true);

        return new MultiCartExpansion(
            rom1FileName ?? string.Empty,
            rom2FileName ?? string.Empty,
            ramSize,
            autosave,
            hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(MultiCartSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(MultiCartInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(MultiCartAboutPage))
        ];
    }

    private static int ReadInt(IReadOnlyDictionary<string, string> settings, string key, int fallback)
    {
        return settings.TryGetValue(key, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            ? result
            : fallback;
    }

    private static bool ReadBool(IReadOnlyDictionary<string, string> settings, string key, bool fallback)
    {
        return settings.TryGetValue(key, out string? value) &&
            bool.TryParse(value, out bool result)
            ? result
            : fallback;
    }
}
