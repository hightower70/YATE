using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.NanoSD;

/// <summary>
/// Plain configuration snapshot handed to the runtime card.
/// </summary>
internal sealed class NanoSDCardConfig
{
    public string RomFileName { get; init; } = string.Empty;
    public string FilesystemFolder { get; init; } = string.Empty;
    public bool MenuStatus { get; init; } = true;
    public int SortMode { get; init; }
}

public sealed class NanoSDSetupViewModel : INotifyPropertyChanged
{
    public const string RomFileNameSettingName = "ROMFileName";
    public const string FilesystemFolderSettingName = "FilesystemFolder";
    public const string MenuStatusSettingName = "MenuStatus";
    public const string SortModeSettingName = "SortMode";

    private string _romFileName = string.Empty;
    private string _filesystemFolder = string.Empty;
    private bool _menuStatus = true;
    private int _sortMode;

    public string ROMFileName
    {
        get => _romFileName;
        set => SetField(ref _romFileName, value);
    }

    public string FilesystemFolder
    {
        get => _filesystemFolder;
        set => SetField(ref _filesystemFolder, value);
    }

    public bool MenuStatus
    {
        get => _menuStatus;
        set => SetField(ref _menuStatus, value);
    }

    public int SortMode
    {
        get => _sortMode;
        set => SetField(ref _sortMode, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static NanoSDSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        return new NanoSDSetupViewModel
        {
            _romFileName = ReadString(settings, RomFileNameSettingName),
            _filesystemFolder = ReadString(settings, FilesystemFolderSettingName),
            _menuStatus = ReadBool(settings, MenuStatusSettingName, true),
            _sortMode = ReadInt(settings, SortModeSettingName, 0)
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[RomFileNameSettingName] = ROMFileName;
        settings[FilesystemFolderSettingName] = FilesystemFolder;
        settings[MenuStatusSettingName] = MenuStatus ? "1" : "0";
        settings[SortModeSettingName] = SortMode.ToString();
    }

    internal NanoSDCardConfig ToCardConfig()
    {
        return new NanoSDCardConfig
        {
            RomFileName = ROMFileName,
            FilesystemFolder = FilesystemFolder,
            MenuStatus = MenuStatus,
            SortMode = SortMode
        };
    }

    public void SetRomFileName(string fileName)
    {
        ROMFileName = fileName;
    }

    public void SetFilesystemFolder(string folder)
    {
        FilesystemFolder = folder;
    }

    private static int ReadInt(IDictionary<string, string> settings, string key, int defaultValue)
    {
        return settings.TryGetValue(key, out string? value) && int.TryParse(value, out int result) ? result : defaultValue;
    }

    private static bool ReadBool(IDictionary<string, string> settings, string key, bool defaultValue)
    {
        if (!settings.TryGetValue(key, out string? value) || string.IsNullOrEmpty(value))
        {
            return defaultValue;
        }

        return value is "1" or "true" or "True";
    }

    private static string ReadString(IDictionary<string, string> settings, string key)
    {
        return settings.TryGetValue(key, out string? value) ? value ?? string.Empty : string.Empty;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}
