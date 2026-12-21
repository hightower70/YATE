using Avalonia.Input;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Debugging;

public partial class BreakpointsPane : DebugPaneView
{
    public BreakpointsPane()
    {
        InitializeComponent();
        LogScroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta.Y != 0)
            {
                LogScroll.ScrollToEnd();
            }
        };
    }

    private BreakpointsPaneViewModel? ViewModel => DataContext as BreakpointsPaneViewModel;

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => ViewModel?.ShowSelected();

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            ViewModel?.Remove();
            e.Handled = true;
        }
    }

    private void OnAddClick(object? sender, RoutedEventArgs e) => ViewModel?.Add();
    private void OnChangeClick(object? sender, RoutedEventArgs e) => ViewModel?.Change();
    private void OnRemoveClick(object? sender, RoutedEventArgs e) => ViewModel?.Remove();
    private void OnRemoveAllClick(object? sender, RoutedEventArgs e) => ViewModel?.RemoveAll();
    private void OnClearLogClick(object? sender, RoutedEventArgs e) => ViewModel?.ClearLog();
}
