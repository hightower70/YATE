using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.MultiCart;

public partial class MultiCartSetupPage : AvaloniaSetupPageBase
{
    public MultiCartSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not MultiCartSetupViewModel)
        {
            var viewModel = MultiCartSetupViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is MultiCartSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseRom1FileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MultiCartSetupViewModel viewModel && await BrowseRomFile("Select MultiCart ROM1") is { } fileName)
        {
            viewModel.ROM1FileName = fileName;
        }
    }

    private async void OnBrowseRom2FileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MultiCartSetupViewModel viewModel && await BrowseRomFile("Select MultiCart ROM2") is { } fileName)
        {
            viewModel.ROM2FileName = fileName;
        }
    }

    private async Task<string?> BrowseRomFile(string title)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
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
