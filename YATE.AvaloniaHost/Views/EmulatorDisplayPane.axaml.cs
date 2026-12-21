using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using YATE.AvaloniaHost.Platform;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Platform;
using System.ComponentModel;

namespace YATE.AvaloniaHost.Views;

public partial class EmulatorDisplayPane : Avalonia.Controls.UserControl
{
    private ViewModels.DisplayPaneViewModel? _viewModel;
    private Avalonia.Point? _lastPointerPosition;
    private readonly bool _isFullScreen;

    public EmulatorDisplayPane()
        : this(isFullScreen: false)
    {
    }

    /// <param name="isFullScreen">Only the picture, as large as there is room, without the mouse.</param>
    public EmulatorDisplayPane(bool isFullScreen)
    {
        _isFullScreen = isFullScreen;
        InitializeComponent();
        if (isFullScreen)
        {
            Frame.Margin = Frame.BorderThickness = Surface.BorderThickness = default;
            Resources["YateDisplayOuterBackgroundBrush"] = Resources["YateDisplaySurfaceBackgroundBrush"] = Brushes.Black;
            Zoom.Stretch = Stretch.Uniform;
            RenderOptions.SetBitmapInterpolationMode(DisplayImage, BitmapInterpolationMode.HighQuality);
            Cursor = new Cursor(StandardCursorType.None);
        }

        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        DetachViewModel();
        _viewModel = DataContext as ViewModels.DisplayPaneViewModel;
        if (_viewModel is not null)
        {
            _viewModel.VideoFrameUpdated += OnVideoFrameUpdated;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            UpdateDisplayCursorVisibility();
        }
    }

    private void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        DetachViewModel();
    }

    private void DetachViewModel()
    {
        if (_viewModel is not null)
        {
            _viewModel.VideoFrameUpdated -= OnVideoFrameUpdated;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(ViewModels.DisplayPaneViewModel.IsMouseCaptureEnabled), System.StringComparison.Ordinal))
        {
            UpdateDisplayCursorVisibility();
        }
    }

    private void UpdateDisplayCursorVisibility()
    {
        bool hideCursor = _isFullScreen || _viewModel?.IsMouseCaptureEnabled == true;
        DisplayImage.Cursor = hideCursor
            ? new Cursor(StandardCursorType.None)
            : new Cursor(StandardCursorType.Arrow);
    }

    private void OnVideoFrameUpdated(object? sender, System.EventArgs e)
    {
        DisplayImage.InvalidateVisual();
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();
        SendPointerInput(PortableTvcDisplayMouseEventKind.ButtonDown, e);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        SendPointerInput(PortableTvcDisplayMouseEventKind.ButtonUp, e);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        SendPointerInput(PortableTvcDisplayMouseEventKind.Move, e, includeDelta: true);
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        Avalonia.Point position = e.GetPosition(DisplayImage);
        PortableTvcDisplayMouseButtons buttons = ToButtons(e.GetCurrentPoint(this).Properties);
        int wheelDelta = (int)System.Math.Round(e.Delta.Y * 120.0);
        var input = new PortableTvcDisplayMouseInput(
            PortableTvcDisplayMouseEventKind.Wheel,
            position.X,
            position.Y,
            0,
            0,
            wheelDelta,
            buttons);

        if (_viewModel.SendMouseInput(input))
        {
            e.Handled = true;
        }
    }

    private void OnPointerEntered(object? sender, PointerEventArgs e)
    {
        SendPointerInput(PortableTvcDisplayMouseEventKind.Enter, e);
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        SendPointerInput(PortableTvcDisplayMouseEventKind.Leave, e);
        _lastPointerPosition = null;
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        Avalonia.Point position = _lastPointerPosition ?? new Avalonia.Point(0, 0);
        var input = new PortableTvcDisplayMouseInput(
            PortableTvcDisplayMouseEventKind.CaptureLost,
            position.X,
            position.Y,
            0,
            0,
            0,
            PortableTvcDisplayMouseButtons.None);

        _viewModel.SendMouseInput(input);
    }

    private void SendPointerInput(PortableTvcDisplayMouseEventKind kind, PointerEventArgs e, bool includeDelta = false)
    {
        if (_viewModel is null)
        {
            return;
        }

        Avalonia.Point position = e.GetPosition(DisplayImage);
        Avalonia.Point previousPosition = _lastPointerPosition ?? position;
        _lastPointerPosition = position;

        double deltaX = includeDelta ? position.X - previousPosition.X : 0;
        double deltaY = includeDelta ? position.Y - previousPosition.Y : 0;

        PortableTvcDisplayMouseButtons buttons = ToButtons(e.GetCurrentPoint(this).Properties);
        var input = new PortableTvcDisplayMouseInput(
            kind,
            position.X,
            position.Y,
            deltaX,
            deltaY,
            0,
            buttons);

        if (_viewModel.SendMouseInput(input))
        {
            e.Handled = true;
        }
    }

    private static PortableTvcDisplayMouseButtons ToButtons(PointerPointProperties properties)
    {
        PortableTvcDisplayMouseButtons buttons = PortableTvcDisplayMouseButtons.None;
        if (properties.IsLeftButtonPressed)
        {
            buttons |= PortableTvcDisplayMouseButtons.Left;
        }

        if (properties.IsRightButtonPressed)
        {
            buttons |= PortableTvcDisplayMouseButtons.Right;
        }

        if (properties.IsMiddleButtonPressed)
        {
            buttons |= PortableTvcDisplayMouseButtons.Middle;
        }

        if (properties.IsXButton1Pressed)
        {
            buttons |= PortableTvcDisplayMouseButtons.XButton1;
        }

        if (properties.IsXButton2Pressed)
        {
            buttons |= PortableTvcDisplayMouseButtons.XButton2;
        }

        return buttons;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        HandleKeyInput(isDown: true, e);
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        HandleKeyInput(isDown: false, e);
    }

    private void HandleKeyInput(bool isDown, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        HostKey hostKey = AvaloniaHostKeyMapper.ToHostKey(e.Key);
        HostKeyModifiers modifiers = AvaloniaHostKeyMapper.ToHostKeyModifiers(e.KeyModifiers);
        bool handled = _viewModel.SendKeyInput(isDown, hostKey, modifiers);
        if (handled)
        {
            e.Handled = true;
        }
    }
}
