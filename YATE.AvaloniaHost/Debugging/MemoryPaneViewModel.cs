using System;
using System.Globalization;
using System.Linq;
using System.Text;
using YATE.Automation.Debugging;
using YATE.Core.Editing;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>Memory in hex. RAM can be edited, and bytes the program has changed are marked.</summary>
public sealed class MemoryPaneViewModel : DebugPaneViewModel
{
    private MemoryViewBuffer _buffer;
    private string _statusText = string.Empty;
    private int _caret;

    public MemoryPaneViewModel(DebuggerController debugger, string id, string title)
        : base(debugger, id, title)
    {
        Memory = new MemorySelectorViewModel(debugger.Session.Core.Memory);
        _buffer = CreateBuffer();
        Memory.Changed += ReplaceBuffer;
    }

    /// <summary>The bytes are others now.</summary>
    public event Action? BufferChanged;

    /// <summary>Asks the view to select a byte.</summary>
    public event Action<int>? OffsetRequested;

    public MemorySelectorViewModel Memory { get; }
    public IHexEditorBuffer Buffer => _buffer;
    public int BaseAddress => Memory.View.BaseAddress;

    /// <summary>Tints the bytes the program executed, read or wrote lately. The machine runs slower while it is on.</summary>
    public bool IsHeatOn
    {
        get => Debugger.Session.Debugger.Heat is not null;
        set
        {
            lock (Debugger.Session.SyncRoot)
            {
                if (value != IsHeatOn)
                {
                    Debugger.Session.Debugger.Heat = value ? new MemoryHeat() : null;
                }
            }

            Refresh();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>The place of the caret.</summary>
    public override string? State
    {
        get => GetPlace(_caret).ToString();
        set
        {
            if (value is not null && TvcAddress.TryParse(value, out TvcAddress place))
            {
                Memory.Select(place.Bank, place.Page);
                _caret = Math.Max(0, (Memory.View.Find(place) ?? BaseAddress) - BaseAddress);
            }
        }
    }

    public override void AttachView()
    {
        int caret = _caret;
        base.AttachView();
        OffsetRequested?.Invoke(caret);
    }

    public void GoTo(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            GoTo(Debugger.ParseAddress(text.Trim(), Memory.View));
        }
        catch (FormatException ex)
        {
            StatusText = ex.Message;
        }
    }

    public void GoTo(TvcAddress place)
    {
        ushort? address;
        lock (Debugger.Session.SyncRoot)
        {
            address = Memory.View.Find(place);
            if (address is null)
            {
                Memory.Select(place.Bank, place.Page);
                address = Memory.View.Find(place);
            }
        }

        if (address is { } found)
        {
            _caret = found - BaseAddress;
            OffsetRequested?.Invoke(_caret);
        }
        else
        {
            StatusText = $"{place} is not shown here.";
        }
    }

    /// <summary>The bytes to look for: hex bytes, or text in quotes. Null if it is neither.</summary>
    public byte[]? ParsePattern(string text)
    {
        text = text.Trim();
        if (text.Length > 2 && text[0] is '"' or '\'')
        {
            return Encoding.Latin1.GetBytes(text.Trim(text[0]));
        }

        string digits = string.Concat(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Length % 2 == 0 ? part : "0" + part));
        if (digits.Length > 0 && digits.All(char.IsAsciiHexDigit))
        {
            return Convert.FromHexString(digits);
        }

        StatusText = "Look for hex bytes, like CD 00 1A, or for text in quotes.";

        return null;
    }

    public void ReportNotFound() => StatusText = "Not found.";

    public void ReportReadOnly() => StatusText = "Only RAM can be changed here.";

    public void CaretChanged(int offset, int selectionLength)
    {
        if (!IsShown)
        {
            return; // a new view starts at 0
        }

        _caret = offset;
        byte value = _buffer.ReadByte(offset);
        int word = value | _buffer.ReadByte(offset + 1) << 8;
        string signed = value > 127 ? $" ({(sbyte)value})" : string.Empty;
        string selected = selectionLength > 1 ? $"   {selectionLength} bytes selected" : string.Empty;
        StatusText = string.Create(CultureInfo.InvariantCulture, $"{GetPlace(offset)}   {value:X2} = {value}{signed}   word {word:X4} = {word}{selected}");
    }

    /// <summary>Another window may show the same bytes.</summary>
    public void OnEdited() => Debugger.RefreshPanes();

    protected override void Refresh()
    {
        OnPropertyChanged(nameof(IsHeatOn));
        lock (Debugger.Session.SyncRoot)
        {
            Memory.UpdatePages();
            if (_buffer.View != Memory.View)
            {
                ReplaceBuffer();
            }

            _buffer.Refresh();
        }

        BufferChanged?.Invoke();
    }

    private void ReplaceBuffer()
    {
        _buffer = CreateBuffer();
        OnPropertyChanged(nameof(BaseAddress));
        OnPropertyChanged(nameof(Buffer));
        BufferChanged?.Invoke();
    }

    private TvcAddress GetPlace(int offset) => Memory.View.GetPlace((ushort)(BaseAddress + offset));

    private MemoryViewBuffer CreateBuffer() => new(Debugger.Session, Memory.View);
}
