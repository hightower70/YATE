using System.ComponentModel;
using System.Runtime.CompilerServices;
using YATE.Core.Emulation.Debug;

namespace YATE.Expansion.SoundMagic;

public sealed class SoundMagicStatusPaneViewModel : INotifyPropertyChanged
{
    private SoundMagicDebugSnapshot _latestSnapshot = SoundMagicDebugSnapshot.Empty;

    private int _selectedSaaVoice;
    private int _selectedYmVoice;

    private string _pageRegister = "FF";
    private string _pageIndex = "3";
    private string _lastSnWrite = "00";
    private string _lastSaaControl = "00";
    private string _lastSaaAddress = "00";
    private string _lastYmControl = "00";
    private string _lastYmData = "00";

    private string _snTone0 = "000";
    private string _snTone1 = "000";
    private string _snTone2 = "000";
    private string _snNoise = "00";
    private string _snActiveRegister = "0";
    private string _snTone0Frequency = "n/a";
    private string _snTone1Frequency = "n/a";
    private string _snTone2Frequency = "n/a";

    private string _saaVoiceLabel = "1 / 6";
    private string _saaFrequency = "00";
    private string _saaOctave = "0";
    private string _saaFrequencyEnabled = "0";
    private string _saaNoiseEnabled = "0";
    private string _saaAmplitudeLeft = "0000";
    private string _saaAmplitudeRight = "0000";
    private string _saaEnvelopeLeft = "00";
    private string _saaEnvelopeRight = "00";

    private string _ymVoiceLabel = "1 / 9";
    private string _ymBlockFnum = "0000";
    private string _ymFrequencyCounter = "00000000";
    private string _ymKeyCode = "00";
    private string _ymModulatorTl = "00000000";
    private string _ymModulatorVolume = "00000000";
    private string _ymModulatorMul = "00";
    private string _ymCarrierTl = "00000000";
    private string _ymCarrierVolume = "00000000";
    private string _ymCarrierMul = "00";

    private short[] _waveformSamples = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    public string PageRegister { get => _pageRegister; private set => SetProperty(ref _pageRegister, value); }
    public string PageIndex { get => _pageIndex; private set => SetProperty(ref _pageIndex, value); }
    public string LastSnWrite { get => _lastSnWrite; private set => SetProperty(ref _lastSnWrite, value); }
    public string LastSaaControl { get => _lastSaaControl; private set => SetProperty(ref _lastSaaControl, value); }
    public string LastSaaAddress { get => _lastSaaAddress; private set => SetProperty(ref _lastSaaAddress, value); }
    public string LastYmControl { get => _lastYmControl; private set => SetProperty(ref _lastYmControl, value); }
    public string LastYmData { get => _lastYmData; private set => SetProperty(ref _lastYmData, value); }

    public string SnTone0 { get => _snTone0; private set => SetProperty(ref _snTone0, value); }
    public string SnTone1 { get => _snTone1; private set => SetProperty(ref _snTone1, value); }
    public string SnTone2 { get => _snTone2; private set => SetProperty(ref _snTone2, value); }
    public string SnNoise { get => _snNoise; private set => SetProperty(ref _snNoise, value); }
    public string SnActiveRegister { get => _snActiveRegister; private set => SetProperty(ref _snActiveRegister, value); }
    public string SnTone0Frequency { get => _snTone0Frequency; private set => SetProperty(ref _snTone0Frequency, value); }
    public string SnTone1Frequency { get => _snTone1Frequency; private set => SetProperty(ref _snTone1Frequency, value); }
    public string SnTone2Frequency { get => _snTone2Frequency; private set => SetProperty(ref _snTone2Frequency, value); }

