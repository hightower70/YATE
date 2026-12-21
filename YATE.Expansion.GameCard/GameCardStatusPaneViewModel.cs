using System.ComponentModel;
using System.Runtime.CompilerServices;
using YATE.Core.Emulation;

namespace YATE.Expansion.GameCard;

public sealed class GameCardStatusPaneViewModel : INotifyPropertyChanged
{
    private string _soundEnabled = "0";
    private string _pageIndex = "0";
    private string _pageRegister = "00";
    private string _lastWrite = "00";

    private string _tone0Frequency = "000";
    private string _tone1Frequency = "000";
    private string _tone2Frequency = "000";
    private string _noiseControl = "00";

    private string _tone0Volume = "0000";
    private string _tone1Volume = "0000";
    private string _tone2Volume = "0000";
    private string _noiseVolume = "0000";

    private string _activeRegister = "0";
    private string _joystick3Register = "FF";
    private string _joystick4Register = "FF";
    private string _joystick3Decoded = "YA:0 XA:0 YB:0 XB:0 F:0";
    private string _joystick4Decoded = "YA:0 XA:0 YB:0 XB:0 F:0";
    private short[] _waveformSamples = [];
    private string _tone0EstimatedFrequency = "n/a";
    private string _tone1EstimatedFrequency = "n/a";
    private string _tone2EstimatedFrequency = "n/a";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SoundEnabled { get => _soundEnabled; private set => SetProperty(ref _soundEnabled, value); }
    public string PageIndex { get => _pageIndex; private set => SetProperty(ref _pageIndex, value); }
    public string PageRegister { get => _pageRegister; private set => SetProperty(ref _pageRegister, value); }
    public string LastWrite { get => _lastWrite; private set => SetProperty(ref _lastWrite, value); }
    public string Tone0Frequency { get => _tone0Frequency; private set => SetProperty(ref _tone0Frequency, value); }
    public string Tone1Frequency { get => _tone1Frequency; private set => SetProperty(ref _tone1Frequency, value); }
    public string Tone2Frequency { get => _tone2Frequency; private set => SetProperty(ref _tone2Frequency, value); }
    public string NoiseControl { get => _noiseControl; private set => SetProperty(ref _noiseControl, value); }
    public string Tone0Volume { get => _tone0Volume; private set => SetProperty(ref _tone0Volume, value); }
    public string Tone1Volume { get => _tone1Volume; private set => SetProperty(ref _tone1Volume, value); }
    public string Tone2Volume { get => _tone2Volume; private set => SetProperty(ref _tone2Volume, value); }
    public string NoiseVolume { get => _noiseVolume; private set => SetProperty(ref _noiseVolume, value); }
    public string ActiveRegister { get => _activeRegister; private set => SetProperty(ref _activeRegister, value); }
    public string Joystick3Register { get => _joystick3Register; private set => SetProperty(ref _joystick3Register, value); }
    public string Joystick4Register { get => _joystick4Register; private set => SetProperty(ref _joystick4Register, value); }
    public string Joystick3Decoded { get => _joystick3Decoded; private set => SetProperty(ref _joystick3Decoded, value); }
    public string Joystick4Decoded { get => _joystick4Decoded; private set => SetProperty(ref _joystick4Decoded, value); }
    public short[] WaveformSamples { get => _waveformSamples; private set => SetProperty(ref _waveformSamples, value); }
    public string Tone0EstimatedFrequency { get => _tone0EstimatedFrequency; private set => SetProperty(ref _tone0EstimatedFrequency, value); }
    public string Tone1EstimatedFrequency { get => _tone1EstimatedFrequency; private set => SetProperty(ref _tone1EstimatedFrequency, value); }
    public string Tone2EstimatedFrequency { get => _tone2EstimatedFrequency; private set => SetProperty(ref _tone2EstimatedFrequency, value); }

    public void Refresh()
    {
        Apply(GameCardDebugStateStore.CreateSnapshot());
    }

    private void Apply(GameCardDebugSnapshot snapshot)
    {
        SoundEnabled = snapshot.SoundChipEnabled ? "1" : "0";
        PageIndex = snapshot.PageIndex.ToString();
        PageRegister = snapshot.PageRegister.ToString("X2");
        LastWrite = snapshot.LastSoundWrite.ToString("X2");

        Joystick3Register = snapshot.Joystick3Register.ToString("X2");
        Joystick4Register = snapshot.Joystick4Register.ToString("X2");
        Joystick3Decoded = DecodeJoystick(snapshot.Joystick3Register);
        Joystick4Decoded = DecodeJoystick(snapshot.Joystick4Register);

        if (snapshot.Sn76489 is null)
        {
            Tone0Frequency = "000";
            Tone1Frequency = "000";
            Tone2Frequency = "000";
            NoiseControl = "00";
            Tone0Volume = "0000";
            Tone1Volume = "0000";
            Tone2Volume = "0000";
            NoiseVolume = "0000";
            ActiveRegister = "0";
            Tone0EstimatedFrequency = "n/a";
            Tone1EstimatedFrequency = "n/a";
            Tone2EstimatedFrequency = "n/a";
        }
        else
        {
            ushort[] registers = snapshot.Sn76489.Registers;
            Tone0Frequency = registers.Length > 0 ? registers[0].ToString("X3") : "000";
            Tone1Frequency = registers.Length > 2 ? registers[2].ToString("X3") : "000";
            Tone2Frequency = registers.Length > 4 ? registers[4].ToString("X3") : "000";
            NoiseControl = registers.Length > 6 ? registers[6].ToString("X2") : "00";
            Tone0Volume = registers.Length > 1 ? registers[1].ToString("X4") : "0000";
            Tone1Volume = registers.Length > 3 ? registers[3].ToString("X4") : "0000";
            Tone2Volume = registers.Length > 5 ? registers[5].ToString("X4") : "0000";
            NoiseVolume = registers.Length > 7 ? registers[7].ToString("X4") : "0000";
            ActiveRegister = snapshot.Sn76489.RegisterIndex.ToString();
            Tone0EstimatedFrequency = FormatToneFrequency(registers, 0);
            Tone1EstimatedFrequency = FormatToneFrequency(registers, 2);
            Tone2EstimatedFrequency = FormatToneFrequency(registers, 4);
        }

        WaveformSamples = snapshot.WaveformSamples;
    }

    private static string DecodeJoystick(byte state)
    {
        bool ya = (state & 0b0000_0001) == 0;
        bool xa = (state & 0b0000_0010) == 0;
        bool yb = (state & 0b0000_0100) == 0;
        bool xb = (state & 0b0000_1000) == 0;
        bool fire = (state & 0b0001_0000) == 0;
        return $"YA:{ToBit(ya)} XA:{ToBit(xa)} YB:{ToBit(yb)} XB:{ToBit(xb)} F:{ToBit(fire)}";
    }

    private static int ToBit(bool value) => value ? 1 : 0;

    private static string FormatToneFrequency(ushort[] registers, int registerIndex)
    {
        if (registers.Length <= registerIndex)
        {
            return "n/a";
        }

        int toneRegister = registers[registerIndex] & 0x03ff;
        if (toneRegister <= 1)
        {
            return "n/a";
        }

        double frequency = 3125000.0 / (32.0 * toneRegister);
        if (double.IsNaN(frequency) || double.IsInfinity(frequency) || frequency <= 0.0)
        {
            return "n/a";
        }

        return $"{frequency:0.0} Hz";
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
