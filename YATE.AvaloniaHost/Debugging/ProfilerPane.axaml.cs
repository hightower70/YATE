using Avalonia.Input;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Debugging;

public partial class ProfilerPane : DebugPaneView
{
    public ProfilerPane()
    {
        InitializeComponent();
    }

    private void OnClearClick(object? sender, RoutedEventArgs e) => (DataContext as ProfilerPaneViewModel)?.Clear();

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is ProfilerItem item)
        {
            (DataContext as ProfilerPaneViewModel)?.Show(item);
        }
    }
}
