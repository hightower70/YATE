using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using YATE.AvaloniaHost.Configuration;

namespace YATE.AvaloniaHost.Views;

/// <summary>Shows the toolbars at the edges of the main window or in small windows of their own, and lets the user drag them.</summary>
internal sealed class ToolbarManager
{
    private const double EdgeDistance = 40;

    private readonly Window _owner;
    private readonly Control _area;
    private readonly IReadOnlyDictionary<ToolbarSide, ToolbarTray> _trays;
    private readonly Dictionary<Toolbar, ToolbarPlacement> _placements = new();
    private readonly Dictionary<Toolbar, Window> _windows = new();
    private Drag? _drag;

    /// <param name="area">The trays are at its edges.</param>
    public ToolbarManager(Window owner, Control area, IReadOnlyDictionary<ToolbarSide, ToolbarTray> trays)
    {
        _owner = owner;
        _area = area;
        _trays = trays;
        owner.Opened += (_, _) =>
        {
            foreach (Toolbar toolbar in _placements.Keys.ToArray())
            {
                Place(toolbar, _placements[toolbar]); // only now the floating ones can have an owner
            }
        };
    }

    public void Add(Toolbar toolbar, ToolbarPlacement placement)
    {
        toolbar.Grip.PointerPressed += (_, e) => StartDrag(toolbar, e);
        toolbar.Grip.PointerMoved += (_, e) => MoveDrag(e);
        toolbar.Grip.PointerReleased += (_, e) => EndDrag(e);
        toolbar.Grip.PointerCaptureLost += (_, _) => CancelDrag();
        Place(toolbar, placement);
    }

    public ToolbarPlacement GetPlacement(Toolbar toolbar)
    {
        ToolbarPlacement placement = _placements[toolbar];

        return _windows.TryGetValue(toolbar, out Window? window) ? placement with { X = window.Position.X, Y = window.Position.Y } : placement;
    }

    public void SetVisible(Toolbar toolbar, bool isVisible) => Place(toolbar, GetPlacement(toolbar) with { IsVisible = isVisible });

    /// <summary>For a time in which the floating toolbars would be in the way.</summary>
    public void SetFloatingVisible(bool isVisible)
    {
        foreach (Window window in _windows.Values)
        {
            if (isVisible)
            {
                window.Show(_owner);
            }
            else
            {
                window.Hide();
            }
        }
    }

    private void Place(Toolbar toolbar, ToolbarPlacement placement)
    {
        (toolbar.Parent as Panel)?.Children.Remove(toolbar);
        if (_windows.Remove(toolbar, out Window? window))
        {
            ((Border)window.Content!).Child = null;
            window.Close();
        }

        _placements[toolbar] = placement;
        toolbar.SetDirection(placement.Side is ToolbarSide.Left or ToolbarSide.Right ? Orientation.Vertical : Orientation.Horizontal);
        if (!placement.IsVisible)
        {
            return;
        }

        if (placement.Side != ToolbarSide.Floating)
        {
            toolbar.Offset = placement.Side is ToolbarSide.Left or ToolbarSide.Right ? placement.Y : placement.X;
            _trays[placement.Side].Children.Add(toolbar);
        }
        else if (_owner.IsVisible)
        {
            ShowWindow(toolbar, new PixelPoint((int)placement.X, (int)placement.Y));
        }
    }

