using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>Memory as a picture. It follows the screen, or shows any other video page, sprites or character sets.</summary>
public sealed class VideoMemoryPaneViewModel : DebugPaneViewModel
{
    private bool _isFollowing = true;
    private bool _isUpdating;
    private int _bytesPerLine = MemoryPicture.ScreenBytesPerLine;
    private string _mode;
    private int _zoom = 1;
    private bool _inGrey;
    private ushort _address = 0x8000;
    private string _addressText = string.Empty;
    private string _statusText = string.Empty;
    private MemoryPicture? _picture;
    private int? _selected;
    private int? _hovered;
    private string? _message; // stays until the user does something else

    public VideoMemoryPaneViewModel(DebuggerController debugger)
        : base(debugger, "VideoMemory", "Video Memory")
    {
        _mode = Modes[0];
        Memory = new MemorySelectorViewModel(debugger.Session.Core.Memory);
        Memory.Select(TvcBank.Vid0, null);
        Memory.Changed += OnMemoryChanged;
    }

    public MemorySelectorViewModel Memory { get; }
    public IReadOnlyList<string> Modes { get; } = ["Current mode", "2 colours", "4 colours", "16 colours"];
    public IReadOnlyList<int> Zooms { get; } = [1, 2, 3, 4, 6, 8];

    /// <summary>Show the page and the place that is on the screen. Choosing something else switches it off.</summary>
    public bool IsFollowing
    {
        get => _isFollowing;
        set
        {
            if (SetProperty(ref _isFollowing, value))
            {
                RefreshIfShown();
            }
        }
    }

    public string AddressText
    {
        get => _addressText;
        private set => SetProperty(ref _addressText, value);
    }

    public int BytesPerLine
    {
        get => _bytesPerLine;
        set
        {
            if (SetProperty(ref _bytesPerLine, Math.Clamp(value, 1, MemoryPicture.MaxBytesPerLine)))
            {
                StopFollowing();
            }
        }
    }

    public string Mode
    {
        get => _mode;
        set
        {
            if (value is not null && SetProperty(ref _mode, value))
            {
                RefreshIfShown();
            }
        }
    }

    public int Zoom
    {
        get => _zoom;
        set
        {
            if (Zooms.Contains(value))
            {
                SetProperty(ref _zoom, value);
            }
        }
    }

    public bool InGrey
    {
        get => _inGrey;
        set
        {
            if (SetProperty(ref _inGrey, value))
            {
                RefreshIfShown();
            }
        }
    }

    public MemoryPicture? Picture
    {
        get => _picture;
        private set => SetProperty(ref _picture, value);
    }

