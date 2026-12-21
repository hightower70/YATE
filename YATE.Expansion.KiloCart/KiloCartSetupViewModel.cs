using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.KiloCart;

public sealed class KiloCartSetupViewModel : INotifyPropertyChanged
{
    private string _romFileName = string.Empty;

    public string ROMFileName
    {
        get => _romFileName;
        set
        {
            if (_romFileName == value)
            {
                return;
            }

            _romFileName = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static KiloCartSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        settings.TryGetValue(KiloCartExpansion.RomFileNameSettingName, out string? romFileName);
        return new KiloCartSetupViewModel
        {
            _romFileName = romFileName ?? string.Empty
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[KiloCartExpansion.RomFileNameSettingName] = ROMFileName;
    }

    public void SetRomFileName(string romFileName)
    {
        ROMFileName = romFileName;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