    public string SaaVoiceLabel { get => _saaVoiceLabel; private set => SetProperty(ref _saaVoiceLabel, value); }
    public string SaaFrequency { get => _saaFrequency; private set => SetProperty(ref _saaFrequency, value); }
    public string SaaOctave { get => _saaOctave; private set => SetProperty(ref _saaOctave, value); }
    public string SaaFrequencyEnabled { get => _saaFrequencyEnabled; private set => SetProperty(ref _saaFrequencyEnabled, value); }
    public string SaaNoiseEnabled { get => _saaNoiseEnabled; private set => SetProperty(ref _saaNoiseEnabled, value); }
    public string SaaAmplitudeLeft { get => _saaAmplitudeLeft; private set => SetProperty(ref _saaAmplitudeLeft, value); }
    public string SaaAmplitudeRight { get => _saaAmplitudeRight; private set => SetProperty(ref _saaAmplitudeRight, value); }
    public string SaaEnvelopeLeft { get => _saaEnvelopeLeft; private set => SetProperty(ref _saaEnvelopeLeft, value); }
    public string SaaEnvelopeRight { get => _saaEnvelopeRight; private set => SetProperty(ref _saaEnvelopeRight, value); }

    public string YmVoiceLabel { get => _ymVoiceLabel; private set => SetProperty(ref _ymVoiceLabel, value); }
    public string YmBlockFnum { get => _ymBlockFnum; private set => SetProperty(ref _ymBlockFnum, value); }
    public string YmFrequencyCounter { get => _ymFrequencyCounter; private set => SetProperty(ref _ymFrequencyCounter, value); }
    public string YmKeyCode { get => _ymKeyCode; private set => SetProperty(ref _ymKeyCode, value); }
    public string YmModulatorTl { get => _ymModulatorTl; private set => SetProperty(ref _ymModulatorTl, value); }
    public string YmModulatorVolume { get => _ymModulatorVolume; private set => SetProperty(ref _ymModulatorVolume, value); }
    public string YmModulatorMul { get => _ymModulatorMul; private set => SetProperty(ref _ymModulatorMul, value); }
    public string YmCarrierTl { get => _ymCarrierTl; private set => SetProperty(ref _ymCarrierTl, value); }
    public string YmCarrierVolume { get => _ymCarrierVolume; private set => SetProperty(ref _ymCarrierVolume, value); }
    public string YmCarrierMul { get => _ymCarrierMul; private set => SetProperty(ref _ymCarrierMul, value); }

    public short[] WaveformSamples { get => _waveformSamples; private set => SetProperty(ref _waveformSamples, value); }

    public void Refresh()
    {
        _latestSnapshot = SoundMagicDebugStateStore.CreateSnapshot();
        Apply(_latestSnapshot);
    }

    public void PreviousSaaVoice()
    {
        if (_selectedSaaVoice > 0)
        {
            _selectedSaaVoice--;
            ApplySaaVoice(_latestSnapshot.Saa1099);
        }
    }

    public void NextSaaVoice()
    {
        if (_selectedSaaVoice < 5)
        {
            _selectedSaaVoice++;
            ApplySaaVoice(_latestSnapshot.Saa1099);
        }
    }

    public void PreviousYmVoice()
    {
        if (_selectedYmVoice > 0)
        {
            _selectedYmVoice--;
            ApplyYmVoice(_latestSnapshot.Ym3812);
        }
    }

    public void NextYmVoice()
    {
        if (_selectedYmVoice < 8)
        {
            _selectedYmVoice++;
            ApplyYmVoice(_latestSnapshot.Ym3812);
        }
    }

    private void Apply(SoundMagicDebugSnapshot snapshot)
    {
        PageRegister = snapshot.PageRegister.ToString("X2");
        PageIndex = snapshot.PageIndex.ToString();
        LastSnWrite = snapshot.LastSnWrite.ToString("X2");
        LastSaaControl = snapshot.LastSaaControl.ToString("X2");
        LastSaaAddress = snapshot.LastSaaAddress.ToString("X2");
        LastYmControl = snapshot.LastYmControl.ToString("X2");
        LastYmData = snapshot.LastYmData.ToString("X2");

        ApplySn(snapshot.Sn76489);
        ApplySaaVoice(snapshot.Saa1099);
        ApplyYmVoice(snapshot.Ym3812);

        WaveformSamples = snapshot.WaveformSamples;
    }

