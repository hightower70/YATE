using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using YATE.Automation.Debugging;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>
/// Adds the debugger to the source editor: a margin with breakpoints, which a click sets and removes, and the line that is
/// executed next. A breakpoint that no code belongs to yet is an empty circle.
/// </summary>
internal sealed class EditorDebugMarks : AbstractMargin, IBackgroundRenderer
{
    private const double MarginWidth = 20;

    private readonly TextEditor _editor;
    private readonly Func<AsmEditorPaneViewModel?> _getViewModel;

    public EditorDebugMarks(TextEditor editor, Func<AsmEditorPaneViewModel?> getViewModel)
    {
        _editor = editor;
        _getViewModel = getViewModel;
        Cursor = new Cursor(StandardCursorType.Arrow);
        editor.TextArea.LeftMargins.Insert(0, this);
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.TextArea.TextView.VisualLinesChanged += (_, _) => InvalidateVisual();
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Refresh()
    {
        InvalidateVisual();
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    /// <summary>Draws the background of the line that is executed next.</summary>
    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_getViewModel()?.ExecutionLine is not { } lineNumber || lineNumber > textView.Document?.LineCount || !textView.VisualLinesValid)
        {
            return;
        }

        VisualLine? line = textView.GetVisualLine(lineNumber);
        if (line is not null)
        {
            using (drawingContext.PushOpacity(0.55))
            {
                drawingContext.DrawRectangle(
                    GetBrush("YateExecutionCurrentInstructionBrush", Brushes.Orange), null,
                    new Rect(0, line.VisualTop - textView.VerticalOffset, textView.Bounds.Width, line.Height));
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(GetBrush("YateRegisterSectionBackgroundBrush", Brushes.LightGray), null, new Rect(Bounds.Size));
        if (TextView is not { VisualLinesValid: true } textView || _getViewModel()?.Breakpoints is not { Count: > 0 } breakpoints)
        {
            return;
        }

        Dictionary<int, SourceBreakpoint> byLine = breakpoints.GroupBy(b => b.Line).ToDictionary(group => group.Key, group => group.First());
        foreach (VisualLine line in textView.VisualLines)
        {
            if (byLine.TryGetValue(line.FirstDocumentLine.LineNumber, out SourceBreakpoint? breakpoint))
            {
                BreakpointGlyph.Draw(
                    context,
                    breakpoint is { IsEnabled: true, IsActive: true } ? CodeMark.Breakpoint : CodeMark.DisabledBreakpoint,
                    new Rect(0, line.VisualTop - textView.VerticalOffset, MarginWidth, line.Height));
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (TextView is { } textView && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            textView.GetVisualLineFromVisualTop(e.GetPosition(textView).Y + textView.VerticalOffset) is { } line)
        {
            _getViewModel()?.ToggleBreakpoint(line.FirstDocumentLine.LineNumber);
            e.Handled = true;
        }
    }

    /// <summary>From which line on the lines have moved after a change of the text, and by how many.</summary>
    public static (int Line, int Count) GetMovedLines(TextDocument document, DocumentChangeEventArgs change)
    {
        int count = CountLines(change.InsertedText.Text) - CountLines(change.RemovedText.Text);
        DocumentLine line = document.GetLineByOffset(change.Offset);

        // What is typed at the start of a line moves that line too.
        return (change.Offset == line.Offset ? line.LineNumber : line.LineNumber + 1, count);

        static int CountLines(string text) => text.Count(c => c == '\n');
    }

    private IBrush GetBrush(string name, IBrush fallback) =>
        this.TryFindResource(name, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : fallback;
}
