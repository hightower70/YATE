using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.HBF;

public sealed class HbfSetupViewModel : INotifyPropertyChanged
{
    public const string RomTypeSettingName = "ROMType";
    public const string RomFileNameSettingName = "ROMFileName";
    public const string Drive1ModeSettingName = "Drive1.EmulationMode";
    public const string Drive1ImageSettingName = "Drive1.DiskImageFile";
    public const string Drive2ModeSettingName = "Drive2.EmulationMode";
    public const string Drive2ImageSettingName = "Drive2.DiskImageFile";
    public const string Drive3ModeSettingName = "Drive3.EmulationMode";
    public const string Drive3ImageSettingName = "Drive3.DiskImageFile";
    public const string Drive4ModeSettingName = "Drive4.EmulationMode";
    public const string Drive4ImageSettingName = "Drive4.DiskImageFile";

    private int _romType = 3;
    private string _romFileName = string.Empty;
    private int _drive1Mode;
    private string _drive1ImageFile = string.Empty;
    private int _drive2Mode;
    private string _drive2ImageFile = string.Empty;
    private int _drive3Mode;
    private string _drive3ImageFile = string.Empty;
    private int _drive4Mode;
    private string _drive4ImageFile = string.Empty;

    public string[] RomTypeList { get; } =
    [
        "Custom ROM file",
        "UPM",
        "VT-DOS 1.1",
        "VT-DOS 1.2"
    ];

    public string[] DriveModeList { get; } =
    [
        "No drive",
        "Disk image file",
        "UPM virtual folder",
        "VT-DOS virtual folder",
        "VT-DOS image editor",
        "UPM image editor"
    ];

    public int ROMType
    {
        get => _romType;
        set => SetField(ref _romType, value);
    }

    public string ROMFileName
    {
        get => _romFileName;
        set => SetField(ref _romFileName, value);
    }

    public int Drive1Mode
    {
        get => _drive1Mode;
        set => SetDriveMode(ref _drive1Mode, value, nameof(Drive1Mode), nameof(IsDrive1PathVisible), nameof(IsDrive1FolderPath));
    }

    public string Drive1ImageFile
    {
        get => _drive1ImageFile;
        set => SetField(ref _drive1ImageFile, value);
    }

    public int Drive2Mode
    {
        get => _drive2Mode;
        set => SetDriveMode(ref _drive2Mode, value, nameof(Drive2Mode), nameof(IsDrive2PathVisible), nameof(IsDrive2FolderPath));
    }

    public string Drive2ImageFile
    {
        get => _drive2ImageFile;
        set => SetField(ref _drive2ImageFile, value);
    }

    public int Drive3Mode
    {
        get => _drive3Mode;
        set => SetDriveMode(ref _drive3Mode, value, nameof(Drive3Mode), nameof(IsDrive3PathVisible), nameof(IsDrive3FolderPath));
    }

    public string Drive3ImageFile
    {
        get => _drive3ImageFile;
        set => SetField(ref _drive3ImageFile, value);
    }

    public int Drive4Mode
    {
        get => _drive4Mode;
        set => SetDriveMode(ref _drive4Mode, value, nameof(Drive4Mode), nameof(IsDrive4PathVisible), nameof(IsDrive4FolderPath));
    }

    public string Drive4ImageFile
    {
        get => _drive4ImageFile;
        set => SetField(ref _drive4ImageFile, value);
    }

    public bool IsDrive1PathVisible => IsPathVisible(Drive1Mode);
    public bool IsDrive2PathVisible => IsPathVisible(Drive2Mode);
    public bool IsDrive3PathVisible => IsPathVisible(Drive3Mode);
    public bool IsDrive4PathVisible => IsPathVisible(Drive4Mode);

    public bool IsDrive1FolderPath => IsVirtualFolderMode(Drive1Mode);
    public bool IsDrive2FolderPath => IsVirtualFolderMode(Drive2Mode);
    public bool IsDrive3FolderPath => IsVirtualFolderMode(Drive3Mode);
    public bool IsDrive4FolderPath => IsVirtualFolderMode(Drive4Mode);

    public event PropertyChangedEventHandler? PropertyChanged;

