using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using YATE.Core.Emulation.Debugging;
using Avalonia.Media.TextFormatting;
using Avalonia.Interactivity;
using YATE.Core.Editing;

namespace YATE.AvaloniaHost.Views;

public sealed class HexEditorControl : Control
{
    public const int BytesPerLine = 16;
    private const double RowHeight = 20;
    private const double AddressWidth = 82;
    private const double HexColumnX = 102;
    private const double AsciiColumnX = 470;
    private const double CharWidth = 8;
    private const double HexCellWidth = 22;

    public static readonly StyledProperty<IHexEditorBuffer?> BufferProperty =
        AvaloniaProperty.Register<HexEditorControl, IHexEditorBuffer?>(nameof(Buffer));

    public static readonly StyledProperty<IBrush?> ForegroundBrushProperty =
        AvaloniaProperty.Register<HexEditorControl, IBrush?>(nameof(ForegroundBrush));

    public static readonly StyledProperty<IBrush?> MutedBrushProperty =
        AvaloniaProperty.Register<HexEditorControl, IBrush?>(nameof(MutedBrush));

    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<HexEditorControl, IBrush?>(nameof(AccentBrush));

    public static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<HexEditorControl, IBrush?>(nameof(SelectionBrush));

    public static readonly StyledProperty<IBrush?> BackgroundBrushProperty =
        AvaloniaProperty.Register<HexEditorControl, IBrush?>(nameof(BackgroundBrush));

    public static readonly StyledProperty<IBrush?> ChangedBrushProperty =
        AvaloniaProperty.Register<HexEditorControl, IBrush?>(nameof(ChangedBrush));

    /// <summary>The address shown for the first byte.</summary>
    public static readonly StyledProperty<int> BaseAddressProperty =
        AvaloniaProperty.Register<HexEditorControl, int>(nameof(BaseAddress));

    public static readonly StyledProperty<int> AddressDigitsProperty =
        AvaloniaProperty.Register<HexEditorControl, int>(nameof(AddressDigits), 6);

    private int _firstVisibleLine;
    private int _caretOffset;
    private int _pendingHighNibble = -1;
    private int? _selectionAnchor;
    private bool _isPointerSelecting;
    private HexEditorColumn _activeColumn = HexEditorColumn.Hex;

    static HexEditorControl()
    {
        AffectsRender<HexEditorControl>(
            BufferProperty,
            ForegroundBrushProperty,
            MutedBrushProperty,
            AccentBrushProperty,
            SelectionBrushProperty,
            BackgroundBrushProperty,
            ChangedBrushProperty,
            BaseAddressProperty,
            AddressDigitsProperty);
        FocusableProperty.OverrideDefaultValue<HexEditorControl>(true);
    }

