using YATE.AvaloniaHost.Configuration;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class TvcConfigurationSetupViewModel : ViewModelBase
{
    public const int HardwareVersion32k = 0;
    public const int HardwareVersion64k = 1;
    public const int HardwareVersion64kPaging = 2;
    public const int HardwareVersion64kPlus = 3;

    public const int RomCustom = 0;
    public const int RomBasic12 = 1;
    public const int RomBasic12Ru = 2;
    public const int RomBasic21 = 3;
    public const int RomBasic22 = 4;

    private int _computerVersion;
    private int _hardwareVersion;
    private int _romVersion;
    private string _romPath = string.Empty;
    private string _extRomPath = string.Empty;
    private bool _isCustomConfiguration;
    private bool _clockStretching;
    private bool _colourSwitch = true;
    private bool _fastBoot;

    public string[] ComputerVersionList { get; } =
    [
        "TV Computer",
        "TV Computer 64k",
        "TV Computer 64k+",
        "TV Computer 64k (U3->U0 paging mod.)",
        "TV Computer 64k (Russian)",
        "Custom"
    ];

    public string[] HardwareVersionList { get; } =
    [
        "TVC 32k",
        "TVC 64k",
        "TVC 64 & RAM Paging",
        "TVC 64k+"
    ];

    public string[] RomVersionList { get; } =
    [
        "(custom)",
        "BASIC 1.2",
        "BASIC 1.2 (RU)",
        "BASIC 2.1",
        "BASIC 2.2"
    ];

    public int ComputerVersion
    {
        get => _computerVersion;
        set
        {
            if (SetProperty(ref _computerVersion, value))
            {
                ApplyComputerPreset(value);
            }
        }
    }

    public int HardwareVersion
    {
        get => _hardwareVersion;
        set => SetProperty(ref _hardwareVersion, value);
    }

    public int RomVersion
    {
        get => _romVersion;
        set => SetProperty(ref _romVersion, value);
    }

    public string RomPath
    {
        get => _romPath;
        set => SetProperty(ref _romPath, value);
    }

    public string ExtRomPath
    {
        get => _extRomPath;
        set => SetProperty(ref _extRomPath, value);
    }

    public bool FastBoot
    {
        get => _fastBoot;
        set => SetProperty(ref _fastBoot, value);
    }

    public bool ClockStretching
    {
        get => _clockStretching;
        set => SetProperty(ref _clockStretching, value);
    }

    public bool ColourSwitch
    {
        get => _colourSwitch;
        set => SetProperty(ref _colourSwitch, value);
    }

    public bool IsCustomConfiguration
    {
        get => _isCustomConfiguration;
        private set => SetProperty(ref _isCustomConfiguration, value);
    }

    public static TvcConfigurationSetupViewModel FromSettings(AvaloniaTvcConfigurationSettings settings)
    {
        TvcConfigurationSetupViewModel viewModel = new();
        viewModel.Load(settings);
        return viewModel;
    }

    public AvaloniaTvcConfigurationSettings ToSettings()
    {
        return new AvaloniaTvcConfigurationSettings(
            ComputerVersion,
            HardwareVersion,
            RomVersion,
            RomPath,
            ExtRomPath,
            FastBoot,
            ClockStretching,
            ColourSwitch);
    }

    private void Load(AvaloniaTvcConfigurationSettings settings)
    {
        _computerVersion = settings.ComputerVersion;
        _hardwareVersion = settings.HardwareVersion;
        _romVersion = settings.RomVersion;
        _romPath = settings.RomPath;
        _extRomPath = settings.ExtRomPath;
        _fastBoot = settings.FastBoot;
        _clockStretching = settings.ClockStretching;
        _colourSwitch = settings.ColourSwitch;
        _isCustomConfiguration = settings.ComputerVersion == 5;

        OnPropertyChanged(nameof(ComputerVersion));
        OnPropertyChanged(nameof(HardwareVersion));
        OnPropertyChanged(nameof(RomVersion));
        OnPropertyChanged(nameof(RomPath));
        OnPropertyChanged(nameof(ExtRomPath));
        OnPropertyChanged(nameof(FastBoot));
        OnPropertyChanged(nameof(ClockStretching));
        OnPropertyChanged(nameof(ColourSwitch));
        OnPropertyChanged(nameof(IsCustomConfiguration));
    }

    private void ApplyComputerPreset(int computerVersion)
    {
        IsCustomConfiguration = computerVersion == 5;

        switch (computerVersion)
        {
            case 0:
                HardwareVersion = HardwareVersion32k;
                RomVersion = RomBasic12;
                break;

            case 1:
                HardwareVersion = HardwareVersion64k;
                RomVersion = RomBasic12;
                break;

            case 2:
                HardwareVersion = HardwareVersion64kPlus;
                RomVersion = RomBasic22;
                break;

            case 3:
                HardwareVersion = HardwareVersion64kPaging;
                RomVersion = RomBasic12;
                break;

            case 4:
                HardwareVersion = HardwareVersion64k;
                RomVersion = RomBasic12Ru;
                break;
        }
    }
}
