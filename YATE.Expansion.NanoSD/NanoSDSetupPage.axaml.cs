using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.NanoSD;

public partial class NanoSDSetupPage : AvaloniaSetupPageBase
{
    public NanoSDSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not NanoSDSetupViewModel)
        {
            var viewModel = NanoSDSetupViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is NanoSDSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not NanoSDSetupViewModel viewModel)
        {
            return;
        }

        string? folder = await BrowseFolder();
        if (!string.IsNullOrEmpty(folder))
        {
            viewModel.SetFilesystemFolder(folder);
        }
    }

    private async void OnBrowseRomFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not NanoSDSetupViewModel viewModel)
        {
            return;
        }

        string? fileName = await BrowseRomFile();
        if (!string.IsNullOrEmpty(fileName))
        {
            viewModel.SetRomFileName(fileName);
        }
    }

    private async Task<string?> BrowseFolder()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select NanoSD root folder",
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
            Title = "Select NanoSD ROM",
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
