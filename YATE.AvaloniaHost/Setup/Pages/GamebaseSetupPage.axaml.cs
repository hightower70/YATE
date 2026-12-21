using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using YATE.AvaloniaExpansion;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Setup.Pages;

public partial class GamebaseSetupPage : AvaloniaSetupPageBase
{
    private readonly AvaloniaWindowPlacementSettings _settings;

    public GamebaseSetupPage()
    {
        _settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        InitializeComponent();
    }

    public override void OnSetupPageActivating(AvaloniaSetupPageContext context)
    {
        if (DataContext is not GamebaseSetupViewModel)
        {
            DataContext = GamebaseSetupViewModel.FromSettings(_settings.LoadGamebaseSettings());
        }
    }

    public override void OnSetupPageDeactivating(AvaloniaSetupPageContext context)
    {
        if (context.CommitChanges && DataContext is GamebaseSetupViewModel viewModel)
        {
            _settings.SaveGamebaseSettings(viewModel.ToSettings());
        }
    }

    private async void OnBrowseRootFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not GamebaseSetupViewModel viewModel)
        {
            return;
        }

        string? folderName = await BrowseFolder();
        if (!string.IsNullOrEmpty(folderName))
        {
            viewModel.SetRootFolder(folderName);
        }
    }

    private async void OnBrowseDatabaseFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not GamebaseSetupViewModel viewModel)
        {
            return;
        }

        string? fileName = await BrowseDatabaseFile();
        if (!string.IsNullOrEmpty(fileName))
        {
            viewModel.SetDatabaseFile(fileName);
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
            Title = "Select GameBase Folder",
            AllowMultiple = false
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> BrowseDatabaseFile()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return null;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select GameBase MDB",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("GameBase database")
                {
                    Patterns = ["*.mdb", "*.MDB"]
                },
                FilePickerFileTypes.All
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
