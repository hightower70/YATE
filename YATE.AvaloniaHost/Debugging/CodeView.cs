using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using YATE.AvaloniaHost.Commands;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>
/// Shows <see cref="ICodeRows"/>: a margin with breakpoints, then text in columns. It draws only the lines that are
/// visible, so a list can be as long as the memory. Left and Right scroll sideways.
/// </summary>
public sealed class CodeView : Grid
{
    private const double RowHeight = 18;
    private const double MarginWidth = 22;
    private const double TextSize = 13;
    private const int WheelRows = 3;
    private const int SidewaysColumns = 8;
    private const int ContextRows = 3;

    private readonly Canvas _canvas;
    private readonly ScrollBar _scrollBar = new() { Orientation = Avalonia.Layout.Orientation.Vertical, Width = 16, SmallChange = 1 };
    private ICodeRows? _rows;
    private int _firstRow;
    private int _firstRowKey;
    private int _firstColumn;
    private int _caret = -1;
    private int _caretKey;
    private int _anchor = -1;
    private int _anchorKey;

    public CodeView()
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        _canvas = new Canvas(this);
        SetColumn(_scrollBar, 1);
        Children.Add(_canvas);
        Children.Add(_scrollBar);
        _scrollBar.ValueChanged += (_, _) => ScrollTo((int)Math.Round(_scrollBar.Value));
    }

    public ICodeRows? Rows
    {
        get => _rows;
        set
        {
            if (ReferenceEquals(_rows, value))
            {
                return;
            }

            if (_rows is not null)
            {
                _rows.RowsChanged -= OnRowsChanged;
                _rows.RowRequested -= OnRowRequested;
            }

            _rows = value;
            _firstRow = 0;
            _caret = _anchor = -1;
            if (_rows is not null)
            {
                _rows.RowsChanged += OnRowsChanged;
                _rows.RowRequested += OnRowRequested;
            }

            Update();
        }
    }

    /// <summary>The line of the caret, or -1.</summary>
    public int CaretRow => _caret;

    private int RowCount => _rows?.RowCount ?? 0;

    /// <summary>Complete lines.</summary>
    private int VisibleRows => Math.Max(1, (int)(_canvas.Bounds.Height / RowHeight));

    public void FocusRows() => _canvas.Focus();

    public string GetSelectedText()
    {
        if (_rows is null || _caret < 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder();
        for (int row = Math.Min(_caret, _anchor); row <= Math.Max(_caret, _anchor); row++)
        {
            var line = new StringBuilder();
            foreach (CodeText part in _rows.GetRow(row).Texts.Where(part => part.Text.Length > 0))
            {
                line.Append(' ', Math.Max(line.Length == 0 ? 0 : 1, part.Column - line.Length)).Append(part.Text);
            }

            text.AppendLine(line.ToString().TrimEnd());
        }

        return text.ToString();
    }

    public async void CopySelection()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && GetSelectedText() is { Length: > 0 } text)
        {
            await clipboard.SetValueAsync(DataFormat.Text, text);
        }
    }

    private void OnRowsChanged()
    {
        if (RowCount == 0)
        {
            _firstRow = 0;
            _caret = _anchor = -1;
        }
        else
        {
            _firstRow = Math.Max(0, _rows!.FindRow(_firstRowKey));
            _caret = _caret < 0 ? -1 : _rows.FindRow(_caretKey);
            _anchor = _caret < 0 ? -1 : Math.Max(0, _rows.FindRow(_anchorKey));
        }

        Update();
        NotifySelection();
    }

    private void OnRowRequested(int row)
    {
        Select(row, extend: false);
        if (row < _firstRow || row >= _firstRow + VisibleRows)
        {
            ScrollTo(row - Math.Min(ContextRows, VisibleRows / 2));
        }
    }

    private void Select(int row, bool extend)
    {
        if (RowCount == 0)
        {
            return;
        }

        _caret = Math.Clamp(row, 0, RowCount - 1);
        _caretKey = _rows!.GetRowKey(_caret);
        if (!extend || _anchor < 0)
        {
            _anchor = _caret;
            _anchorKey = _caretKey;
        }

        NotifySelection();
        _canvas.InvalidateVisual();
    }

    private void NotifySelection() => _rows?.SelectionChanged(Math.Min(_caret, _anchor), Math.Max(_caret, _anchor));

    private void MoveCaret(int row, bool extend)
    {
        Select(row, extend);
        if (_caret < _firstRow)
        {
            ScrollTo(_caret);
        }
        else if (_caret >= _firstRow + VisibleRows)
        {
            ScrollTo(_caret - VisibleRows + 1);
        }
    }

    private void ScrollTo(int row)
    {
        int first = Math.Clamp(row, 0, Math.Max(0, RowCount - VisibleRows));
        if (first != _firstRow)
        {
            _firstRow = first;
            Update();
        }
    }

    private void ScrollSideways(int columns)
    {
        _firstColumn = Math.Max(0, _firstColumn + columns);
        _canvas.InvalidateVisual();
    }

    private void Update()
    {
        if (RowCount > 0)
        {
            _firstRow = Math.Clamp(_firstRow, 0, Math.Max(0, RowCount - VisibleRows));
            _firstRowKey = _rows!.GetRowKey(_firstRow);
        }

        int first = _firstRow; // changing the maximum can change the value
        _scrollBar.ViewportSize = VisibleRows;
        _scrollBar.LargeChange = VisibleRows;
        _scrollBar.Maximum = Math.Max(0, RowCount - VisibleRows);
        _scrollBar.Value = first;
        _canvas.InvalidateVisual();
    }

    private IBrush GetBrush(string name, IBrush fallback) =>
        this.TryFindResource(name, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : fallback;

    /// <summary>Draws the lines and takes the input.</summary>
    private sealed class Canvas : Control
    {
        private readonly CodeView _view;

        public Canvas(CodeView view)
        {
            _view = view;
            Focusable = true;
            ClipToBounds = true;
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(_view.GetBrush("YatePanelBackgroundBrush", Brushes.White), null, new Rect(Bounds.Size));
            context.DrawRectangle(_view.GetBrush("YateRegisterSectionBackgroundBrush", Brushes.LightGray), null, new Rect(0, 0, MarginWidth, Bounds.Height));
            if (_view._rows is not { } rows)
            {
                return;
            }

            IBrush selected = _view.GetBrush("YateDockAccentBrush", Brushes.SteelBlue);
            IBrush current = _view.GetBrush("YateExecutionCurrentInstructionBrush", Brushes.Orange);
            var typeface = new Typeface("Consolas, Cascadia Mono, monospace");
            double characterWidth = CreateText("0000000000", typeface, Brushes.Black).Width / 10;
            int last = Math.Min(rows.RowCount, _view._firstRow + (int)Math.Ceiling(Bounds.Height / RowHeight));
            for (int row = _view._firstRow; row < last; row++)
            {
                CodeRow line = rows.GetRow(row);
                double y = (row - _view._firstRow) * RowHeight;
                var area = new Rect(MarginWidth, y, Math.Max(0, Bounds.Width - MarginWidth), RowHeight);
                bool isSelected = _view._caret >= 0 && row >= Math.Min(_view._caret, _view._anchor) && row <= Math.Max(_view._caret, _view._anchor);
                if (line.IsCurrent)
                {
                    context.DrawRectangle(current, null, area);
                }
                else if (isSelected)
                {
                    using (context.PushOpacity(IsFocused ? 0.45 : 0.2))
                    {
                        context.DrawRectangle(selected, null, area);
                    }
                }

                if (line.IsCurrent && isSelected)
                {
                    context.DrawRectangle(null, new Pen(selected, 1), area.Deflate(0.5));
                }

                BreakpointGlyph.Draw(context, line.Mark, new Rect(0, y, MarginWidth, RowHeight));
                using (context.PushClip(area))
                {
                    foreach (CodeText part in line.Texts)
                    {
                        if (part.Text.Length > 0)
                        {
                            double x = MarginWidth + 6 + (part.Column - _view._firstColumn) * characterWidth;
                            context.DrawText(CreateText(part.Text, typeface, line.IsCurrent ? Brushes.White : GetBrush(part.Kind)), new Point(x, y + 1));
                        }
                    }
                }
            }
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            _view.Update();
        }

        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            InvalidateVisual();
        }

        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            InvalidateVisual();
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            int row = GetRow(e.GetPosition(this));
            if (row >= _view.RowCount || _view._rows is not { } rows)
            {
                return;
            }

            PointerPointProperties button = e.GetCurrentPoint(this).Properties;
            bool isInSelection = row >= Math.Min(_view._caret, _view._anchor) && row <= Math.Max(_view._caret, _view._anchor);
            if (button.IsLeftButtonPressed || !isInSelection)
            {
                _view.Select(row, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            }

            if (button.IsLeftButtonPressed)
            {
                if (e.GetPosition(this).X < MarginWidth)
                {
                    rows.ToggleBreakpoint(row);
                }
                else if (e.ClickCount == 2)
                {
                    rows.Activate(row);
                }

                e.Handled = true;
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.GetPosition(this).X >= MarginWidth && ReferenceEquals(e.Pointer.Captured, this))
            {
                _view.MoveCaret(GetRow(e.GetPosition(this)), extend: true);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
            {
                _view.ScrollSideways(e.Delta.X + e.Delta.Y < 0 ? SidewaysColumns : -SidewaysColumns);
            }
            else
            {
                _view.ScrollTo(_view._firstRow - (int)Math.Round(e.Delta.Y * WheelRows));
            }

            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_view._rows is not { } rows)
            {
                return;
            }

            bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            int caret = _view._caret;
            e.Handled = true;
            switch (Shortcuts.Current.FindCommand(e))
            {
                case ShortcutMap.ToggleBreakpoint when caret >= 0:
                    rows.ToggleBreakpoint(caret);
                    return;
                case ShortcutMap.RunToCaret when caret >= 0:
                    rows.RunTo(caret);
                    return;
                case ShortcutMap.FollowAddress when caret >= 0:
                    rows.Activate(caret);
                    return;
                case ShortcutMap.GoBack:
                    rows.GoBack();
                    return;
            }

            switch (e.Key)
            {
                case Key.Up:
                    _view.MoveCaret(caret - 1, extend);
                    break;
                case Key.Down:
                    _view.MoveCaret(caret + 1, extend);
                    break;
                case Key.PageUp:
                    _view.MoveCaret(caret - _view.VisibleRows, extend);
                    break;
                case Key.PageDown:
                    _view.MoveCaret(caret + _view.VisibleRows, extend);
                    break;
                case Key.Home:
                    _view.MoveCaret(0, extend);
                    break;
                case Key.End:
                    _view.MoveCaret(_view.RowCount - 1, extend);
                    break;
                case Key.Left:
                    _view.ScrollSideways(-SidewaysColumns);
                    break;
                case Key.Right:
                    _view.ScrollSideways(SidewaysColumns);
                    break;
                case Key.C when control:
                    _view.CopySelection();
                    break;
                default:
                    e.Handled = false;
                    break;
            }
        }

        private int GetRow(Point position) => _view._firstRow + Math.Max(0, (int)Math.Floor(position.Y / RowHeight));

        private IBrush GetBrush(CodeTextKind kind) => kind switch
        {
            CodeTextKind.Address => _view.GetBrush("YateRegisterNameBrush", Brushes.OrangeRed),
            CodeTextKind.Label => _view.GetBrush("YateRegisterDecimalBrush", Brushes.Green),
            CodeTextKind.Instruction => _view.GetBrush("YateRegisterFlagValueBrush", Brushes.Blue),
            CodeTextKind.Muted => _view.GetBrush("YateMutedTextBrush", Brushes.Gray),
            _ => _view.GetBrush("YatePrimaryTextBrush", Brushes.Black)
        };

        private static FormattedText CreateText(string text, Typeface typeface, IBrush brush) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, TextSize, brush);
    }
}

/// <summary>The dot that marks a breakpoint, in lists of code and in the source editor.</summary>
internal static class BreakpointGlyph
{
    private static readonly IBrush Fill = new SolidColorBrush(Color.FromRgb(0xe5, 0x1c, 0x23)).ToImmutable();
    private static readonly IPen Outline = new Pen(Fill, 1.5).ToImmutable();

    public static void Draw(DrawingContext context, CodeMark mark, Rect area)
    {
        if (mark == CodeMark.None)
        {
            return;
        }

        double radius = Math.Min(area.Height, area.Width) * 0.3;
        context.DrawEllipse(mark == CodeMark.Breakpoint ? Fill : null, Outline, area.Center, radius, radius);
    }
}