    public HexEditorControl()
    {
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    public event EventHandler? ByteChanged;

    /// <summary>A typed byte was not written: it cannot be, or it is there already.</summary>
    public event EventHandler? WriteRefused;

    public event EventHandler? ScrollChanged;
    public event EventHandler? CaretChanged;
    public event Action<HexEditorPasteResult>? PasteCompleted;

    public int FirstVisibleLine => _firstVisibleLine;
    public int TotalLineCount => Buffer is { } buffer ? GetTotalLineCount(buffer) : 1;
    public int VisibleLineCount => GetVisibleLineCount();
    public int CaretOffset => _caretOffset;
    public byte CaretValue => Buffer is { } buffer && _caretOffset >= 0 && _caretOffset < buffer.Length
        ? buffer.ReadByte(_caretOffset)
        : (byte)0;
    public int PendingHighNibble => _pendingHighNibble;
    public bool IsAsciiEditing => _activeColumn == HexEditorColumn.Ascii;
    public bool HasSelection => _selectionAnchor is int anchor && anchor != _caretOffset;
    public int SelectionStart => HasSelection ? Math.Min(_selectionAnchor!.Value, _caretOffset) : _caretOffset;
    public int SelectionEnd => HasSelection ? Math.Max(_selectionAnchor!.Value, _caretOffset) : _caretOffset;
    public int SelectionLength => HasSelection ? SelectionEnd - SelectionStart + 1 : 0;

    public IHexEditorBuffer? Buffer
    {
        get => GetValue(BufferProperty);
        set => SetValue(BufferProperty, value);
    }

    public IBrush? ForegroundBrush
    {
        get => GetValue(ForegroundBrushProperty);
        set => SetValue(ForegroundBrushProperty, value);
    }

    public IBrush? MutedBrush
    {
        get => GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public IBrush? SelectionBrush
    {
        get => GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public IBrush? BackgroundBrush
    {
        get => GetValue(BackgroundBrushProperty);
        set => SetValue(BackgroundBrushProperty, value);
    }

    public IBrush? ChangedBrush
    {
        get => GetValue(ChangedBrushProperty);
        set => SetValue(ChangedBrushProperty, value);
    }

    public int BaseAddress
    {
        get => GetValue(BaseAddressProperty);
        set => SetValue(BaseAddressProperty, value);
    }

    public int AddressDigits
    {
        get => GetValue(AddressDigitsProperty);
        set => SetValue(AddressDigitsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BufferProperty)
        {
            _firstVisibleLine = 0;
            _caretOffset = 0;
            _pendingHighNibble = -1;
            _selectionAnchor = null;
            _activeColumn = HexEditorColumn.Hex;
            RaiseScrollChanged();
            RaiseCaretChanged();
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ClampFirstVisibleLine();
        RaiseScrollChanged();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        context.DrawRectangle(BackgroundBrush ?? Brushes.Transparent, null, bounds);

        IHexEditorBuffer? buffer = Buffer;
        if (buffer is null || buffer.Length == 0)
        {
            DrawText(context, "No file content", new Point(8, 8), MutedBrush ?? Brushes.Gray);
            return;
        }

        int visibleLineCount = GetVisibleLineCount();
        int totalLineCount = GetTotalLineCount(buffer);
        _firstVisibleLine = Math.Clamp(_firstVisibleLine, 0, Math.Max(0, totalLineCount - visibleLineCount));

        int startLine = _firstVisibleLine;
        int endLine = Math.Min(totalLineCount, startLine + visibleLineCount);
        IBrush foreground = ForegroundBrush ?? Brushes.White;
        IBrush muted = MutedBrush ?? Brushes.Gray;
        IBrush accent = AccentBrush ?? Brushes.DeepSkyBlue;
        IBrush selection = SelectionBrush ?? new SolidColorBrush(Color.FromArgb(90, 80, 140, 200));
        IBrush changed = ChangedBrush ?? Brushes.Orange;
        IHexEditorHeat? heat = buffer is IHexEditorHeat { HasHeat: true } warm ? warm : null;

        for (int line = startLine; line < endLine; line++)
        {
            double y = (line - startLine) * RowHeight;
            int lineOffset = line * BytesPerLine;
            DrawText(context, (BaseAddress + lineOffset).ToString($"X{AddressDigits}", CultureInfo.InvariantCulture), new Point(10, y + 2), accent);

            for (int column = 0; column < BytesPerLine; column++)
            {
                int offset = lineOffset + column;
                if (offset >= buffer.Length)
                {
                    break;
                }

                double hexX = HexColumnX + column * HexCellWidth;
                double asciiX = AsciiColumnX + column * CharWidth;
                if (heat?.GetHeat(offset) is { Kind: not MemoryAccessKind.None } tint)
                {
                    context.DrawRectangle(HeatBrush(tint.Kind, tint.Strength), null, new Rect(hexX - 2, y + 1, 20, RowHeight - 2));
                }

                if (IsOffsetSelected(offset))
                {
                    context.DrawRectangle(selection, null, new Rect(hexX - 2, y + 1, 20, RowHeight - 2));
                    context.DrawRectangle(selection, null, new Rect(asciiX - 1, y + 1, CharWidth + 2, RowHeight - 2));
                }

                if (offset == _caretOffset && IsFocused)
                {
                    Rect selectionRect = _activeColumn == HexEditorColumn.Hex
                        ? new Rect(hexX - 2, y + 1, 20, RowHeight - 2)
                        : new Rect(asciiX - 1, y + 1, CharWidth + 2, RowHeight - 2);
                    context.DrawRectangle(selection, null, selectionRect);
                }

                byte value = buffer.ReadByte(offset);
                bool byteChanged = buffer.TracksChangedBytes && buffer.IsByteChanged(offset);
                IBrush byteBrush = byteChanged ? changed : foreground;
                IBrush asciiBrush = byteChanged ? changed : muted;
                if (offset == _caretOffset && IsFocused && _pendingHighNibble >= 0)
                {
                    DrawText(context, $"{_pendingHighNibble:X}_", new Point(hexX, y + 2), accent);
                    context.DrawRectangle(accent, null, new Rect(hexX - 2, y + RowHeight - 4, 20, 2));
                }
                else
                {
                    DrawText(context, value.ToString("X2", CultureInfo.InvariantCulture), new Point(hexX, y + 2), byteBrush);
                }

                DrawText(context, ToAscii(value), new Point(asciiX, y + 2), offset == _caretOffset && IsFocused && _activeColumn == HexEditorColumn.Ascii ? accent : asciiBrush);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        _isPointerSelecting = true;
        SetCaretFromPoint(e.GetPosition(this), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isPointerSelecting || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        SetCaretFromPoint(e.GetPosition(this), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _isPointerSelecting = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ScrollLines(e.Delta.Y < 0 ? 3 : -3);
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || Buffer is null)
        {
            return;
        }

        ToggleActiveColumn();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (Buffer is not { } buffer)
        {
            return;
        }

        int oldOffset = _caretOffset;
        bool extendSelection = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Left:
                PrepareSelectionForNavigation(extendSelection);
                MoveCaret(-1);
                break;
            case Key.Right:
                PrepareSelectionForNavigation(extendSelection);
                MoveCaret(1);
                break;
            case Key.Up:
                PrepareSelectionForNavigation(extendSelection);
                MoveCaret(-BytesPerLine);
                break;
            case Key.Down:
                PrepareSelectionForNavigation(extendSelection);
                MoveCaret(BytesPerLine);
                break;
            case Key.PageUp:
                PrepareSelectionForNavigation(extendSelection);
                MoveCaret(-GetVisibleLineCount() * BytesPerLine);
                break;
            case Key.PageDown:
                PrepareSelectionForNavigation(extendSelection);
                MoveCaret(GetVisibleLineCount() * BytesPerLine);
                break;
            case Key.Home:
                PrepareSelectionForNavigation(extendSelection);
                _caretOffset = 0;
                break;
            case Key.End:
                PrepareSelectionForNavigation(extendSelection);
                _caretOffset = Math.Max(0, buffer.Length - 1);
                break;
            default:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
                {
                    if (e.Key == Key.A)
                    {
                        SelectAllBytes();
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.C)
                    {
                        _ = CopySelectionToClipboardAsync();
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.V)
                    {
                        _ = PasteFromClipboardAsync();
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.Z)
                    {
                        UndoEdit();
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.Y)
                    {
                        RedoEdit();
                        e.Handled = true;
                        return;
                    }
                }

                if (_activeColumn == HexEditorColumn.Hex && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0 && TryGetHexDigit(e.Key, out int digit))
                {
                    EditHexDigit(buffer, digit);
                    e.Handled = true;
                    return;
                }

                return;
        }

        if (_caretOffset != oldOffset)
        {
            _pendingHighNibble = -1;
            EnsureCaretVisible();
            RaiseCaretChanged();
            InvalidateVisual();
        }

        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);

        if (_activeColumn != HexEditorColumn.Ascii || Buffer is not { } buffer || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        foreach (char character in e.Text)
        {
            if (!TryWriteAsciiCharacter(buffer, character))
            {
                break;
            }
        }

        e.Handled = true;
    }

    private void EditHexDigit(IHexEditorBuffer buffer, int digit)
    {
        ClearSelection();
        if (_pendingHighNibble < 0)
        {
            _pendingHighNibble = digit;
            RaiseCaretChanged();
        }
        else
        {
            byte value = (byte)((_pendingHighNibble << 4) | digit);
            _pendingHighNibble = -1;
            WriteByteAndMove(buffer, value);
        }

        InvalidateVisual();
    }

    private void WriteByteAndMove(IHexEditorBuffer buffer, byte value)
    {
        bool written = buffer.WriteByte(_caretOffset, value);
        if (written)
        {
            ByteChanged?.Invoke(this, EventArgs.Empty);
        }

        MoveCaret(1);
        RaiseCaretChanged();
        if (!written)
        {
            WriteRefused?.Invoke(this, EventArgs.Empty);
        }
    }

    private void MoveCaret(int delta)
    {
        if (Buffer is not { } buffer || buffer.Length == 0)
        {
            return;
        }

        _caretOffset = Math.Clamp(_caretOffset + delta, 0, buffer.Length - 1);
        EnsureCaretVisible();
    }

    private bool TryWriteAsciiCharacter(IHexEditorBuffer buffer, char character)
    {
        if (character < 32 || character > 255)
        {
            return false;
        }

        ClearSelection();
        _pendingHighNibble = -1;
        WriteByteAndMove(buffer, (byte)character);
        InvalidateVisual();
        return true;
    }

    private void SetCaretFromPoint(Point point, bool extendSelection)
    {
        if (Buffer is not { } buffer || buffer.Length == 0)
        {
            return;
        }

        int oldOffset = _caretOffset;
        int line = _firstVisibleLine + Math.Max(0, (int)(point.Y / RowHeight));
        int column;
        if (point.X >= AsciiColumnX)
        {
            _activeColumn = HexEditorColumn.Ascii;
            column = Math.Max(0, (int)((point.X - AsciiColumnX) / CharWidth));
        }
        else
        {
            _activeColumn = HexEditorColumn.Hex;
            column = Math.Max(0, (int)((point.X - HexColumnX) / HexCellWidth));
        }

        if (extendSelection && _selectionAnchor is null)
        {
            _selectionAnchor = oldOffset;
        }
        else if (!extendSelection)
        {
            _selectionAnchor = null;
        }

        _caretOffset = Math.Clamp(line * BytesPerLine + Math.Min(BytesPerLine - 1, column), 0, buffer.Length - 1);
        _pendingHighNibble = -1;
        EnsureCaretVisible();
        RaiseCaretChanged();
        InvalidateVisual();
    }

    public void ToggleActiveColumn()
    {
        _activeColumn = _activeColumn == HexEditorColumn.Hex
            ? HexEditorColumn.Ascii
            : HexEditorColumn.Hex;
        _pendingHighNibble = -1;
        RaiseCaretChanged();
        InvalidateVisual();
    }

    private void PrepareSelectionForNavigation(bool extendSelection)
    {
        if (extendSelection)
        {
            _selectionAnchor ??= _caretOffset;
        }
        else
        {
            _selectionAnchor = null;
        }
    }

    private bool IsOffsetSelected(int offset)
    {
        return HasSelection && offset >= SelectionStart && offset <= SelectionEnd;
    }

    private void ClearSelection()
    {
        _selectionAnchor = null;
    }

    public void SelectAllBytes()
    {
        if (Buffer is not { } buffer)
        {
            return;
        }

        _selectionAnchor = 0;
        _caretOffset = Math.Max(0, buffer.Length - 1);
        _pendingHighNibble = -1;
        EnsureCaretVisible();
        RaiseCaretChanged();
        InvalidateVisual();
    }

    public bool TryGoToOffset(int offset, int selectionLength = 0)
    {
        if (Buffer is not { } buffer || buffer.Length == 0 || offset < 0 || offset >= buffer.Length)
        {
            return false;
        }

        _caretOffset = offset;
        _selectionAnchor = selectionLength > 1
            ? Math.Clamp(offset + selectionLength - 1, 0, buffer.Length - 1)
            : null;
        _pendingHighNibble = -1;
        EnsureCaretVisible();
        RaiseCaretChanged();
        InvalidateVisual();
        return true;
    }

    public int FindBytes(ReadOnlySpan<byte> pattern, bool forward)
    {
        if (Buffer is not { } buffer || buffer.Length == 0 || pattern.Length == 0 || pattern.Length > buffer.Length)
        {
            return -1;
        }

        int startOffset = forward
            ? Math.Min(buffer.Length - 1, _caretOffset + 1)
            : Math.Max(0, _caretOffset - 1);
        int foundOffset = forward
            ? FindBytesForward(buffer, pattern, startOffset)
            : FindBytesBackward(buffer, pattern, startOffset);
        if (foundOffset < 0)
        {
            foundOffset = forward
                ? FindBytesForward(buffer, pattern, 0)
                : FindBytesBackward(buffer, pattern, buffer.Length - 1);
        }

        if (foundOffset >= 0)
        {
            TryGoToOffset(foundOffset, pattern.Length);
        }

        return foundOffset;
    }

    public Task CopySelectionToClipboardAsync()
    {
        return CopySelectionToClipboardAsync(_activeColumn == HexEditorColumn.Ascii
            ? HexEditorCopyFormat.Ascii
            : HexEditorCopyFormat.Hex);
    }

    public async Task CopySelectionToClipboardAsync(HexEditorCopyFormat format)
    {
        if (Buffer is not { } buffer)
        {
            return;
        }

        int start = HasSelection ? SelectionStart : _caretOffset;
        int end = HasSelection ? SelectionEnd : _caretOffset;
        byte[] bytes = Enumerable.Range(start, end - start + 1)
            .Select(offset => buffer.ReadByte(offset))
            .ToArray();
        string text = format == HexEditorCopyFormat.Ascii
            ? Encoding.Latin1.GetString(bytes)
            : string.Join(" ", bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is not null)
        {
            await topLevel.Clipboard.SetValueAsync(DataFormat.Text, text);
        }
    }

    public async Task<HexEditorPasteResult> PasteFromClipboardAsync()
    {
        if (Buffer is not { } buffer)
        {
            return HexEditorPasteResult.Empty;
        }

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        string? text = topLevel?.Clipboard is null
            ? null
            : await topLevel.Clipboard.TryGetValueAsync(DataFormat.Text);
        if (string.IsNullOrEmpty(text))
        {
            return HexEditorPasteResult.Empty;
        }

        byte[] bytes = _activeColumn == HexEditorColumn.Ascii
            ? Encoding.Latin1.GetBytes(text.Where(character => character <= 255).ToArray())
            : ParseHexBytes(text);
        if (bytes.Length == 0)
        {
            return HexEditorPasteResult.Empty;
        }

        int start = HasSelection ? SelectionStart : _caretOffset;
        int appliedLength = Math.Min(bytes.Length, buffer.Length - start);
        if (buffer.WriteBytes(start, bytes))
        {
            ByteChanged?.Invoke(this, EventArgs.Empty);
        }

        ClearSelection();
        _pendingHighNibble = -1;
        _caretOffset = Math.Clamp(start + Math.Max(1, appliedLength) - 1, 0, Math.Max(0, buffer.Length - 1));
        EnsureCaretVisible();
        RaiseCaretChanged();
        InvalidateVisual();
        var result = new HexEditorPasteResult(bytes.Length, appliedLength);
        PasteCompleted?.Invoke(result);
        return result;
    }

    public void UndoEdit()
    {
        if (Buffer is not { } buffer)
        {
            return;
        }

        if (!buffer.Undo())
        {
            return;
        }

        _pendingHighNibble = -1;
        ClearSelection();
        ByteChanged?.Invoke(this, EventArgs.Empty);
        RaiseCaretChanged();
        InvalidateVisual();
    }

    public void RedoEdit()
    {
        if (Buffer is not { } buffer)
        {
            return;
        }

        if (!buffer.Redo())
        {
            return;
        }

        _pendingHighNibble = -1;
        ClearSelection();
        ByteChanged?.Invoke(this, EventArgs.Empty);
        RaiseCaretChanged();
        InvalidateVisual();
    }

    private static byte[] ParseHexBytes(string text)
    {
        string hexText = new(text.Where(Uri.IsHexDigit).ToArray());
        int byteCount = hexText.Length / 2;
        byte[] bytes = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            bytes[i] = byte.Parse(hexText.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return bytes;
    }

    private static int FindBytesForward(IHexEditorBuffer buffer, ReadOnlySpan<byte> pattern, int startOffset)
    {
        int lastStartOffset = buffer.Length - pattern.Length;
        for (int offset = startOffset; offset <= lastStartOffset; offset++)
        {
            if (MatchesAt(buffer, pattern, offset))
            {
                return offset;
            }
        }

        return -1;
    }

    private static int FindBytesBackward(IHexEditorBuffer buffer, ReadOnlySpan<byte> pattern, int startOffset)
    {
        int offset = Math.Min(startOffset, buffer.Length - pattern.Length);
        for (; offset >= 0; offset--)
        {
            if (MatchesAt(buffer, pattern, offset))
            {
                return offset;
            }
        }

        return -1;
    }

    private static bool MatchesAt(IHexEditorBuffer buffer, ReadOnlySpan<byte> pattern, int offset)
    {
        for (int index = 0; index < pattern.Length; index++)
        {
            if (buffer.ReadByte(offset + index) != pattern[index])
            {
                return false;
            }
        }

        return true;
    }

    private void ScrollLines(int delta)
    {
        if (Buffer is not { } buffer)
        {
            return;
        }

        int maximumFirstLine = Math.Max(0, GetTotalLineCount(buffer) - GetVisibleLineCount());
        SetFirstVisibleLine(Math.Clamp(_firstVisibleLine + delta, 0, maximumFirstLine));
    }

    public void SetFirstVisibleLine(int firstVisibleLine)
    {
        if (Buffer is not { } buffer)
        {
            return;
        }

        int maximumFirstLine = Math.Max(0, GetTotalLineCount(buffer) - GetVisibleLineCount());
        int clampedLine = Math.Clamp(firstVisibleLine, 0, maximumFirstLine);
        if (_firstVisibleLine == clampedLine)
        {
            return;
        }

        _firstVisibleLine = clampedLine;
        RaiseScrollChanged();
        InvalidateVisual();
    }

    private void EnsureCaretVisible()
    {
        int caretLine = _caretOffset / BytesPerLine;
        int visibleLines = GetVisibleLineCount();
        if (caretLine < _firstVisibleLine)
        {
            _firstVisibleLine = caretLine;
            RaiseScrollChanged();
        }
        else if (caretLine >= _firstVisibleLine + visibleLines)
        {
            _firstVisibleLine = Math.Max(0, caretLine - visibleLines + 1);
            RaiseScrollChanged();
        }
    }

    private int GetVisibleLineCount()
    {
        return Math.Max(1, (int)Math.Ceiling(Bounds.Height / RowHeight));
    }

    private void ClampFirstVisibleLine()
    {
        if (Buffer is not { } buffer)
        {
            _firstVisibleLine = 0;
            return;
        }

        _firstVisibleLine = Math.Clamp(_firstVisibleLine, 0, Math.Max(0, GetTotalLineCount(buffer) - GetVisibleLineCount()));
    }

    private void RaiseScrollChanged()
    {
        ScrollChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseCaretChanged()
    {
        CaretChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int GetTotalLineCount(IHexEditorBuffer buffer)
    {
        return Math.Max(1, (buffer.Length + BytesPerLine - 1) / BytesPerLine);
    }

    private static bool TryGetHexDigit(Key key, out int digit)
    {
        digit = key switch
        {
            >= Key.D0 and <= Key.D9 => key - Key.D0,
            >= Key.NumPad0 and <= Key.NumPad9 => key - Key.NumPad0,
            >= Key.A and <= Key.F => key - Key.A + 10,
            _ => -1
        };

        return digit >= 0;
    }


    // Execution red, reads green, writes magenta, as in FreeTVC; 16 steps of fading are enough.
    private static readonly IBrush[][] s_heatBrushes =
    [
        [], Shades(Color.FromRgb(230, 60, 60)), Shades(Color.FromRgb(60, 190, 90)), Shades(Color.FromRgb(210, 70, 210))
    ];

    private static IBrush[] Shades(Color color) =>
        [.. Enumerable.Range(0, 16).Select(i => (IBrush)new SolidColorBrush(Color.FromArgb((byte)(40 + i * 10), color.R, color.G, color.B)))];

    private static IBrush HeatBrush(MemoryAccessKind kind, float strength) => s_heatBrushes[(int)kind][Math.Clamp((int)(strength * 16), 0, 15)];

    private static string ToAscii(byte value)
    {
        return value is >= 32 and < 127 ? ((char)value).ToString() : ".";
    }

    private static void DrawText(DrawingContext context, string text, Point origin, IBrush brush)
    {
        var layout = new TextLayout(
            text,
            new Typeface("Consolas"),
            13,
            brush,
            maxWidth: double.PositiveInfinity,
            maxHeight: double.PositiveInfinity);
        layout.Draw(context, origin);
    }

    private enum HexEditorColumn
    {
        Hex,
        Ascii
    }
}

public enum HexEditorCopyFormat
{
    Hex,
    Ascii
}

public readonly record struct HexEditorPasteResult(int RequestedLength, int AppliedLength)
{
    public static HexEditorPasteResult Empty { get; } = new(0, 0);
    public bool HasData => RequestedLength > 0;
    public bool WasTruncated => AppliedLength < RequestedLength;
}
