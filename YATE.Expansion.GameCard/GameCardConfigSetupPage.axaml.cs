using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.GameCard;

public partial class GameCardConfigSetupPage : AvaloniaSetupPageBase
{
    private IDictionary<string, string>? _originalSettings;

    public GameCardConfigSetupPage()
    {
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        _originalSettings = new Dictionary<string, string>(context.ModuleSettings, StringComparer.OrdinalIgnoreCase);
        if (DataContext is not GameCardConfigSetupViewModel)
        {
            DataContext = GameCardConfigSetupViewModel.FromSettings(context.ModuleSettings);
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is GameCardConfigSetupViewModel viewModel)
        {
            viewModel.Save(context.ModuleSettings);
            if (_originalSettings is not null && HasSettingsChanged(_originalSettings, context.ModuleSettings))
            {
                context.RestartRequired = true;
            }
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

    private static bool HasSettingsChanged(IDictionary<string, string> original, IDictionary<string, string> updated)
    {
        if (original.Count != updated.Count)
        {
            return true;
        }

        foreach (KeyValuePair<string, string> property in original)
        {
            if (!updated.TryGetValue(property.Key, out string? updatedValue) ||
                !string.Equals(property.Value, updatedValue, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
