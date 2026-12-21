using System;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Debugging;

public partial class SymbolsPane : DebugPaneView
{
    public SymbolsPane()
    {
        InitializeComponent();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => ForSelected((viewModel, item) => viewModel.ShowCode(item));
    private void OnShowCodeClick(object? sender, RoutedEventArgs e) => ForSelected((viewModel, item) => viewModel.ShowCode(item));
    private void OnShowMemoryClick(object? sender, RoutedEventArgs e) => ForSelected((viewModel, item) => viewModel.ShowMemory(item));

    private void ForSelected(Action<SymbolsPaneViewModel, SymbolItem> action)
    {
        if (DataContext is SymbolsPaneViewModel viewModel && List.SelectedItem is SymbolItem item)
        {
            action(viewModel, item);
        }
    }
}
