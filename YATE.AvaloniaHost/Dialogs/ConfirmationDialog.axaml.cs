using Avalonia.Controls;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Dialogs;

public partial class ConfirmationDialog : Window
{
    public ConfirmationDialog()
    {
        Message = string.Empty;
        ConfirmText = "OK";
        CancelText = "Cancel";
        InitializeComponent();
        DataContext = this;
    }

    public ConfirmationDialog(string title, string message, string confirmText = "OK", string cancelText = "Cancel")
    {
        Message = message;
        ConfirmText = confirmText;
        CancelText = cancelText;
        InitializeComponent();
        Title = title;
        DataContext = this;
    }

    public string Message { get; }
    public string ConfirmText { get; }
    public string CancelText { get; }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }
}
