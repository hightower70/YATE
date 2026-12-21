using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SDDual;

public partial class SDDualSetupPage : AvaloniaSetupPageBase
{
    public SDDualSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not SDDualSetupViewModel)
        {
            var viewModel = SDDualSetupViewModel.FromSettings(new Dictionary<string, string>(context.ModuleSettings));
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is SDDualSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseRomClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SDDualSetupViewModel viewModel &&
            await BrowseFile("Select the ROM of the SD Dual", ["*.bin", "*.rom", "*.BIN", "*.ROM"]) is { Length: > 0 } fileName)
        {
            viewModel.RomFileName = fileName;
        }
    }

    private async void OnBrowseCardClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SdSocketViewModel socket } &&
            await (socket.IsFolder ? BrowseFolder() : BrowseFile("Select a card image", SDDualExpansion.ImagePatterns)) is { Length: > 0 } path)
        {
            socket.Path = path;
        }
    }

    private async Task<string?> BrowseFile(string title, string[] patterns)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return null;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = [new FilePickerFileType(title) { Patterns = patterns }, FilePickerFileTypes.All]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> BrowseFolder()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return null;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select the folder for the card"
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
