using System;
using System.Collections.Generic;
using System.Linq;
using YATE.AvaloniaHost.Setup.Pages;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaExpansion;

namespace YATE.AvaloniaHost.Setup;

public static class AvaloniaSetupCatalogFactory
{
    public static AvaloniaSetupCatalog CreateDefault()
    {
        var settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        var pluginCatalog = new AvaloniaExpansionPluginCatalog(AvaloniaExpansionPluginCatalog.DefaultExpansionDirectory);

        return Create(pluginCatalog.Discover(), settings.LoadExpansionSettings());
    }

    public static AvaloniaSetupCatalog Create(
        IReadOnlyList<AvaloniaExpansionPluginDescriptor> plugins,
        AvaloniaExpansionSettings expansionSettings,
        AvaloniaSetupModuleInfo? emulatorModule = null)
    {
        AvaloniaSetupCatalog catalog = new();

        catalog.AddModule(emulatorModule ?? new AvaloniaSetupModuleInfo(
            "Emulator",
            module: null,
            new AvaloniaSetupPageInfo[]
            {
                new("TVComputer", typeof(TvcConfigurationSetupPage)),
                new("Input", typeof(InputSetupPage)),
                new("Audio", typeof(AudioSetupPage)),
                new("Gamebase", typeof(GamebaseSetupPage)),
                new("General", typeof(GeneralSetupPage))
            }));

        foreach (AvaloniaExpansionPluginDescriptor plugin in plugins.Where(plugin => expansionSettings.IsActive(plugin.Id)))
        {
            AvaloniaActiveExpansionSettings? activeExpansion = expansionSettings.GetActiveExpansion(plugin.Id);
            Dictionary<string, string> moduleSettings = activeExpansion?.Properties is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : activeExpansion.Value.Properties.ToDictionary(
                    property => property.Key,
                    property => property.Value,
                    StringComparer.OrdinalIgnoreCase);

            catalog.AddModule(new AvaloniaSetupModuleInfo(
                plugin.DisplayName,
                plugin,
                plugin.Plugin.GetSetupPages(),
                expansionSettings.GetSlotIndex(plugin.Id),
                moduleSettings));
        }

        return catalog;
    }
}
