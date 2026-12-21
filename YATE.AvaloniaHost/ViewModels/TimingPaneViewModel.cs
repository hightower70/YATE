namespace YATE.AvaloniaHost.ViewModels;

public sealed class TimingPaneViewModel : ViewModelBase
{
    private string _status = "Avalonia host ready";
    private string _lastKey = "None";
    private string _cpuClock = "0.000 MHz";
    private string _emulatedFps = "0.0 Hz";
    private string _presentedFps = "0.0 Hz";
    private string _frameCount = "0 / 0";
    private string _videoQueue = "0 / 0";
    private string _cpuCycles = "0";
    private string _frameTStates = "0";
    private string _audioBuffer = "0";
    private string _audioUnderrun = "0";
    private string _interrupts = "0 / 0";

    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public string LastKey { get => _lastKey; set => SetProperty(ref _lastKey, value); }
    public string CpuClock { get => _cpuClock; set => SetProperty(ref _cpuClock, value); }
    public string EmulatedFps { get => _emulatedFps; set => SetProperty(ref _emulatedFps, value); }
    public string PresentedFps { get => _presentedFps; set => SetProperty(ref _presentedFps, value); }
    public string FrameCount { get => _frameCount; set => SetProperty(ref _frameCount, value); }
    public string VideoQueue { get => _videoQueue; set => SetProperty(ref _videoQueue, value); }
    public string CpuCycles { get => _cpuCycles; set => SetProperty(ref _cpuCycles, value); }
    public string FrameTStates { get => _frameTStates; set => SetProperty(ref _frameTStates, value); }
    public string AudioBuffer { get => _audioBuffer; set => SetProperty(ref _audioBuffer, value); }
    public string AudioUnderrun { get => _audioUnderrun; set => SetProperty(ref _audioUnderrun, value); }
    public string Interrupts { get => _interrupts; set => SetProperty(ref _interrupts, value); }
}
