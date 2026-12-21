using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace YATE.AvaloniaHost.Views;

/// <summary>Command buttons with a grip to move them. <see cref="ToolbarManager"/> puts them where they belong.</summary>
public sealed class Toolbar : StackPanel
{
    private readonly Rectangle _gripLine = new() { RadiusX = 1, RadiusY = 1 };

    public Toolbar()
    {
        Spacing = 2;
        _gripLine.Bind(Shape.FillProperty, _gripLine.GetResourceObservable("YateCommandBorderBrush"));
        Grip = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(4),
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = _gripLine
        };
        ToolTip.SetTip(Grip, "Drag to an edge of the window, or anywhere else to float");
        Children.Add(Grip);
        SetDirection(Orientation.Horizontal);
    }

    public Border Grip { get; }

    /// <summary>Where it would like to be along the edge.</summary>
    public double Offset { get; set; }

    public void SetDirection(Orientation orientation)
    {
        Orientation = orientation;
        (_gripLine.Width, _gripLine.Height) = orientation == Orientation.Horizontal ? (3, 20) : (20, 3);
        foreach (LayoutTransformControl text in Children.OfType<LayoutTransformControl>())
        {
            text.LayoutTransform = orientation == Orientation.Horizontal ? null : new RotateTransform(90);
        }

        foreach (Slider slider in Children.OfType<Slider>())
        {
            const double length = 90;
            slider.Orientation = orientation;
            (slider.Width, slider.Height) = orientation == Orientation.Horizontal ? (length, double.NaN) : (double.NaN, length);
        }
    }
}

/// <summary>The toolbars at one edge of the window, in the order of their offsets. Without any it takes no space.</summary>
public sealed class ToolbarTray : Panel
{
    public Orientation Orientation { get; set; }

    private IEnumerable<Toolbar> Toolbars => Children.OfType<Toolbar>().OrderBy(toolbar => toolbar.Offset);

    protected override Size MeasureOverride(Size availableSize)
    {
        double length = 0;
        double thickness = 0;
        foreach (Toolbar toolbar in Toolbars)
        {
            toolbar.Measure(Size.Infinity);
            length += Length(toolbar.DesiredSize);
            thickness = Math.Max(thickness, Orientation == Orientation.Horizontal ? toolbar.DesiredSize.Height : toolbar.DesiredSize.Width);
        }

        return ToSize(Math.Min(length, Length(availableSize)), thickness);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double thickness = Orientation == Orientation.Horizontal ? finalSize.Height : finalSize.Width;
        double remaining = Toolbars.Sum(toolbar => Length(toolbar.DesiredSize));
        double end = 0;
        foreach (Toolbar toolbar in Toolbars)
        {
            double length = Length(toolbar.DesiredSize);
            double start = Math.Max(end, Math.Min(toolbar.Offset, Length(finalSize) - remaining));
            toolbar.Arrange(new Rect(Orientation == Orientation.Horizontal ? new Point(start, 0) : new Point(0, start), ToSize(length, thickness)));
            end = start + length;
            remaining -= length;
        }

        return finalSize;
    }

    /// <summary>The offsets become the places where the toolbars are now.</summary>
    public void FixOffsets()
    {
        foreach (Toolbar toolbar in Children.OfType<Toolbar>())
        {
            toolbar.Offset = Orientation == Orientation.Horizontal ? toolbar.Bounds.X : toolbar.Bounds.Y;
        }
    }

    private double Length(Size size) => Orientation == Orientation.Horizontal ? size.Width : size.Height;

    private Size ToSize(double length, double thickness) =>
        Orientation == Orientation.Horizontal ? new Size(length, thickness) : new Size(thickness, length);
}
