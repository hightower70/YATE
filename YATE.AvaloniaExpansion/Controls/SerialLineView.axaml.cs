using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.Core.Emulation.Serial;

namespace YATE.AvaloniaExpansion.Controls;

/// <summary>What goes over one serial line: text and files for the TVC, what it sent, and a capture file.</summary>
public partial class SerialLineView : UserControl
{
    private SerialLine? _line;
    private string? _setupError;
    private string? _fileError;
    private long _shownSentCount = -1;

    public SerialLineView()
    {
        InitializeComponent();
    }

    /// <summary>Shows this line as it is now. The owner calls it again and again.</summary>
    /// <param name="error">Why the line's peer could not be set up, or null.</param>
    public void Show(SerialLine? line, string? error)
    {
        bool isAtEnd = SentTextBox.CaretIndex >= (SentTextBox.Text?.Length ?? 0);
        if (_line != line)
        {
            _line = line;
            _fileError = null;
            _shownSentCount = -1;
            isAtEnd = true;
        }

        _setupError = error;
        IsVisible = line is not null;
        if (line is null)
        {
            return;
        }

        string? message = _fileError ?? _setupError;
        LineTextBlock.Text = "Cable: " + line.Describe() + (message is null ? "." : ". " + message);
        CaptureTextBlock.Text = line.CapturePath is { } path ? $"Captured to {path}" : "Not captured to a file.";
        CaptureButton.Content = line.CapturePath is null ? "Capture to a file..." : "Stop capturing";
        if (line.SentCount != _shownSentCount)
        {
            _shownSentCount = line.SentCount;
            SentTextBox.Text = SerialText.Show(line.Kept);
            if (isAtEnd)
            {
                SentTextBox.CaretIndex = SentTextBox.Text.Length;
            }
        }
    }

    private void OnSendTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SendText("\r");
            e.Handled = true;
        }
    }

    private void OnSendTextClick(object? sender, RoutedEventArgs e) => SendText(string.Empty);

    private void SendText(string ending)
    {
        if (_line is { } line)
        {
            line.Queue(SerialText.Parse(SendTextBox.Text + ending));
            SendTextBox.Text = string.Empty;
        }
    }

    private async void OnSendFileClick(object? sender, RoutedEventArgs e)
    {
        if (_line is not { } line || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Send a file to the TVC" });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            UseFile(() => line.QueueFile(path));
        }
    }

    private async void OnCaptureClick(object? sender, RoutedEventArgs e)
    {
        if (_line is not { } line || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        if (line.CapturePath is not null)
        {
            line.SetCapture(null);
            Show(_line, _setupError);
            return;
        }

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Capture what the TVC sends (appended)",
            SuggestedFileName = "serial.bin",
            ShowOverwritePrompt = false
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            UseFile(() => line.SetCapture(path));
        }
    }

    private void UseFile(Action action)
    {
        _fileError = null;
        try
        {
            action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _fileError = exception.Message;
        }

        Show(_line, _setupError);
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _line?.ClearKept();
        _shownSentCount = -1;
        Show(_line, _setupError);
    }
}
