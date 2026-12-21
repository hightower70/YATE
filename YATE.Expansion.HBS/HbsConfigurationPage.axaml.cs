using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBS;

public partial class HbsConfigurationPage : AvaloniaSetupPageBase
{
    public HbsConfigurationPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not HbsConfigurationViewModel)
        {
            IReadOnlyList<ExpansionSerialPortInfo> serialPorts = context.HostServices?.GetAvailableSerialPorts() ?? Array.Empty<ExpansionSerialPortInfo>();
            DataContext = HbsConfigurationViewModel.FromSettings(context.ModuleSettings, serialPorts);
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is HbsConfigurationViewModel viewModel)
        {
            Dictionary<string, string> previous = new(context.ModuleSettings, StringComparer.OrdinalIgnoreCase);
            viewModel.Save(context.ModuleSettings);

            if (RequiresRestart(previous, context.ModuleSettings))
            {
                context.RestartRequired = true;
            }
        }
    }

    private static bool RequiresRestart(IReadOnlyDictionary<string, string> previous, IDictionary<string, string> updated)
    {
        static bool IsIgnoredKey(string key)
        {
            return string.Equals(key, HbsExpansion.MouseSensitivityDivisorSettingName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(key, HbsExpansion.MouseSensitivityDivisorXSettingName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(key, HbsExpansion.MouseSensitivityDivisorYSettingName, StringComparison.OrdinalIgnoreCase);
        }

        Dictionary<string, string> left = previous
            .Where(property => !IsIgnoredKey(property.Key))
            .ToDictionary(property => property.Key, property => property.Value, StringComparer.OrdinalIgnoreCase);

        Dictionary<string, string> right = updated
            .Where(property => !IsIgnoredKey(property.Key))
            .ToDictionary(property => property.Key, property => property.Value, StringComparer.OrdinalIgnoreCase);

        return left.Count != right.Count ||
               left.Any(property => !right.TryGetValue(property.Key, out string? value) || !string.Equals(property.Value, value, StringComparison.Ordinal));
    }
}