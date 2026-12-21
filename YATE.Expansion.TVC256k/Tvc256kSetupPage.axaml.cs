using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.TVC256k;

public partial class Tvc256kSetupPage : AvaloniaSetupPageBase
{
    public Tvc256kSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not Tvc256kSetupViewModel)
        {
            var viewModel = Tvc256kSetupViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is Tvc256kSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseRomFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Tvc256kSetupViewModel viewModel)
        {
            return;
        }

        string? fileName = await BrowseRomFile();
        if (!string.IsNullOrEmpty(fileName))
        {
            viewModel.SetRomFileName(fileName);
        }
    }

    private async void OnBrowseUsbFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Tvc256kSetupViewModel viewModel)
        {
            return;
        }

        string? folder = await BrowseFolder("Select USB drive folder");
        if (!string.IsNullOrEmpty(folder))
        {
            viewModel.SetUsbFolder(folder);
        }
    }

    private async void OnBrowseFlashFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not Tvc256kSetupViewModel viewModel)
        {
            return;
        }

        string? folder = await BrowseFolder("Select flash drive folder");
        if (!string.IsNullOrEmpty(folder))
        {
            viewModel.SetFlashFolder(folder);
        }
    }

    private async Task<string?> BrowseFolder(string title)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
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
            Title = "Select TVC256k++ IO ROM",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Binary ROM")
                {
                    Patterns = ["*.bin", "*.rom", "*.BIN", "*.ROM"]
                },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
