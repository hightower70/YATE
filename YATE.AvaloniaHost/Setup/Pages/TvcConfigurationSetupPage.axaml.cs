using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.ViewModels;
using YATE.AvaloniaExpansion;

namespace YATE.AvaloniaHost.Setup.Pages;

public partial class TvcConfigurationSetupPage : AvaloniaSetupPageBase
{
    private readonly AvaloniaWindowPlacementSettings _settings;

    public TvcConfigurationSetupPage()
    {
        _settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not TvcConfigurationSetupViewModel)
        {
            DataContext = TvcConfigurationSetupViewModel.FromSettings(_settings.LoadTvcConfiguration());
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (context.CommitChanges && DataContext is TvcConfigurationSetupViewModel viewModel)
        {
            AvaloniaTvcConfigurationSettings previous = _settings.LoadTvcConfiguration();
            AvaloniaTvcConfigurationSettings updated = viewModel.ToSettings();
            _settings.SaveTvcConfiguration(updated);
            // Fast boot only matters at the next cold start, so changing it alone does not need one.
            if (!(previous with { FastBoot = updated.FastBoot }).Equals(updated))
            {
                context.RestartRequired = true;
            }
        }
    }

    private async void OnBrowseSystemRomClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TvcConfigurationSetupViewModel viewModel)
        {
            string? fileName = await BrowseRomFile();
            if (!string.IsNullOrEmpty(fileName))
            {
                viewModel.RomPath = fileName;
            }
        }
    }

    private async void OnBrowseExtensionRomClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TvcConfigurationSetupViewModel viewModel)
        {
            string? fileName = await BrowseRomFile();
            if (!string.IsNullOrEmpty(fileName))
            {
                viewModel.ExtRomPath = fileName;
            }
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
            Title = "Select TVC ROM",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("ROM files")
                {
                    Patterns = ["*.bin", "*.BIN", "*.rom", "*.ROM"]
                },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
