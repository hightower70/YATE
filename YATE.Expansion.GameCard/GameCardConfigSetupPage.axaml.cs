using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.GameCard;

public partial class GameCardConfigSetupPage : AvaloniaSetupPageBase
{
    public GameCardConfigSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not GameCardConfigSetupViewModel)
        {
            var viewModel = GameCardConfigSetupViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is GameCardConfigSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseRomFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GameCardConfigSetupViewModel viewModel && await BrowseRomFile() is { } fileName)
        {
            viewModel.ROMFileName = fileName;
        }
    }

    private async Task<string?> BrowseRomFile()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Game Card ROM File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Binary ROM") { Patterns = ["*.bin", "*.rom", "*.BIN", "*.ROM"] },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
