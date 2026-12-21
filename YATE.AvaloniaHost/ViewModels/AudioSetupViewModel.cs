using System;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Platform;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class AudioSetupViewModel : ViewModelBase
{
    private const string DisabledAudioOutput = "Disabled";

    private int _audioOutput;

    public AudioSetupViewModel()
    {
        AudioOutputList = BuildAudioOutputList();
    }

    public string[] AudioOutputList { get; }

    public int AudioOutput
    {
        get => _audioOutput;
        set => SetProperty(ref _audioOutput, value);
    }

    public static AudioSetupViewModel FromSettings(AvaloniaAudioSettings settings)
    {
        var viewModel = new AudioSetupViewModel();
        viewModel._audioOutput = viewModel.ToIndex(settings);
        return viewModel;
    }

    public AvaloniaAudioSettings ToSettings()
    {
        return FromIndex(AudioOutput);
    }

    private int ToIndex(AvaloniaAudioSettings settings)
    {
        if (settings.Backend == AvaloniaAudioBackend.Disabled)
        {
            return AudioOutputList.Length - 1;
        }

        int index = Array.FindIndex(AudioOutputList, item =>
            string.Equals(item, settings.DeviceName, StringComparison.OrdinalIgnoreCase));

        return index >= 0 ? index : 0;
    }

    private AvaloniaAudioSettings FromIndex(int index)
    {
        if (index < 0 || index >= AudioOutputList.Length || AudioOutputList[index] == DisabledAudioOutput)
        {
            return new AvaloniaAudioSettings(AvaloniaAudioBackend.Disabled, string.Empty);
        }

        return new AvaloniaAudioSettings(AvaloniaAudioBackend.Sdl2, AudioOutputList[index]);
    }

    private static string[] BuildAudioOutputList()
    {
        string[] devices = Sdl2AudioDeviceCatalog.GetOutputDeviceNames();
        if (devices.Length == 0)
        {
            return [DisabledAudioOutput];
        }

        string[] outputList = new string[devices.Length + 1];
        Array.Copy(devices, outputList, devices.Length);
        outputList[^1] = DisabledAudioOutput;
        return outputList;
    }
}
