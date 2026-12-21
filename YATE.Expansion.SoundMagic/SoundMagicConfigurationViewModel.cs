using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.SoundMagic;

public sealed class SoundMagicConfigurationViewModel : INotifyPropertyChanged
{
    private string _romFileName = string.Empty;

    public string RomFileName
    {
        get => _romFileName;
        set
        {
            if (_romFileName != value)
            {
                _romFileName = value;
                OnPropertyChanged();
            }
        }
    }

    public static SoundMagicConfigurationViewModel FromSettings(IDictionary<string, string> settings)
    {
        var viewModel = new SoundMagicConfigurationViewModel();

        if (settings.TryGetValue(SoundMagicExpansion.RomFileNameSettingName, out string? romFileName))
        {
            viewModel.RomFileName = romFileName;
        }

        return viewModel;
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[SoundMagicExpansion.RomFileNameSettingName] = RomFileName ?? string.Empty;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
