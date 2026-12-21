using YATE.Core.Emulation.Expansions;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class DisplayPaneViewModel : ViewModelBase
{
    public event System.EventHandler? VideoFrameUpdated;
    public event System.EventHandler<DisplayMouseInputEventArgs>? MouseInput;

    private object? _videoSource;
    private bool _isMouseCaptureEnabled;
    private string? _notice;

    public object? VideoSource
    {
        get => _videoSource;
        set => SetProperty(ref _videoSource, value);
    }

    public bool IsMouseCaptureEnabled
    {
        get => _isMouseCaptureEnabled;
        set => SetProperty(ref _isMouseCaptureEnabled, value);
    }

    /// <summary>A message over the picture.</summary>
    public string? Notice
    {
        get => _notice;
        set => SetProperty(ref _notice, value);
    }

    public void RefreshVideoSource()
    {
        OnPropertyChanged(nameof(VideoSource));
        VideoFrameUpdated?.Invoke(this, System.EventArgs.Empty);
    }

    public bool SendMouseInput(PortableTvcDisplayMouseInput input)
    {
        var args = new DisplayMouseInputEventArgs(input);
        MouseInput?.Invoke(this, args);
        return args.Handled;
    }
}

public sealed class DisplayMouseInputEventArgs : System.EventArgs
{
    public DisplayMouseInputEventArgs(PortableTvcDisplayMouseInput input)
    {
        Input = input;
    }

    public PortableTvcDisplayMouseInput Input { get; }
    public bool Handled { get; set; }
}
