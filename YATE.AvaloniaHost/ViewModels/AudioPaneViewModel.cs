using System;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debug;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class AudioPaneViewModel : ViewModelBase
{
    private string _port04 = "00";
    private string _port05 = "00";
    private string _port06 = "00";
    private string _frequencyRegister = "000";
    private string _counter = "000";
    private string _postScaler = "0";
    private string _dacValue = "0";
    private string _interruptEnabled = "0";
    private string _estimatedToneFrequency = "0.0 Hz";
    private short[] _waveformSamples = Array.Empty<short>();

    public string Port04 { get => _port04; private set => SetProperty(ref _port04, value); }
    public string Port05 { get => _port05; private set => SetProperty(ref _port05, value); }
    public string Port06 { get => _port06; private set => SetProperty(ref _port06, value); }
    public string FrequencyRegister { get => _frequencyRegister; private set => SetProperty(ref _frequencyRegister, value); }
    public string Counter { get => _counter; private set => SetProperty(ref _counter, value); }
    public string PostScaler { get => _postScaler; private set => SetProperty(ref _postScaler, value); }
    public string DacValue { get => _dacValue; private set => SetProperty(ref _dacValue, value); }
    public string InterruptEnabled { get => _interruptEnabled; private set => SetProperty(ref _interruptEnabled, value); }
    public string EstimatedToneFrequency { get => _estimatedToneFrequency; private set => SetProperty(ref _estimatedToneFrequency, value); }
    public short[] WaveformSamples { get => _waveformSamples; private set => SetProperty(ref _waveformSamples, value); }

    public void Update(AudioDebugSnapshot snapshot)
    {
        Port04 = snapshot.Port04.ToString("X2");
        Port05 = snapshot.Port05.ToString("X2");
        Port06 = snapshot.Port06.ToString("X2");
        FrequencyRegister = snapshot.FrequencyRegister.ToString("X3");
        Counter = snapshot.Counter.ToString("X3");
        PostScaler = snapshot.PostScaler.ToString();
        DacValue = snapshot.DacValue.ToString();
        InterruptEnabled = (snapshot.Port05 & 0x20) != 0 ? "1" : "0";
        EstimatedToneFrequency = FormatToneFrequency(snapshot.FrequencyRegister);
        WaveformSamples = snapshot.WaveformSamples;
    }

    private static string FormatToneFrequency(int frequencyRegister)
    {
        const int stopPitch = 0x0fff;
        int ticksPerPeriod = (0x1000 - frequencyRegister) * 16;
        if (frequencyRegister >= stopPitch)
        {
            return "n/a";
        }

        double frequency = (double)PortableTvcCore.CpuClock / ticksPerPeriod;
        return $"{frequency:0.0} Hz";
    }
}
