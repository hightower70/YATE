using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.HBF;

public partial class HbfSetupPage : AvaloniaSetupPageBase
{
    public HbfSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not HbfSetupViewModel)
        {
            var viewModel = HbfSetupViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is HbfSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseRomFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HbfSetupViewModel viewModel)
        {
            return;
        }

        string? fileName = await BrowseFile("Select HBF ROM", ["*.bin", "*.rom", "*.BIN", "*.ROM"]);
        if (!string.IsNullOrEmpty(fileName))
        {
            viewModel.SetRomFileName(fileName);
        }
    }

    private async void OnBrowseDiskImageClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string driveText } ||
            !int.TryParse(driveText, out int driveIndex) ||
            DataContext is not HbfSetupViewModel viewModel)
        {
            return;
        }

        string? fileName = viewModel.IsFolderBrowseMode(driveIndex)
            ? await BrowseFolder("Select virtual disk source folder")
            : await BrowseFile("Select floppy disk image", ["*.img", "*.dsk", "*.bin", "*.IMG", "*.DSK", "*.BIN"]);
        if (!string.IsNullOrEmpty(fileName))
        {
            viewModel.SetImageFile(driveIndex, fileName);
        }
    }

    private async Task<string?> BrowseFile(string title, string[] patterns)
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
                new FilePickerFileType(title)
                {
                    Patterns = patterns
                },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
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
}
