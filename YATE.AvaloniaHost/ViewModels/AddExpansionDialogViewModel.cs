using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using YATE.AvaloniaExpansion;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Setup;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class AddExpansionDialogViewModel : ViewModelBase
{
    private AvaloniaExpansionPluginDescriptor? _selectedExpansion;
    private ExpansionSlotViewModel? _selectedSlot;
    private bool _isSlotSelectionVisible;

    public AddExpansionDialogViewModel(
        IEnumerable<AvaloniaExpansionPluginDescriptor> availableExpansions,
        AvaloniaExpansionSettings settings)
    {
        AvailableExpansions = new ObservableCollection<AvaloniaExpansionPluginDescriptor>(
            availableExpansions.Where(expansion => !settings.IsActive(expansion.Id)));
        AvailableExpansions.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasAvailableExpansions));
            OnPropertyChanged(nameof(NoAvailableExpansions));
        };
        Slots = new ObservableCollection<ExpansionSlotViewModel>(
            Enumerable.Range(0, 4).Select(slotIndex =>
            {
                AvaloniaActiveExpansionSettings? activeExpansion = settings.ActiveExpansions
                    .Cast<AvaloniaActiveExpansionSettings?>()
                    .FirstOrDefault(expansion => expansion?.SlotIndex == slotIndex);
                AvaloniaExpansionPluginDescriptor? descriptor = activeExpansion is null
                    ? null
                    : availableExpansions.FirstOrDefault(plugin => plugin.Id == activeExpansion.Value.Id);

                return new ExpansionSlotViewModel(slotIndex, activeExpansion?.Id, descriptor?.DisplayName);
            }));
    }

    public ObservableCollection<AvaloniaExpansionPluginDescriptor> AvailableExpansions { get; }
    public ObservableCollection<ExpansionSlotViewModel> Slots { get; }
    public bool HasAvailableExpansions => AvailableExpansions.Count > 0;
    public bool NoAvailableExpansions => !HasAvailableExpansions;

    public AvaloniaExpansionPluginDescriptor? SelectedExpansion
    {
        get => _selectedExpansion;
        set => SetProperty(ref _selectedExpansion, value);
    }

    public ExpansionSlotViewModel? SelectedSlot
    {
        get => _selectedSlot;
        set => SetProperty(ref _selectedSlot, value);
    }

    public bool IsSlotSelectionVisible
    {
        get => _isSlotSelectionVisible;
        set
        {
            if (SetProperty(ref _isSlotSelectionVisible, value))
            {
                OnPropertyChanged(nameof(IsExpansionSelectionVisible));
            }
        }
    }

    public bool IsExpansionSelectionVisible => !IsSlotSelectionVisible;
}