    private void ShowWindow(Toolbar toolbar, PixelPoint position)
    {
        if (_owner.Screens.ScreenFromPoint(position) is null) // the screen it was on is gone
        {
            position = _area.PointToScreen(new Point(EdgeDistance, EdgeDistance));
        }

        var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(2), Child = toolbar };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("YatePanelBackgroundBrush"));
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("YateSeparatorBorderBrush"));
        var window = new Window
        {
            Title = "YATE",
            WindowDecorations = WindowDecorations.None,
            CanResize = false,
            ShowInTaskbar = false,
            ShowActivated = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = position,
            Content = frame
        };
        // The keyboard stays with the main window.
        window.AddHandler(InputElement.PointerReleasedEvent, (_, _) => Dispatcher.UIThread.Post(_owner.Activate), RoutingStrategies.Tunnel);
        _windows[toolbar] = window;
        window.Show(_owner);
    }

    // --- Dragging -----------------------------------------------------------------------------------

    private void StartDrag(Toolbar toolbar, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(toolbar).Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Pointer.Capture(toolbar.Grip);
        e.Handled = true;
        _drag = new Drag(toolbar, e.GetPosition(toolbar));
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        ToolbarPlacement target = FindTarget(drag, e);
        drag.HasMoved |= Point.Distance(e.GetPosition(drag.Toolbar), drag.Start) > 4;
        if (!drag.HasMoved)
        {
            return;
        }

        // The toolbar itself stays until the end, because it would lose the pointer.
        bool isVertical = target.Side is ToolbarSide.Left or ToolbarSide.Right;
        Size size = drag.Toolbar.Bounds.Size;
        double length = Math.Max(size.Width, size.Height);
        double thickness = Math.Min(size.Width, size.Height);
        (drag.Outline.Width, drag.Outline.Height) = isVertical ? (thickness, length) : (length, thickness);
        if (!drag.Shadow.IsVisible)
        {
            drag.Shadow.Show(_owner);
        }

        drag.Shadow.Position = target.Side switch
        {
            ToolbarSide.Floating => new PixelPoint((int)target.X, (int)target.Y),
            ToolbarSide.Left => _area.PointToScreen(new Point(0, target.Y)),
            ToolbarSide.Right => _area.PointToScreen(new Point(_area.Bounds.Width - thickness, target.Y)),
            ToolbarSide.Bottom => _area.PointToScreen(new Point(target.X, _area.Bounds.Height - thickness)),
            _ => _area.PointToScreen(new Point(target.X, 0))
        };
    }

    private void EndDrag(PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        ToolbarPlacement target = FindTarget(drag, e);
        CancelDrag();
        e.Pointer.Capture(null);
        if (!drag.HasMoved)
        {
            return;
        }

        foreach (ToolbarTray tray in _trays.Values)
        {
            tray.FixOffsets();
        }

        Place(drag.Toolbar, target);
        if (_owner.FocusManager?.GetFocusedElement() is null)
        {
            _owner.Focus(); // it went with the window of the toolbar
        }
    }

    private void CancelDrag()
    {
        _drag?.Shadow.Close();
        _drag = null;
    }

    private ToolbarPlacement FindTarget(Drag drag, PointerEventArgs e)
    {
        PixelPoint screen = drag.Toolbar.PointToScreen(e.GetPosition(drag.Toolbar));
        Point point = _area.PointToClient(screen);
        Size area = _area.Bounds.Size;
        (ToolbarSide side, double distance) = new[]
        {
            (ToolbarSide.Top, point.Y),
            (ToolbarSide.Bottom, area.Height - point.Y),
            (ToolbarSide.Left, point.X),
            (ToolbarSide.Right, area.Width - point.X)
        }.MinBy(edge => edge.Item2);

        Point corner = point - drag.Start;

        // A little outside is still the edge.
        if (distance is > -EdgeDistance and < EdgeDistance)
        {
            return new ToolbarPlacement(true, side, corner.X, corner.Y);
        }

        PixelPoint position = _area.PointToScreen(corner);

        return new ToolbarPlacement(true, ToolbarSide.Floating, position.X, position.Y);
    }

    private sealed class Drag
    {
        public Drag(Toolbar toolbar, Point start)
        {
            Toolbar = toolbar;
            Start = start;
            Shadow = new Window
            {
                WindowDecorations = WindowDecorations.None,
                CanResize = false,
                ShowInTaskbar = false,
                ShowActivated = false,
                IsHitTestVisible = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                SizeToContent = SizeToContent.WidthAndHeight,
                Background = Brushes.Transparent,
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                Content = Outline
            };
        }

        public Toolbar Toolbar { get; }

        public Point Start { get; }

        public bool HasMoved { get; set; }

        /// <summary>Shows where the toolbar will go.</summary>
        public Window Shadow { get; }

        /// <summary>A window has a least size, the picture in it does not.</summary>
        public Border Outline { get; } = new()
        {
            Background = Brushes.DodgerBlue,
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
    }
}
