using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Setup;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class ExpansionSetupViewModel : ViewModelBase
{
    private AvaloniaExpansionPluginDescriptor? _selectedAvailableExpansion;
    private AvaloniaExpansionPluginDescriptor? _selectedActiveExpansion;

    public ExpansionSetupViewModel(
        IEnumerable<AvaloniaExpansionPluginDescriptor> availableExpansions,
        AvaloniaExpansionSettings settings)
    {
        AvailableExpansions = new ObservableCollection<AvaloniaExpansionPluginDescriptor>(
            availableExpansions.Where(expansion => !settings.IsActive(expansion.Id)));
        ActiveExpansions = new ObservableCollection<AvaloniaExpansionPluginDescriptor>(
            availableExpansions
                .Where(expansion => settings.IsActive(expansion.Id))
                .Select(expansion => expansion with { SlotIndex = settings.GetSlotIndex(expansion.Id) }));
    }

    public ObservableCollection<AvaloniaExpansionPluginDescriptor> AvailableExpansions { get; }
    public ObservableCollection<AvaloniaExpansionPluginDescriptor> ActiveExpansions { get; }

    public AvaloniaExpansionPluginDescriptor? SelectedAvailableExpansion
    {
        get => _selectedAvailableExpansion;
        set => SetProperty(ref _selectedAvailableExpansion, value);
    }

    public AvaloniaExpansionPluginDescriptor? SelectedActiveExpansion
    {
        get => _selectedActiveExpansion;
        set => SetProperty(ref _selectedActiveExpansion, value);
    }

    public void AddSelectedExpansion()
    {
        AddExpansion(SelectedAvailableExpansion, -1);
    }

    public void AddExpansion(AvaloniaExpansionPluginDescriptor? expansion, int slotIndex)
    {
        if (expansion is null || ActiveExpansions.Any(activeExpansion => activeExpansion.Id == expansion.Id))
        {
            return;
        }

        ActiveExpansions.Add(expansion with { SlotIndex = slotIndex });
        AvailableExpansions.Remove(expansion);
    }

    public void RemoveSelectedExpansion()
    {
        if (SelectedActiveExpansion is not null)
        {
            if (!AvailableExpansions.Any(expansion => expansion.Id == SelectedActiveExpansion.Id))
            {
                AvailableExpansions.Add(SelectedActiveExpansion with { SlotIndex = -1 });
            }

            ActiveExpansions.Remove(SelectedActiveExpansion);
        }
    }

    public AvaloniaExpansionSettings ToSettings()
    {
        return new AvaloniaExpansionSettings(ActiveExpansions
            .Select(expansion => new AvaloniaActiveExpansionSettings(
                expansion.Id,
                expansion.SlotIndex,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)))
            .ToArray());
    }
}
