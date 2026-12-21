using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.KiloCart;

public partial class KiloCartSetupPage : AvaloniaSetupPageBase
{
    public KiloCartSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not KiloCartSetupViewModel)
        {
            DataContext = KiloCartSetupViewModel.FromSettings(context.ModuleSettings);
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is KiloCartSetupViewModel viewModel)
        {
            viewModel.Save(context.ModuleSettings);
        }
    }

    private async void OnBrowseRomFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not KiloCartSetupViewModel viewModel)
        {
            return;
        }

        string? fileName = await BrowseRomFile();
        if (!string.IsNullOrEmpty(fileName))
        {
            viewModel.SetRomFileName(fileName);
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
            Title = "Select KiloCart ROM",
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
