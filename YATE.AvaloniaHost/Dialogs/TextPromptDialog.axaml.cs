using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace YATE.AvaloniaHost.Dialogs;

/// <summary>A single-line text-input dialog (for naming new files/folders and renaming). Returns the
/// entered string on OK, or <c>null</c> on Cancel.</summary>
public partial class TextPromptDialog : Window
{
    public TextPromptDialog()
    {
        Prompt = string.Empty;
        Value = string.Empty;
        InitializeComponent();
        DataContext = this;
    }

    public TextPromptDialog(string title, string prompt, string initialValue = "")
    {
        Prompt = prompt;
        Value = initialValue;
        InitializeComponent();
        Title = title;
        DataContext = this;

        // Focus the box and pre-select the name (excluding extension) once shown.
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            InputBox.Focus();
            int dot = Value.LastIndexOf('.');
            InputBox.SelectionStart = 0;
            InputBox.SelectionEnd = dot > 0 ? dot : Value.Length;
        });
    }

    public string Prompt { get; }

    public string Value { get; set; }

    private void OnConfirmClick(object? sender, RoutedEventArgs e) =>
        Close(string.IsNullOrWhiteSpace(Value) ? null : Value.Trim());

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnConfirmClick(sender, e);
        }
        else if (e.Key == Key.Escape)
        {
            OnCancelClick(sender, e);
        }
    }
}
