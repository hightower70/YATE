using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>
/// The debugger in the BASIC editor: a margin with the line breakpoints, which a click sets and removes, and the line the
/// interpreter runs, by the BASIC line number at the start of each text line.
/// </summary>
internal sealed class BasicEditorDebugMarks : AbstractMargin, IBackgroundRenderer
{
    private const double MarginWidth = 20;

    private readonly TextEditor _editor;
    private readonly ProfileMargin _profileMargin;
    private BasicEditorDebugState? _state;

    public BasicEditorDebugMarks(TextEditor editor)
    {
        _editor = editor;
        Cursor = new Cursor(StandardCursorType.Arrow);
        ToolTip.SetTip(this, "Click to set or remove a breakpoint on the BASIC line");
        editor.TextArea.LeftMargins.Insert(0, this);
        _profileMargin = new ProfileMargin(editor, () => _state);
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.TextArea.TextView.VisualLinesChanged += (_, _) => InvalidateVisual();
    }

    public KnownLayer Layer => KnownLayer.Background;

    /// <summary>Follows another state, the one of the view model the view shows now.</summary>
    public void Attach(BasicEditorDebugState? state)
    {
        if (_state is not null)
        {
            _state.Changed -= OnChanged;
            _state.TimesChanged -= _profileMargin.Refresh;
            _state.LineWanted -= ShowWantedLine;
        }

        _state = state;
        if (_state is not null)
        {
            _state.Changed += OnChanged;
            _state.TimesChanged += _profileMargin.Refresh;
            _state.LineWanted += ShowWantedLine;
            Avalonia.Threading.Dispatcher.UIThread.Post(ShowWantedLine, Avalonia.Threading.DispatcherPriority.Background); // when it has its text
        }

        _profileMargin.Refresh();
        Refresh();
    }

    private void ShowWantedLine()
    {
        if (_state?.TakeWantedLine() is { } line && FindTextLine(line) is { } textLine)
        {
            _editor.TextArea.Caret.Offset = textLine.Offset;
            _editor.ScrollToLine(textLine.LineNumber);
        }
    }

    private void OnChanged()
    {
        Refresh();
        if (_state?.ExecutionLine is { } line && FindTextLine(line) is { } textLine)
        {
            _editor.ScrollToLine(textLine.LineNumber);
        }
    }

    private void Refresh()
    {
        InvalidateVisual();
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    /// <summary>Draws the background of the line the interpreter runs.</summary>
    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_state?.ExecutionLine is not { } line || !textView.VisualLinesValid || textView.Document is null)
        {
            return;
        }

        foreach (VisualLine visual in textView.VisualLines)
        {
            if (LineNumberOf(textView.Document, visual.FirstDocumentLine) == line)
            {
                using (drawingContext.PushOpacity(0.55))
                {
                    drawingContext.DrawRectangle(
                        GetBrush("YateExecutionCurrentInstructionBrush", Brushes.Orange), null,
                        new Rect(0, visual.VisualTop - textView.VerticalOffset, textView.Bounds.Width, visual.Height));
                }

                return;
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(GetBrush("YateRegisterSectionBackgroundBrush", Brushes.LightGray), null, new Rect(Bounds.Size));
        if (TextView is not { VisualLinesValid: true, Document: { } document } textView || _state is not { } state)
        {
            return;
        }

        foreach (VisualLine visual in textView.VisualLines)
        {
            if (LineNumberOf(document, visual.FirstDocumentLine) is { } line && state.HasBreakpoint(line))
            {
                BreakpointGlyph.Draw(
                    context,
                    state.IsBreakpointEnabled(line) ? CodeMark.Breakpoint : CodeMark.DisabledBreakpoint,
                    new Rect(0, visual.VisualTop - textView.VerticalOffset, MarginWidth, visual.Height));
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (TextView is { Document: { } document } textView && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            textView.GetVisualLineFromVisualTop(e.GetPosition(textView).Y + textView.VerticalOffset) is { } line)
        {
            _state?.RequestToggle(document.GetText(line.FirstDocumentLine));
            e.Handled = true;
        }
    }

    private DocumentLine? FindTextLine(int basicLine)
    {
        if (_editor.Document is not { } document)
        {
            return null;
        }

        foreach (DocumentLine line in document.Lines)
        {
            if (LineNumberOf(document, line) == basicLine)
            {
                return line;
            }
        }

        return null;
    }

    private static int? LineNumberOf(TextDocument document, DocumentLine line) =>
        BasicEditorDebugState.GetLineNumber(document.GetText(line.Offset, Math.Min(line.Length, 16)));

    private IBrush GetBrush(string name, IBrush fallback) =>
        this.TryFindResource(name, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : fallback;
}
