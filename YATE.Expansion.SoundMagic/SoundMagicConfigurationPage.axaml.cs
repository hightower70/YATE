using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SoundMagic;

public partial class SoundMagicConfigurationPage : AvaloniaSetupPageBase
{
    public SoundMagicConfigurationPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not SoundMagicConfigurationViewModel)
        {
            var viewModel = SoundMagicConfigurationViewModel.FromSettings(context.ModuleSettings);
            viewModel.Save(context.ModuleSettings); // with the default values, to see later what the user changes
            DataContext = viewModel;
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is SoundMagicConfigurationViewModel viewModel)
        {
            SaveSettings(context, viewModel.Save);
        }
    }

    private async void OnBrowseRomFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SoundMagicConfigurationViewModel viewModel && await BrowseRomFile() is { } fileName)
        {
            viewModel.RomFileName = fileName;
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
            Title = "Select SoundMagic ROM File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("ROM/Binary") { Patterns = ["*.bin", "*.rom", "*.BIN", "*.ROM"] },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
