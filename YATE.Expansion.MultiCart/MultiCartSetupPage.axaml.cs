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
        LanguageBox.ItemsSource = MultiCartImageBuilder.Languages.Select(language => language.Name).ToArray();
        LanguageBox.SelectedIndex = 0;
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

    // The programs in the order of their names, then where the image goes
    private async void OnNewImageClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MultiCartSetupViewModel viewModel || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        var programs = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Programs for the new MultiCart image",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("CAS files and cartridges") { Patterns = ["*.cas", "*.crt", "*.rom", "*.bin", "*.CAS", "*.CRT", "*.ROM", "*.BIN"] },
                FilePickerFileTypes.All
            ]
        });
        string[] paths = [.. programs.Select(file => file.TryGetLocalPath()).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];
        if (paths.Length == 0)
        {
            return;
        }

        IStorageFile? target = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the MultiCart image",
            DefaultExtension = "bin",
            SuggestedFileName = "multicart.bin",
            FileTypeChoices = [new FilePickerFileType("MultiCart image") { Patterns = ["*.bin"] }]
        });
        if (target?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            string language = MultiCartImageBuilder.Languages[Math.Max(LanguageBox.SelectedIndex, 0)].Code;
            byte[] image = MultiCartImageBuilder.Build(
                MultiCartImageBuilder.LoadFirmware(language), [.. paths.Select(MultiCartProgram.FromFile)]);
            File.WriteAllBytes(path, image);
            viewModel.ROM1FileName = path;
            viewModel.ROM2FileName = string.Empty;
            NewImageStatus.Text = $"{Path.GetFileName(path)}: {paths.Length} programs. It is ROM1 now.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            NewImageStatus.Text = exception.Message;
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
