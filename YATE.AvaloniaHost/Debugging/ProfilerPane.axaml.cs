using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace YATE.AvaloniaHost.Debugging;

public partial class ProfilerPane : DebugPaneView
{
    public ProfilerPane()
    {
        InitializeComponent();
    }

    private ProfilerPaneViewModel? ViewModel => DataContext as ProfilerPaneViewModel;

    private void OnClearClick(object? sender, RoutedEventArgs e) => ViewModel?.Clear();

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || ViewModel is not { } viewModel)
        {
            return;
        }

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the measured times",
            DefaultExtension = "csv",
            SuggestedFileName = "profile.csv",
            FileTypeChoices = new List<FilePickerFileType> { new("Table (CSV)") { Patterns = ["*.csv"] } }
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            viewModel.SaveCsv(path);
        }
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is ProfilerItem item)
        {
            ViewModel?.Show(item);
        }
    }

    private void OnCallDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as ListBox)?.SelectedItem is ProfilerCallItem call && ViewModel is { } viewModel)
        {
            viewModel.ShowRoutine(call);
            if (viewModel.SelectedItem is { } item)
            {
                List.ScrollIntoView(item);
            }
        }
    }
}
