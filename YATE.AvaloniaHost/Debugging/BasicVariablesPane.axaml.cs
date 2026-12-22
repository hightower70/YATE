using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Debugging;

public partial class BasicVariablesPane : DebugPaneView
{
    public BasicVariablesPane()
    {
        InitializeComponent();
    }

    private BasicVariablesPaneViewModel? ViewModel => DataContext as BasicVariablesPaneViewModel;

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.Add();
            e.Handled = true;
        }
    }

    private void OnWatchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            RemoveSelected();
            e.Handled = true;
        }
    }

    private void OnVariableDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (VariableList.SelectedItem is BasicVariableItem item)
        {
            ViewModel?.Watch(item);
        }
    }

    private void OnAddClick(object? sender, RoutedEventArgs e) => ViewModel?.Add();
    private void OnRemoveClick(object? sender, RoutedEventArgs e) => RemoveSelected();

    private void RemoveSelected() => ViewModel?.Remove(WatchList.SelectedItems?.OfType<BasicVariableItem>() ?? []);
}
