using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using YATE.Core.Emulation.Serial;

namespace YATE.Expansion.HBS;

public partial class HbsStatusPane : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public HbsStatusPane()
    {
        InitializeComponent();
        DataContext = new HbsStatusPaneViewModel();

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _refreshTimer.Tick += OnRefreshTick;
    }

    private HbsStatusPaneViewModel? ViewModel => DataContext as HbsStatusPaneViewModel;

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel?.Refresh();
        _refreshTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        bool isAtEnd = SentTextBox.CaretIndex >= (SentTextBox.Text?.Length ?? 0);
        string? before = ViewModel?.SentText;
        ViewModel?.Refresh();
        if (isAtEnd && !ReferenceEquals(before, ViewModel?.SentText))
        {
            SentTextBox.CaretIndex = SentTextBox.Text?.Length ?? 0;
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
        if (HbsSerialLineStore.Line is not { } line || ViewModel is not { } viewModel)
        {
            return;
        }

        line.Queue(HbsStatusPaneViewModel.ParseText(viewModel.TextToSend + ending));
        viewModel.TextToSend = string.Empty;
    }

    private async void OnSendFileClick(object? sender, RoutedEventArgs e)
    {
        if (HbsSerialLineStore.Line is not { } line || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Send a file to the TVC" });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            line.QueueFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            HbsSerialLineStore.Error = exception.Message;
        }
    }

    private async void OnCaptureClick(object? sender, RoutedEventArgs e)
    {
        if (HbsSerialLineStore.Line is not { } line || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        if (line.CapturePath is not null)
        {
            line.SetCapture(null);
            ViewModel?.Refresh();
            return;
        }

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Capture what the TVC sends (appended)",
            SuggestedFileName = "serial.bin",
            ShowOverwritePrompt = false
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            line.SetCapture(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            HbsSerialLineStore.Error = exception.Message;
        }

        ViewModel?.Refresh();
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        HbsSerialLineStore.Line?.ClearKept();
        ViewModel?.ForgetShownText();
        ViewModel?.Refresh();
    }
}
