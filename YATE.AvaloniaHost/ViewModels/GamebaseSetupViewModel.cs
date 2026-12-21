using System.IO;
using System.Linq;
using YATE.AvaloniaHost.Configuration;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class GamebaseSetupViewModel : ViewModelBase
{
    private string _rootFolder = string.Empty;
    private string _databaseFile = string.Empty;
    private bool _autostart = true;

    public string RootFolder
    {
        get => _rootFolder;
        set
        {
            if (SetProperty(ref _rootFolder, value))
            {
                ResolveDatabaseFileFromRoot();
            }
        }
    }

    public string DatabaseFile
    {
        get => _databaseFile;
        set
        {
            if (SetProperty(ref _databaseFile, value))
            {
                ResolveRootFolderFromDatabaseFile();
            }
        }
    }

    public bool Autostart
    {
        get => _autostart;
        set => SetProperty(ref _autostart, value);
    }

    public static GamebaseSetupViewModel FromSettings(AvaloniaGamebaseSettings settings)
    {
        return new GamebaseSetupViewModel
        {
            _rootFolder = settings.RootFolder,
            _databaseFile = settings.DatabaseFile,
            _autostart = settings.Autostart
        };
    }

    public AvaloniaGamebaseSettings ToSettings()
    {
        return new AvaloniaGamebaseSettings(
            RootFolder,
            DatabaseFile,
            Autostart);
    }

    public void SetRootFolder(string rootFolder)
    {
        RootFolder = rootFolder;
    }

    public void SetDatabaseFile(string databaseFile)
    {
        DatabaseFile = databaseFile;
    }

    private void ResolveDatabaseFileFromRoot()
    {
        if (string.IsNullOrWhiteSpace(_rootFolder) || !Directory.Exists(_rootFolder))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_databaseFile) &&
            File.Exists(_databaseFile) &&
            string.Equals(Path.GetDirectoryName(_databaseFile), _rootFolder, System.StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? databaseFile = Directory
            .EnumerateFiles(_rootFolder, "*.mdb", SearchOption.TopDirectoryOnly)
            .OrderBy(fileName => fileName)
            .FirstOrDefault();

        if (!string.IsNullOrEmpty(databaseFile))
        {
            _databaseFile = databaseFile;
            OnPropertyChanged(nameof(DatabaseFile));
        }
    }

    private void ResolveRootFolderFromDatabaseFile()
    {
        if (string.IsNullOrWhiteSpace(_databaseFile))
        {
            return;
        }

        string? rootFolder = Path.GetDirectoryName(_databaseFile);
        if (!string.IsNullOrEmpty(rootFolder) && !string.Equals(_rootFolder, rootFolder, System.StringComparison.OrdinalIgnoreCase))
        {
            _rootFolder = rootFolder;
            OnPropertyChanged(nameof(RootFolder));
        }
    }
}
