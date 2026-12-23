using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Views;

/// <summary>
/// Marks over the picture where the beam was when the program used a port (OUT cyan, IN green) or an interrupt came
/// (by the cursor yellow, by the sound orange, by a card magenta). Those of the frame being drawn are hollow. Pointing at them tells what they were.
/// </summary>
public sealed class PictureMarksLayer : Control
{
    private const double MarkSize = 5;

    private static readonly IBrush[] s_brushes =
    [
        new SolidColorBrush(Color.FromRgb(40, 220, 255)), new SolidColorBrush(Color.FromRgb(90, 230, 110)), new SolidColorBrush(Color.FromRgb(255, 220, 40)),
        new SolidColorBrush(Color.FromRgb(255, 130, 30)), new SolidColorBrush(Color.FromRgb(255, 80, 220))
    ];

    private static readonly IPen[] s_pens = [.. s_brushes.Select(brush => (IPen)new Pen(brush, 1.5))];
    private static readonly IPen s_outline = new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 1);

    public static readonly StyledProperty<IReadOnlyList<PictureMark>?> MarksProperty =
        AvaloniaProperty.Register<PictureMarksLayer, IReadOnlyList<PictureMark>?>(nameof(Marks));

    static PictureMarksLayer() => AffectsRender<PictureMarksLayer>(MarksProperty);

    public IReadOnlyList<PictureMark>? Marks
    {
        get => GetValue(MarksProperty);
        set => SetValue(MarksProperty, value);
    }

    private IReadOnlyList<PictureMark> CurrentMarks => Marks ?? [];

    public override void Render(DrawingContext context)
    {
        // Drawn everywhere so that pointing finds the layer; the pointer events still reach the display.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (CurrentMarks.Count == 0)
        {
            return;
        }

        (double scaleX, double scaleY) = Scale;
        foreach (PictureMark mark in CurrentMarks)
        {
            var rect = new Rect(mark.X * scaleX - MarkSize / 2 + scaleX * 4, (mark.Row + 0.5) * scaleY - MarkSize / 2, MarkSize, MarkSize);
            int kind = (int)mark.Kind;
            if (mark.IsThisFrame)
            {
                context.DrawRectangle(null, s_pens[kind], rect);
            }
            else
            {
                context.DrawRectangle(s_brushes[kind], s_outline, rect);
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point point = e.GetPosition(this);
        (double scaleX, double scaleY) = Scale;
        string[] under =
        [
            .. CurrentMarks
                .Where(mark => Math.Abs(mark.X * scaleX + scaleX * 4 - point.X) <= MarkSize && Math.Abs((mark.Row + 0.5) * scaleY - point.Y) <= MarkSize)
                .Take(8)
                .Select(mark => mark.Text + (mark.IsThisFrame ? " (this frame)" : string.Empty))
        ];
        ToolTip.SetTip(this, under.Length == 0 ? null : string.Join('\n', under));
        ToolTip.SetIsOpen(this, under.Length > 0);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ToolTip.SetIsOpen(this, false);
    }

    private (double X, double Y) Scale => (Bounds.Width / PortableTvcVideo.Width, Bounds.Height / PortableTvcVideo.Height);
}
