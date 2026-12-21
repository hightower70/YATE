using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.TVC256k;

/// <summary>Plain configuration snapshot handed to the runtime expansion.</summary>
internal sealed class Tvc256kCardConfig
{
    public string RomFileName { get; init; } = string.Empty;
    public string UsbFolder { get; init; } = string.Empty;
    public string FlashFolder { get; init; } = string.Empty;
    public bool SidFilter { get; init; }
}

public sealed class Tvc256kSetupViewModel : INotifyPropertyChanged
{
    public const string RomFileNameSettingName = "ROMFileName";
    public const string UsbFolderSettingName = "UsbFolder";
    public const string FlashFolderSettingName = "FlashFolder";
    public const string SidFilterSettingName = "SIDFilter";

    private string _romFileName = string.Empty;
    private string _usbFolder = string.Empty;
    private string _flashFolder = string.Empty;
    private bool _sidFilter;

    public string ROMFileName
    {
        get => _romFileName;
        set => SetField(ref _romFileName, value);
    }

    public string UsbFolder
    {
        get => _usbFolder;
        set => SetField(ref _usbFolder, value);
    }

    public string FlashFolder
    {
        get => _flashFolder;
        set => SetField(ref _flashFolder, value);
    }

    /// <summary>
    /// Engages the 6581 analog filter. The real vSID is filter-less, so this is off by default; turning
    /// it on makes SID tunes (written for real SIDs with filters) sound as intended.
    /// </summary>
    public bool SidFilter
    {
        get => _sidFilter;
        set => SetField(ref _sidFilter, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static Tvc256kSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        return new Tvc256kSetupViewModel
        {
            _romFileName = ReadString(settings, RomFileNameSettingName),
            _usbFolder = ReadString(settings, UsbFolderSettingName),
            _flashFolder = ReadString(settings, FlashFolderSettingName),
            _sidFilter = ReadBool(settings, SidFilterSettingName)
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[RomFileNameSettingName] = ROMFileName;
        settings[UsbFolderSettingName] = UsbFolder;
        settings[FlashFolderSettingName] = FlashFolder;
        settings[SidFilterSettingName] = SidFilter ? "true" : "false";
    }

    internal Tvc256kCardConfig ToCardConfig()
    {
        return new Tvc256kCardConfig
        {
            RomFileName = ROMFileName,
            UsbFolder = UsbFolder,
            FlashFolder = FlashFolder,
            SidFilter = SidFilter
        };
    }

    public void SetRomFileName(string fileName)
    {
        ROMFileName = fileName;
    }

    public void SetUsbFolder(string folder)
    {
        UsbFolder = folder;
    }

    public void SetFlashFolder(string folder)
    {
        FlashFolder = folder;
    }

    private static string ReadString(IDictionary<string, string> settings, string key)
    {
        return settings.TryGetValue(key, out string? value) ? value ?? string.Empty : string.Empty;
    }

    private static bool ReadBool(IDictionary<string, string> settings, string key)
    {
        return settings.TryGetValue(key, out string? value) && bool.TryParse(value, out bool result) && result;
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
