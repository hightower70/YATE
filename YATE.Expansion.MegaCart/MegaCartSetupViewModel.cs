using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.MegaCart;

public sealed class MegaCartSetupViewModel : INotifyPropertyChanged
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

    public static MegaCartSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        settings.TryGetValue(MegaCartExpansion.RomFileNameSettingName, out string? romFileName);
        return new MegaCartSetupViewModel
        {
            _romFileName = romFileName ?? string.Empty
        };
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[MegaCartExpansion.RomFileNameSettingName] = ROMFileName;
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
