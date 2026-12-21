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
            var viewModel = HbsConfigurationViewModel.FromSettings(context.ModuleSettings, serialPorts);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is HbsConfigurationViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save, HbsExpansion.MouseSensitivityDivisorSettingName, HbsExpansion.MouseSensitivityDivisorXSettingName, HbsExpansion.MouseSensitivityDivisorYSettingName);
        }
    }
}