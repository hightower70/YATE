using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace YATE.AvaloniaExpansion.Controls;

public sealed class AudioOscilloscopeControl : Control
{
    public static readonly StyledProperty<short[]?> SamplesProperty =
        AvaloniaProperty.Register<AudioOscilloscopeControl, short[]?>(nameof(Samples));

    public static readonly StyledProperty<bool> TriggerEnabledProperty =
        AvaloniaProperty.Register<AudioOscilloscopeControl, bool>(nameof(TriggerEnabled), true);

    public static readonly StyledProperty<IBrush?> WaveformBrushProperty =
        AvaloniaProperty.Register<AudioOscilloscopeControl, IBrush?>(nameof(WaveformBrush));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<AudioOscilloscopeControl, IBrush?>(nameof(GridBrush));

    static AudioOscilloscopeControl()
    {
        AffectsRender<AudioOscilloscopeControl>(
            SamplesProperty,
            TriggerEnabledProperty,
            WaveformBrushProperty,
            GridBrushProperty);
    }

    public short[]? Samples
    {
        get => GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public bool TriggerEnabled
    {
        get => GetValue(TriggerEnabledProperty);
        set => SetValue(TriggerEnabledProperty, value);
    }

    public IBrush? WaveformBrush
    {
        get => GetValue(WaveformBrushProperty);
        set => SetValue(WaveformBrushProperty, value);
    }

    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        Rect bounds = Bounds;
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        var gridPen = new Pen(GridBrush ?? Brushes.DimGray, 1);
        var secondaryGridPen = new Pen(GridBrush ?? Brushes.DimGray, 1, DashStyle.DashDot);
        double midY = bounds.Height / 2.0;

        Rect border = new Rect(0, 0, bounds.Width - 1, bounds.Height - 1);
        context.DrawRectangle(null, gridPen, border);

        context.DrawLine(secondaryGridPen, new Point(0, bounds.Height / 4.0), new Point(bounds.Width, bounds.Height / 4.0));
        context.DrawLine(secondaryGridPen, new Point(0, 3 * bounds.Height / 4.0), new Point(bounds.Width, 3 * bounds.Height / 4.0));

        context.DrawLine(gridPen, new Point(0, midY), new Point(bounds.Width, midY));
        for (int i = 1; i < 4; i++)
        {
            double x = bounds.Width * i / 4.0;
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, bounds.Height));
        }

        for (int i = 0; i < 4; i++)
        {
            double x = bounds.Width * i / 4.0 + bounds.Width / 8;
            context.DrawLine(secondaryGridPen, new Point(x, 0), new Point(x, bounds.Height));
        }

        short[]? samples = Samples;
        if (samples is null || samples.Length < 2)
        {
            return;
        }

        int start = TriggerEnabled ? FindRisingZeroCrossing(samples) : 0;
        int drawableSamples = Math.Min(samples.Length - start, Math.Max(2, (int)bounds.Width));
        if (drawableSamples < 2)
        {
            return;
        }

        double xScale = bounds.Width / (drawableSamples - 1);
        double yScale = (bounds.Height * 0.45) / short.MaxValue;
        StreamGeometry geometry = new();
        using (StreamGeometryContext stream = geometry.Open())
        {
            stream.BeginFigure(new Point(0, midY - samples[start] * yScale), false);
            for (int i = 1; i < drawableSamples; i++)
            {
                stream.LineTo(new Point(i * xScale, midY - samples[start + i] * yScale));
            }
        }

        context.DrawGeometry(null, new Pen(WaveformBrush ?? Brushes.DeepSkyBlue, 1.5), geometry);
    }

    private static int FindRisingZeroCrossing(short[] samples)
    {
        for (int i = 1; i < samples.Length; i++)
        {
            if (samples[i - 1] < 0 && samples[i] >= 0)
            {
                return i;
            }
        }

        return 0;
    }
}
