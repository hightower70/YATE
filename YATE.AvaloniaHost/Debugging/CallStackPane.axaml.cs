using Avalonia.Input;

namespace YATE.AvaloniaHost.Debugging;

public partial class CallStackPane : DebugPaneView
{
    public CallStackPane()
    {
        InitializeComponent();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is CallStackItem item)
        {
            (DataContext as CallStackPaneViewModel)?.Show(item);
        }
    }
}
