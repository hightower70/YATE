using Avalonia.Controls;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Debugging;

namespace YATE.AvaloniaHost.RemoteDebugging;

public partial class RemoteDebugPane : DebugPaneView
{
    public RemoteDebugPane()
    {
        InitializeComponent();
    }

    private async void OnSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: RemoteServerItem server } box)
        {
            await server.SetOnAsync(box.IsChecked == true);
            box.SetCurrentValue(CheckBox.IsCheckedProperty, server.IsOn); // it may have failed
        }
    }
}
