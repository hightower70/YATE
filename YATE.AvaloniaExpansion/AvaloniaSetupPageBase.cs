using Avalonia.Controls;

namespace YATE.AvaloniaExpansion;

public class AvaloniaSetupPageBase : UserControl, IAvaloniaSetupPage
{
    public virtual void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
    }

    public virtual void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
    }

    /// <summary>
    /// Stores the settings of a card. If one has changed, the TVC has to be restarted, because the card reads them when it
    /// is put in.
    /// </summary>
    /// <param name="liveSettings">The ones that the card follows while it runs.</param>
    protected static void SaveSettings(AvaloniaSetupPageContext context, Action<IDictionary<string, string>> save, params string[] liveSettings)
    {
        IDictionary<string, string> settings = context.ModuleSettings;
        Dictionary<string, string> previous = new(settings, StringComparer.OrdinalIgnoreCase);
        save(settings);
        if (previous.Keys.Union(settings.Keys, StringComparer.OrdinalIgnoreCase)
            .Except(liveSettings, StringComparer.OrdinalIgnoreCase)
            .Any(key => !previous.TryGetValue(key, out string? old) || !settings.TryGetValue(key, out string? value) || old != value))
        {
            context.RestartRequired = true;
        }
    }
}