    private void ApplySn(SN76489DebugSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            SnTone0 = "000";
            SnTone1 = "000";
            SnTone2 = "000";
            SnNoise = "00";
            SnActiveRegister = "0";
            SnTone0Frequency = "n/a";
            SnTone1Frequency = "n/a";
            SnTone2Frequency = "n/a";
            return;
        }

        ushort[] registers = snapshot.Registers;
        SnTone0 = registers.Length > 0 ? registers[0].ToString("X3") : "000";
        SnTone1 = registers.Length > 2 ? registers[2].ToString("X3") : "000";
        SnTone2 = registers.Length > 4 ? registers[4].ToString("X3") : "000";
        SnNoise = registers.Length > 6 ? registers[6].ToString("X2") : "00";
        SnActiveRegister = snapshot.RegisterIndex.ToString();
        SnTone0Frequency = FormatToneFrequency(registers, 0);
        SnTone1Frequency = FormatToneFrequency(registers, 2);
        SnTone2Frequency = FormatToneFrequency(registers, 4);
    }

    private void ApplySaaVoice(SAA1099DebugSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Channels.Length == 0)
        {
            _selectedSaaVoice = 0;
            SaaVoiceLabel = "1 / 6";
            SaaFrequency = "00";
            SaaOctave = "0";
            SaaFrequencyEnabled = "0";
            SaaNoiseEnabled = "0";
            SaaAmplitudeLeft = "0000";
            SaaAmplitudeRight = "0000";
            SaaEnvelopeLeft = "00";
            SaaEnvelopeRight = "00";
            return;
        }

        _selectedSaaVoice = Math.Clamp(_selectedSaaVoice, 0, snapshot.Channels.Length - 1);
        SAA1099ChannelDebugSnapshot channel = snapshot.Channels[_selectedSaaVoice];

        SaaVoiceLabel = $"{_selectedSaaVoice + 1} / {snapshot.Channels.Length}";
        SaaFrequency = channel.Frequency.ToString("X2");
        SaaOctave = channel.Octave.ToString();
        SaaFrequencyEnabled = channel.FrequencyEnabled ? "1" : "0";
        SaaNoiseEnabled = channel.NoiseEnabled ? "1" : "0";
        SaaAmplitudeLeft = channel.AmplitudeLeft.ToString();
        SaaAmplitudeRight = channel.AmplitudeRight.ToString();
        SaaEnvelopeLeft = channel.EnvelopeLeft.ToString();
        SaaEnvelopeRight = channel.EnvelopeRight.ToString();
    }

    private void ApplyYmVoice(YM3812DebugSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Channels.Length == 0)
        {
            _selectedYmVoice = 0;
            YmVoiceLabel = "1 / 9";
            YmBlockFnum = "0000";
            YmFrequencyCounter = "00000000";
            YmKeyCode = "00";
            YmModulatorTl = "00000000";
            YmModulatorVolume = "00000000";
            YmModulatorMul = "00";
            YmCarrierTl = "00000000";
            YmCarrierVolume = "00000000";
            YmCarrierMul = "00";
            return;
        }

        _selectedYmVoice = Math.Clamp(_selectedYmVoice, 0, snapshot.Channels.Length - 1);
        YM3812ChannelDebugSnapshot channel = snapshot.Channels[_selectedYmVoice];

        YmVoiceLabel = $"{_selectedYmVoice + 1} / {snapshot.Channels.Length}";
        YmBlockFnum = channel.BlockFnum.ToString("X4");
        YmFrequencyCounter = channel.FrequencyCounter.ToString("X8");
        YmKeyCode = channel.KeyCode.ToString("X2");

        YmModulatorTl = channel.Modulator.TotalLevel.ToString("X8");
        YmModulatorVolume = channel.Modulator.Volume.ToString();
        YmModulatorMul = channel.Modulator.Multiplier.ToString("X2");

        YmCarrierTl = channel.Carrier.TotalLevel.ToString("X8");
        YmCarrierVolume = channel.Carrier.Volume.ToString();
        YmCarrierMul = channel.Carrier.Multiplier.ToString("X2");
    }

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

        double frequency = 3579545.0 / (32.0 * toneRegister);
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