    public static HbfSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        return new HbfSetupViewModel
        {
            _romType = ReadInt(settings, RomTypeSettingName, 3),
            _romFileName = ReadString(settings, RomFileNameSettingName),
            _drive1Mode = ReadInt(settings, Drive1ModeSettingName, 0),
            _drive1ImageFile = ReadString(settings, Drive1ImageSettingName),
            _drive2Mode = ReadInt(settings, Drive2ModeSettingName, 0),
            _drive2ImageFile = ReadString(settings, Drive2ImageSettingName),
            _drive3Mode = ReadInt(settings, Drive3ModeSettingName, 0),
            _drive3ImageFile = ReadString(settings, Drive3ImageSettingName),
            _drive4Mode = ReadInt(settings, Drive4ModeSettingName, 0),
            _drive4ImageFile = ReadString(settings, Drive4ImageSettingName)
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[RomTypeSettingName] = ROMType.ToString();
        settings[RomFileNameSettingName] = ROMFileName;
        settings[Drive1ModeSettingName] = Drive1Mode.ToString();
        settings[Drive1ImageSettingName] = Drive1ImageFile;
        settings[Drive2ModeSettingName] = Drive2Mode.ToString();
        settings[Drive2ImageSettingName] = Drive2ImageFile;
        settings[Drive3ModeSettingName] = Drive3Mode.ToString();
        settings[Drive3ImageSettingName] = Drive3ImageFile;
        settings[Drive4ModeSettingName] = Drive4Mode.ToString();
        settings[Drive4ImageSettingName] = Drive4ImageFile;
    }

    public HbfCardSettings ToCardSettings()
    {
        var settings = new HbfCardSettings
        {
            ROMType = ROMType,
            ROMFileName = ROMFileName
        };

        settings.Drive1Settings.EmulationMode = Drive1Mode;
        settings.Drive1Settings.DiskImageFile = Drive1ImageFile;
        settings.Drive2Settings.EmulationMode = Drive2Mode;
        settings.Drive2Settings.DiskImageFile = Drive2ImageFile;
        settings.Drive3Settings.EmulationMode = Drive3Mode;
        settings.Drive3Settings.DiskImageFile = Drive3ImageFile;
        settings.Drive4Settings.EmulationMode = Drive4Mode;
        settings.Drive4Settings.DiskImageFile = Drive4ImageFile;

        return settings;
    }

    public void SetImageFile(int driveIndex, string fileName)
    {
        switch (driveIndex)
        {
            case 1:
                Drive1ImageFile = fileName;
                break;
            case 2:
                Drive2ImageFile = fileName;
                break;
            case 3:
                Drive3ImageFile = fileName;
                break;
            case 4:
                Drive4ImageFile = fileName;
                break;
        }
    }

    public bool IsFolderBrowseMode(int driveIndex)
    {
        return driveIndex switch
        {
            1 => IsDrive1FolderPath,
            2 => IsDrive2FolderPath,
            3 => IsDrive3FolderPath,
            4 => IsDrive4FolderPath,
            _ => false
        };
    }

    public void SetRomFileName(string fileName)
    {
        ROMFileName = fileName;
        ROMType = string.IsNullOrWhiteSpace(fileName) ? ROMType : 0;
    }

    private static int ReadInt(IDictionary<string, string> settings, string key, int defaultValue)
    {
        return settings.TryGetValue(key, out string? value) && int.TryParse(value, out int result) ? result : defaultValue;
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

    private bool SetDriveMode(ref int field, int value, string propertyName, string pathVisiblePropertyName, string folderPathPropertyName)
    {
        if (!SetField(ref field, value, propertyName))
        {
            return false;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(pathVisiblePropertyName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(folderPathPropertyName));
        return true;
    }

    private static bool IsPathVisible(int mode)
    {
        return (HbfDriveMode)mode is HbfDriveMode.DiskImageFile or HbfDriveMode.VtDosVirtualFolder or HbfDriveMode.UpmVirtualFolder;
    }

    private static bool IsVirtualFolderMode(int mode)
    {
        return (HbfDriveMode)mode is HbfDriveMode.VtDosVirtualFolder or HbfDriveMode.UpmVirtualFolder;
    }
}
