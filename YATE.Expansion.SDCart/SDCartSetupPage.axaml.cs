using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SDCart;

public partial class SDCartSetupPage : AvaloniaSetupPageBase
{
    public SDCartSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not SDCartSetupViewModel)
        {
            var viewModel = SDCartSetupViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is SDCartSetupViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SDCartSetupViewModel viewModel)
        {
            return;
        }

        string? folder = await BrowseFolder();
        if (!string.IsNullOrEmpty(folder))
        {
            viewModel.SetFilesystemFolder(folder);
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
            Title = "Select SD Cart file system folder",
            AllowMultiple = false
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }
}
