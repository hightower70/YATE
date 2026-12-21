using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YATE.Expansion.SDDual;

/// <summary>One of the two sockets on the setup page.</summary>
public sealed class SdSocketViewModel(string name, SdSocketSettings settings) : INotifyPropertyChanged
{
    private int _mode = (int)settings.Mode;
    private string _path = settings.Path;
    private bool _isProtected = settings.IsProtected;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => $"{name}:";
    public string[] Modes { get; } = ["Empty", "Card image file", "Folder as a card"];

    public int Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            Notify();
            Notify(nameof(HasPath));
            Notify(nameof(IsFolder));
        }
    }

    public string Path
    {
        get => _path;
        set
        {
            _path = value;
            Notify();
        }
    }

    public bool IsProtected
    {
        get => _isProtected;
        set
        {
            _isProtected = value;
            Notify();
        }
    }

    public bool HasPath => Mode > (int)SdCardMode.Empty;
    public bool IsFolder => Mode == (int)SdCardMode.Folder;

    public SdSocketSettings ToSettings() => new((SdCardMode)Math.Max(0, Mode), Path ?? string.Empty, IsProtected);

    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed class SDDualSetupViewModel : INotifyPropertyChanged
{
    public const string RomFileNameSettingName = "ROMFileName";

    private string _romFileName = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string RomFileName
    {
        get => _romFileName;
        set
        {
            _romFileName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RomFileName)));
        }
    }

    public required IReadOnlyList<SdSocketViewModel> Sockets { get; init; }

    public static SDDualSetupViewModel FromSettings(IReadOnlyDictionary<string, string> settings) => new()
    {
        RomFileName = settings.GetValueOrDefault(RomFileNameSettingName, string.Empty),
        Sockets = [.. SDDualExpansion.SocketNames.Select((name, index) => new SdSocketViewModel(name, LoadSocket(settings, index)))]
    };

    public void Save(IDictionary<string, string> settings)
    {
        settings[RomFileNameSettingName] = RomFileName ?? string.Empty;
        for (int i = 0; i < Sockets.Count; i++)
        {
            SaveSocket(settings, i, Sockets[i].ToSettings());
        }
    }

    internal static void SaveSocket(IDictionary<string, string> settings, int index, SdSocketSettings socket)
    {
        settings[$"Socket{index + 1}.Mode"] = socket.Mode.ToString();
        settings[$"Socket{index + 1}.Path"] = socket.Path;
        settings[$"Socket{index + 1}.WriteProtected"] = socket.IsProtected.ToString();
    }

    private static SdSocketSettings LoadSocket(IReadOnlyDictionary<string, string> settings, int index) => new(
        Enum.TryParse(settings.GetValueOrDefault($"Socket{index + 1}.Mode"), out SdCardMode mode) && Enum.IsDefined(mode) ? mode : SdCardMode.Empty,
        settings.GetValueOrDefault($"Socket{index + 1}.Path", string.Empty),
        bool.TryParse(settings.GetValueOrDefault($"Socket{index + 1}.WriteProtected"), out bool isProtected) && isProtected);
}
