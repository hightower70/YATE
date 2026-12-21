using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.GameCard;

public sealed class GameCardConfigSetupViewModel : INotifyPropertyChanged
{
    private string _romFileName = string.Empty;

    public string ROMFileName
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

    public static GameCardConfigSetupViewModel FromSettings(IDictionary<string, string> settings)
    {
        var viewModel = new GameCardConfigSetupViewModel();

        if (settings.TryGetValue(GameCardExpansion.RomFileNameSettingName, out string? romFileName))
        {
            viewModel.ROMFileName = romFileName;
        }

        return viewModel;
    }

    public void Save(IDictionary<string, string> settings)
    {
        settings[GameCardExpansion.RomFileNameSettingName] = ROMFileName ?? string.Empty;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
