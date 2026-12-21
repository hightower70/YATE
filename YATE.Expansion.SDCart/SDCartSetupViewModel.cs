using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.SDCart;

public sealed class SDCartSetupViewModel : INotifyPropertyChanged
{
    private string _filesystemFolder = string.Empty;

    public string FilesystemFolder
    {
        get => _filesystemFolder;
        set
        {
            if (_filesystemFolder == value)
            {
                return;
            }

            _filesystemFolder = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static SDCartSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        settings.TryGetValue(SDCartExpansion.FilesystemFolderSettingName, out string? filesystemFolder);
        return new SDCartSetupViewModel
        {
            _filesystemFolder = filesystemFolder ?? string.Empty
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[SDCartExpansion.FilesystemFolderSettingName] = FilesystemFolder;
    }

    public void SetFilesystemFolder(string folder)
    {
        FilesystemFolder = folder;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
