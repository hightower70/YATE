using Avalonia.Input;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Commands;

namespace YATE.AvaloniaHost.Debugging;

public partial class VideoMemoryPane : DebugPaneView
{
    public VideoMemoryPane()
    {
        InitializeComponent();
    }

    private VideoMemoryPaneViewModel? ViewModel => DataContext as VideoMemoryPaneViewModel;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Shortcuts.Current.FindCommand(e) == ShortcutMap.GoTo)
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private void OnAddressKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.GoTo(AddressBox.Text ?? string.Empty);
            e.Handled = true;
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e) =>
        ViewModel?.Hover(PictureView.GetByteAt(e.GetPosition(PictureView)));

    private void OnPointerExited(object? sender, PointerEventArgs e) => ViewModel?.Hover(null);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e) =>
        ViewModel?.Select(PictureView.GetByteAt(e.GetPosition(PictureView)));

    private void OnShowMemory(object? sender, RoutedEventArgs e) => ViewModel?.ShowSelectedInMemory();
    private void OnStopAtWrite(object? sender, RoutedEventArgs e) => ViewModel?.StopAtWriteToSelected();
}
