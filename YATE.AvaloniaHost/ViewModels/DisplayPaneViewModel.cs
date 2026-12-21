using YATE.AvaloniaHost.Platform;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class DisplayPaneViewModel : ViewModelBase
{
    public event System.EventHandler? VideoFrameUpdated;
    public event System.EventHandler<DisplayMouseInputEventArgs>? MouseInput;

    private PictureSettings _pictureSettings = PictureSettings.Default;
    private bool _isMouseCaptureEnabled;
    private string? _notice;

    public TvcPicture Picture { get; } = new();

    public PictureSettings PictureSettings
    {
        get => _pictureSettings;
        set => SetProperty(ref _pictureSettings, value);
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

    public void ShowFrame(HostVideoFrame frame)
    {
        Picture.Update(frame);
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
