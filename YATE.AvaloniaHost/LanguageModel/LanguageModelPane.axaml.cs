using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaHost.Debugging;

namespace YATE.AvaloniaHost.LanguageModel;

public partial class LanguageModelPane : DebugPaneView
{
    public LanguageModelPane()
    {
        InitializeComponent();
    }

    private LanguageModelPaneViewModel? ViewModel => DataContext as LanguageModelPaneViewModel;

    protected override void Connect(DebugPaneViewModel viewModel) =>
        ((LanguageModelPaneViewModel)viewModel).Calls.CollectionChanged += OnCallsChanged;

    protected override void Disconnect(DebugPaneViewModel viewModel) =>
        ((LanguageModelPaneViewModel)viewModel).Calls.CollectionChanged -= OnCallsChanged;

    /// <summary>Follows the newest call, unless the user looks at an older one.</summary>
    private void OnCallsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && ViewModel is { SelectedCall: null } viewModel)
        {
            List.ScrollIntoView(viewModel.Calls.Count - 1);
        }
    }

    private async void OnSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && sender is CheckBox box)
        {
            await viewModel.SetOnAsync(box.IsChecked == true);
            box.SetCurrentValue(CheckBox.IsCheckedProperty, viewModel.IsOn); // it may have failed
        }
    }

    private void OnPauseClick(object? sender, RoutedEventArgs e) => ViewModel?.TogglePause();
    private void OnNewTokenClick(object? sender, RoutedEventArgs e) => ViewModel?.RenewToken();
    private void OnClearClick(object? sender, RoutedEventArgs e) => ViewModel?.Calls.Clear();
    private void OnCopyCommandClick(object? sender, RoutedEventArgs e) => _ = CopyAsync("Command", ViewModel?.Command);
    private void OnCopyJsonClick(object? sender, RoutedEventArgs e) => _ = CopyAsync("JSON", ViewModel?.Json);

    private async Task CopyAsync(string what, string? text)
    {
        if (text is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            ViewModel?.ReportCopied(what);
        }
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Folder for the language model" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder && ViewModel is { } viewModel)
        {
            viewModel.Folder = folder;
        }
    }
}
