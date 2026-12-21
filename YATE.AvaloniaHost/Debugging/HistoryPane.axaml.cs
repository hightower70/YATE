using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Debugging;

public partial class HistoryPane : DebugPaneView
{
    public HistoryPane()
    {
        InitializeComponent();
        List.PropertyChanged += OnListPropertyChanged;
    }

    /// <summary>Follows the newest entry, unless the user has selected one to look at.</summary>
    private void OnListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ItemsControl.ItemsSourceProperty && List.ItemCount > 0 && List.SelectedItem is null)
        {
            List.ScrollIntoView(List.ItemCount - 1);
        }
    }


    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is HistoryItem item)
        {
            (DataContext as HistoryPaneViewModel)?.Show(item);
        }
    }
}
