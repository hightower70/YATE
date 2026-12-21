using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.MultiCart;

public sealed class MultiCartSetupViewModel : INotifyPropertyChanged
{
    private string _rom1FileName = string.Empty;
    private string _rom2FileName = string.Empty;
    private int _ramSize = 3;
    private bool _autosaveFlashContent = true;

    public string[] RAMSizeList { get; } = ["64k", "128k", "256k", "512k"];

    public string ROM1FileName
    {
        get => _rom1FileName;
        set => SetProperty(ref _rom1FileName, value);
    }

    public string ROM2FileName
    {
        get => _rom2FileName;
        set => SetProperty(ref _rom2FileName, value);
    }

    public int RAMSize
    {
        get => _ramSize;
        set => SetProperty(ref _ramSize, Math.Clamp(value, 0, RAMSizeList.Length - 1));
    }

    public bool AutosaveFlashContent
    {
        get => _autosaveFlashContent;
        set => SetProperty(ref _autosaveFlashContent, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static MultiCartSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        return new MultiCartSetupViewModel
        {
            _rom1FileName = ReadString(settings, MultiCartExpansion.Rom1FileNameSettingName),
            _rom2FileName = ReadString(settings, MultiCartExpansion.Rom2FileNameSettingName),
            _ramSize = ReadInt(settings, MultiCartExpansion.RamSizeSettingName, 3),
            _autosaveFlashContent = ReadBool(settings, MultiCartExpansion.AutosaveFlashContentSettingName, true)
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[MultiCartExpansion.Rom1FileNameSettingName] = ROM1FileName;
        settings[MultiCartExpansion.Rom2FileNameSettingName] = ROM2FileName;
        settings[MultiCartExpansion.RamSizeSettingName] = RAMSize.ToString(CultureInfo.InvariantCulture);
        settings[MultiCartExpansion.AutosaveFlashContentSettingName] = AutosaveFlashContent.ToString(CultureInfo.InvariantCulture);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private static string ReadString(IDictionary<string, string> settings, string key)
    {
        return settings.TryGetValue(key, out string? value) ? value : string.Empty;
    }

    private static int ReadInt(IDictionary<string, string> settings, string key, int fallback)
    {
        return settings.TryGetValue(key, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            ? result
            : fallback;
    }

    private static bool ReadBool(IDictionary<string, string> settings, string key, bool fallback)
    {
        return settings.TryGetValue(key, out string? value) &&
            bool.TryParse(value, out bool result)
            ? result
            : fallback;
    }
}
