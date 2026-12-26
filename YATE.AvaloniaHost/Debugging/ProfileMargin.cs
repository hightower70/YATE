using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>The profiler's times for the lines of an editor.</summary>
public interface IProfiledLines
{
    /// <summary>There is something to show; else the margin has no width.</summary>
    bool HasTimes { get; }

    /// <summary>The numbers are those with calls, not the line's own.</summary>
    bool ShowsTotal { get; }

    ProfileEntry? FindTimes(TextDocument document, DocumentLine line);
}

/// <summary>
/// A margin beside the lines of an editor with the share of the time that each takes, in a stronger colour the more it is. It is only there
/// while the profiler has measured something in the text.
/// </summary>
internal sealed class ProfileMargin : AbstractMargin
{
    private const double TextWidth = 46;
    private const double FontSize = 11;
    private const double LeastPercent = 0.05;

    private readonly Func<IProfiledLines?> _getLines;
    private bool _isShown;

    public ProfileMargin(TextEditor editor, Func<IProfiledLines?> getLines)
    {
        _getLines = getLines;
        editor.TextArea.LeftMargins.Insert(0, this);
        editor.TextArea.TextView.VisualLinesChanged += (_, _) => InvalidateVisual();
    }

    public void Refresh()
    {
        bool isShown = _getLines()?.HasTimes == true;
        if (isShown != _isShown)
        {
            _isShown = isShown;
            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(_isShown ? TextWidth : 0, 0);

    public override void Render(DrawingContext context)
    {
        if (!_isShown || TextView is not { VisualLinesValid: true, Document: { } document } textView || _getLines() is not { } lines)
        {
            return;
        }

        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size)); // so that the mouse finds it for the tip
        IBrush foreground = GetValue(TextElement.ForegroundProperty) ?? Brushes.Gray;
        IBrush heat = this.TryFindResource("YateExecutionCurrentInstructionBrush", ActualThemeVariant, out object? value) && value is IBrush brush
            ? brush
            : Brushes.Orange;
        foreach (VisualLine visual in textView.VisualLines)
        {
            if (lines.FindTimes(document, visual.FirstDocumentLine) is not { } times)
            {
                continue;
            }

            double percent = lines.ShowsTotal ? times.TotalPercent : times.Percent;
            var area = new Rect(0, visual.VisualTop - textView.VerticalOffset, TextWidth - 2, visual.Height);
            using (context.PushOpacity(Math.Clamp(Math.Sqrt(percent / 100), 0, 1) * 0.8))
            {
                context.DrawRectangle(heat, null, area);
            }

            var text = new FormattedText(
                percent < LeastPercent ? "·" : percent.ToString("0.0", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Typeface.Default, FontSize, foreground);
            context.DrawText(text, new Point(area.Right - text.Width - 3, area.Top + (area.Height - text.Height) / 2));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        string? tip = TextView is { Document: { } document } textView && _getLines() is { } lines &&
            textView.GetVisualLineFromVisualTop(e.GetPosition(textView).Y + textView.VerticalOffset) is { } line &&
            lines.FindTimes(document, line.FirstDocumentLine) is { } times
            ? $"Itself {times.Percent:0.00} %, with calls {times.TotalPercent:0.00} %, executed {times.Count:N0} times"
            : null;
        if (!Equals(ToolTip.GetTip(this), tip))
        {
            ToolTip.SetTip(this, tip);
        }
    }
}
