using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using YATE.AvaloniaExpansion;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Setup;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Dialogs;

public partial class AddExpansionDialog : Window
{
    public AddExpansionDialog()
        : this(Array.Empty<AvaloniaExpansionPluginDescriptor>(), AvaloniaExpansionSettings.Default)
    {
    }

    public AddExpansionDialog(
        IEnumerable<AvaloniaExpansionPluginDescriptor> availableExpansions,
        AvaloniaExpansionSettings settings)
    {
        InitializeComponent();
        DataContext = new AddExpansionDialogViewModel(availableExpansions, settings);
    }

    public AvaloniaExpansionPluginDescriptor? SelectedExpansion { get; private set; }
    public int SelectedSlotIndex { get; private set; } = -1;

    private void OnExpansionAddClick(object? sender, RoutedEventArgs e)
    {
        ExpansionSelected();
    }

    private void OnExpansionListDoubleTapped(object? sender, TappedEventArgs e)
    {
        ExpansionSelected();
    }

    private void ExpansionSelected()
    {
        if (DataContext is not AddExpansionDialogViewModel viewModel ||
            viewModel.SelectedExpansion is null)
        {
            return;
        }

        SelectedExpansion = viewModel.SelectedExpansion;
        if (SelectedExpansion.Kind == AvaloniaTvcExpansionKind.Card)
        {
            viewModel.IsSlotSelectionVisible = true;
            return;
        }

        Close(true);
    }

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AddExpansionDialogViewModel viewModel)
        {
            viewModel.IsSlotSelectionVisible = false;
        }
    }

    private void OnSlotSelectClick(object? sender, RoutedEventArgs e)
    {
        SlotSelected();
    }

    private void OnSlotListDoubleTapped(object? sender, TappedEventArgs e)
    {
        SlotSelected();
    }

    private void SlotSelected()
    {
        if (DataContext is not AddExpansionDialogViewModel viewModel ||
            viewModel.SelectedSlot is null)
        {
            return;
        }

        if (!viewModel.SelectedSlot.IsEmpty)
        {
            Console.Beep();
            return;
        }

        SelectedSlotIndex = viewModel.SelectedSlot.SlotIndex;
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }
}
