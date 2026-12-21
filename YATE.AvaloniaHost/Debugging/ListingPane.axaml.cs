using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace YATE.AvaloniaHost.Debugging;

public partial class ListingPane : CodePaneView
{
    public ListingPane()
    {
        InitializeComponent();
    }

    protected override CodeView CodeRows => Code;
    protected override TextBox GoToInput => GoToBox;

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || ViewModel is not ListingPaneViewModel viewModel)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open listing",
            FileTypeFilter = [new FilePickerFileType("Listing") { Patterns = ["*.lst"] }, FilePickerFileTypes.All]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            viewModel.Open(path);
        }
    }
}