    /// <summary>The byte that was clicked, counted from the upper left.</summary>
    public int? Selected
    {
        get => _selected;
        private set => SetProperty(ref _selected, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public override string? State
    {
        get => string.Create(
            CultureInfo.InvariantCulture,
            $"{IsFollowing}|{Memory.View.GetPlace(_address)}|{BytesPerLine}|{Modes.ToList().IndexOf(Mode)}|{Zoom}|{InGrey}");
        set
        {
            string[] parts = (value ?? string.Empty).Split('|');
            if (parts.Length != 6 || !bool.TryParse(parts[0], out bool isFollowing) || !TvcAddress.TryParse(parts[1], out TvcAddress place) ||
                !int.TryParse(parts[2], out int bytesPerLine) || !int.TryParse(parts[3], out int mode) || mode < 0 || mode >= Modes.Count ||
                !int.TryParse(parts[4], out int zoom) || !bool.TryParse(parts[5], out bool inGrey))
            {
                return;
            }

            Show(place);
            BytesPerLine = bytesPerLine;
            Mode = Modes[mode];
            Zoom = zoom;
            InGrey = inGrey;
            IsFollowing = isFollowing;
        }
    }

    public void GoTo(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Show(Debugger.ParseAddress(text.Trim(), Memory.View));
        }
        catch (FormatException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    public void Select(int? index)
    {
        Selected = index;
        Hover(index);
    }

    /// <summary>The mouse is over another byte, or over none.</summary>
    public void Hover(int? index)
    {
        if (index is not null)
        {
            _message = null;
        }

        _hovered = index;
        UpdateStatus();
    }

    private void ShowMessage(string message)
    {
        _message = message;
        UpdateStatus();
    }

    /// <summary>A message, or else the byte under the mouse or the selected one.</summary>
    private void UpdateStatus()
    {
        if (_message is not null)
        {
            StatusText = _message;
            return;
        }

        if (Picture is not { } picture)
        {
            return;
        }

        PortableTvcCore core = Debugger.Session.Core;
        string screen = $"On the screen: VID{core.Memory.VisibleVideoPage}:{core.Video.StartOffset:X4}";
        if ((_hovered ?? Selected) is not { } index || !Contains(index))
        {
            StatusText = screen;
            return;
        }

        ushort address = picture.GetAddress(index);
        int column = index % picture.BytesPerLine;
        byte value = picture.GetByte(index);
        StatusText = string.Create(
            CultureInfo.InvariantCulture,
            $"{address:X4} ({Memory.View.Locate(address)}) = {value:X2}   line {index / picture.BytesPerLine}, byte {column}   {screen}");
    }

    public void ShowSelectedInMemory()
    {
        if (GetSelectedPlace() is { } place)
        {
            Debugger.ShowMemory(place);
        }
    }

    /// <summary>Finds out who draws there: the program stops when it writes to the selected byte.</summary>
    public void StopAtWriteToSelected()
    {
        if (GetSelectedPlace() is not { } place)
        {
            return;
        }

        lock (Debugger.Session.SyncRoot)
        {
            TvcDebugger engine = Debugger.Session.Debugger;
            if (!engine.Breakpoints.Any(b => b.Kind == BreakpointKind.MemoryWrite && b.Address == place && b.Length == 1))
            {
                engine.Add(new Breakpoint { Kind = BreakpointKind.MemoryWrite, Address = place });
            }
        }

        Debugger.RefreshPanes();
        ShowMessage($"The program stops when it writes to {place}. See Breakpoints.");
    }

    protected override void Refresh()
    {
        lock (Debugger.Session.SyncRoot)
        {
            PortableTvcCore core = Debugger.Session.Core;
            Memory.UpdatePages();
            if (IsFollowing)
            {
                Follow(core);
            }

            int mode = Modes.ToList().IndexOf(Mode);
            var picture = MemoryPicture.Take(
                core, Memory.View, _address, BytesPerLine, mode: mode == 0 ? null : mode - 1, inGrey: InGrey);
            Picture = picture;
        }

        if (Selected is { } index && !Contains(index))
        {
            Selected = null;
        }

        AddressText = Memory.View.GetPlace(_address).ToString();
        UpdateStatus();
    }

    private void Follow(PortableTvcCore core)
    {
        TvcBank bank = TvcBank.Vid0 + core.Memory.VisibleVideoPage;
        _isUpdating = true;
        if (Memory.Selected.Bank != bank)
        {
            Memory.Select(bank, null);
        }

        BytesPerLine = MemoryPicture.ScreenBytesPerLine;
        _address = (ushort)(Memory.View.BaseAddress + core.Video.StartOffset / BytesPerLine * BytesPerLine);
        _isUpdating = false;
    }

    private void Show(TvcAddress place)
    {
        lock (Debugger.Session.SyncRoot)
        {
            _isUpdating = true;
            ushort? address = Memory.View.Find(place);
            if (address is null)
            {
                Memory.Select(place.Bank, place.Page);
                address = Memory.View.Find(place);
            }

            _isUpdating = false;
            if (address is not { } found)
            {
                ShowMessage($"{place} is not shown here.");
                return;
            }

            _address = found;
            _message = null;
        }

        StopFollowing();
    }

    private void OnMemoryChanged()
    {
        if (_isUpdating)
        {
            return;
        }

        _address = Memory.View.BaseAddress;
        StopFollowing();
    }

    private void StopFollowing()
    {
        if (_isUpdating)
        {
            return;
        }

        if (IsFollowing)
        {
            IsFollowing = false; // draws it again
        }
        else
        {
            RefreshIfShown();
        }
    }

    private bool Contains(int index) => Picture is { } picture && index >= 0 && index < picture.BytesPerLine * picture.Lines;

    private TvcAddress? GetSelectedPlace() =>
        Selected is { } index && Contains(index) ? Memory.View.GetPlace(Picture!.GetAddress(index)) : null;
}
