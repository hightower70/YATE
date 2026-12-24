using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using YATE.AvaloniaHost.Platform;
using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Views;

/// <summary>
/// The keyboard of the TVC with the host's keys that press each of its keys. Pointing at a key tells all of them.
/// </summary>
internal sealed class KeyboardPicture : Control
{
    private const double KeyHeight = 1.45; // of the width of a letter key, for the text
    private const double Gap = 0.05;

    private static readonly IBrush s_letterKey = new SolidColorBrush(Color.FromRgb(0xec, 0xe4, 0xc8));
    private static readonly IBrush s_functionKey = new SolidColorBrush(Color.FromRgb(0x6e, 0x5f, 0x50));
    private static readonly IBrush s_pressedKey = new SolidColorBrush(Color.FromRgb(0xff, 0xb0, 0x30));
    private static readonly IBrush s_darkText = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));
    private static readonly IBrush s_hostText = new SolidColorBrush(Color.FromRgb(0x00, 0x4f, 0xb0));
    private static readonly IBrush s_hostTextOnDark = new SolidColorBrush(Color.FromRgb(0x9c, 0xd0, 0xff));
    private static readonly IPen s_edge = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)));

    private KeyCap[] _caps = [];
    private byte[] _pressed = new byte[PortableTvcKeyboard.KeyboardRowCount];

    /// <summary>For the captions of the joysticks.</summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<KeyboardPicture, IBrush?>(nameof(Foreground), Brushes.Gray);

    static KeyboardPicture() => AffectsRender<KeyboardPicture>(ForegroundProperty);

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public void ShowMap(KeyboardMap map, HostKeyNames names)
    {
        _caps = [.. TvcKeyboardLayout.Keys.Select(key => CreateCap(key, map, names))];
        InvalidateVisual();
    }

    /// <param name="rows">Of <see cref="PortableTvcKeyboard.GetPressedSwitches"/>.</param>
    public void ShowPressed(byte[] rows)
    {
        if (!rows.AsSpan().SequenceEqual(_pressed))
        {
            _pressed = rows;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // so that pointing finds it everywhere
        (double unit, Point origin) = Place;
        if (unit <= 0)
        {
            return;
        }

        foreach ((string text, double x) in new[] { ("Joystick 1", TvcKeyboardLayout.Joystick1X), ("Joystick 2", TvcKeyboardLayout.Joystick2X) })
        {
            var rect = new Rect(origin.X + x * unit, origin.Y + TvcKeyboardLayout.JoystickY * unit * KeyHeight, 2.3 * unit, unit * KeyHeight);
            DrawText(context, text, rect, 0.34 * unit, Foreground ?? Brushes.Gray, FontWeight.Normal);
        }

        foreach (KeyCap cap in _caps)
        {
            Rect rect = GetRect(cap.Key, unit, origin);
            bool isPressed = (_pressed[cap.Key.Row] & (1 << cap.Key.Column)) != 0;
            using (context.PushOpacity(cap.IsMapped || isPressed ? 1 : 0.35))
            {
                context.DrawRectangle(isPressed ? s_pressedKey : cap.Key.IsFunctionKey ? s_functionKey : s_letterKey, s_edge, rect, unit * 0.1, unit * 0.1);
                DrawCap(context, cap, rect.Deflate(unit * 0.05), unit, cap.Key.IsFunctionKey && !isPressed);
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        (double unit, Point origin) = Place;
        Point point = e.GetPosition(this);
        string? tip = _caps.FirstOrDefault(cap => GetRect(cap.Key, unit, origin).Contains(point))?.Tip;
        if (tip != ToolTip.GetTip(this) as string)
        {
            ToolTip.SetIsOpen(this, false); // it opens at the next key
            ToolTip.SetTip(this, tip);
        }

        ToolTip.SetIsOpen(this, tip is not null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ToolTip.SetIsOpen(this, false);
    }

    private (double Unit, Point Origin) Place
    {
        get
        {
            double unit = Math.Min(Bounds.Width / TvcKeyboardLayout.Width, Bounds.Height / (TvcKeyboardLayout.Height * KeyHeight));

            return (unit, new Point(
                (Bounds.Width - unit * TvcKeyboardLayout.Width) / 2,
                (Bounds.Height - unit * TvcKeyboardLayout.Height * KeyHeight) / 2));
        }
    }

    private static Rect GetRect(TvcKey key, double unit, Point origin) =>
        new Rect(origin.X + key.X * unit, origin.Y + key.Y * unit * KeyHeight, key.Width * unit, unit * KeyHeight).Deflate(unit * Gap);

    private static void DrawCap(DrawingContext context, KeyCap cap, Rect rect, double unit, bool isDark)
    {
        IBrush text = isDark ? Brushes.White : s_darkText;
        IBrush hostText = isDark ? s_hostTextOnDark : s_hostText;
        if (cap.Key.ShiftedLegend is { } shifted)
        {
            DrawPair(shifted, cap.ShiftedHostKey, 0);
            DrawPair(cap.Key.Legend, cap.HostKey, 0.52);
        }
        else
        {
            double size = cap.Key.Legend.Length == 1 ? 0.5 : 0.28;
            DrawText(context, cap.Key.Legend, Part(0, 0.58), size * unit, text, FontWeight.SemiBold);
            DrawText(context, cap.HostKey, Part(0.6, 0.36), 0.25 * unit, hostText, FontWeight.Normal);
        }

        void DrawPair(string legend, string? hostKey, double top)
        {
            DrawText(context, legend, Part(top, hostKey is null ? 0.48 : 0.27), 0.32 * unit, text, FontWeight.SemiBold);
            DrawText(context, hostKey, Part(top + 0.27, 0.19), 0.22 * unit, hostText, FontWeight.Normal);
        }

        Rect Part(double top, double height) => new(rect.X, rect.Y + rect.Height * top, rect.Width, rect.Height * height);
    }

    /// <summary>In the middle, smaller if it is too wide.</summary>
    private static void DrawText(DrawingContext context, string? text, Rect rect, double size, IBrush brush, FontWeight weight)
    {
        if (string.IsNullOrEmpty(text) || size < 1)
        {
            return;
        }

        FormattedText formatted = Format(size);
        if (formatted.Width > rect.Width)
        {
            formatted = Format(Math.Max(1, size * rect.Width / formatted.Width));
        }

        context.DrawText(formatted, new Point(rect.Center.X - formatted.Width / 2, rect.Center.Y - formatted.Height / 2));

        FormattedText Format(double fontSize) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: weight), fontSize, brush);
    }

    private static KeyCap CreateCap(TvcKey key, KeyboardMap map, HostKeyNames names)
    {
        (HostKeyPress Press, string Name)[] presses =
        [
            .. map.GetPresses(key.Row, key.Column)
                .Select(press => (press, names.GetName(press, map.UsesPositions)!))
                .Where(press => press.Item2 is not null)
        ];
        (HostKeyPress Press, string Name)[] plain = [.. presses.Where(p => p.Press is { WithShift: false, WithCtrl: false, WithAlt: false })];
        (HostKeyPress Press, string Name) first = plain.FirstOrDefault(p => p.Press.Key == key.FirstChoice);
        first = first.Press is null ? plain.FirstOrDefault() : first;

        // Shift with the same key needs no telling, unless AltGr is held already.
        bool isShiftEnough = first.Press is not null && first.Press.Modifiers == HostKeyModifiers.None &&
            presses.Any(p => p.Press.Key == first.Press.Key && p.Press is { WithShift: true, Modifiers: HostKeyModifiers.Shift });
        string? shifted = isShiftEnough ? null
            : presses.FirstOrDefault(p => p.Press is { WithShift: true, WithCtrl: false, WithAlt: false } && !p.Press.Modifiers.HasFlag(HostKeyModifiers.Shift)).Name;

        return new KeyCap(key, first.Name, shifted, presses.Length > 0, CreateTip(key, presses));
    }

    private static string CreateTip(TvcKey key, (HostKeyPress Press, string Name)[] presses)
    {
        if (presses.Length == 0)
        {
            return $"{key.Legend}: no key of the PC presses it";
        }

        return string.Join('\n', presses
            .GroupBy(p => (p.Press.WithShift, p.Press.WithCtrl, p.Press.WithAlt))
            .OrderBy(group => (group.Key.WithShift ? 1 : 0) + (group.Key.WithCtrl ? 2 : 0) + (group.Key.WithAlt ? 4 : 0))
            .Select(group => $"{Describe(group.Key)}:  {string.Join("  or  ", group.Select(p => p.Name))}"));

        string Describe((bool Shift, bool Ctrl, bool Alt) held) =>
            (held.Ctrl ? "CTRL+" : string.Empty) + (held.Alt ? "ALT+" : string.Empty) +
            (!held.Shift ? key.Legend : key.ShiftedLegend ?? "SHIFT+" + key.Legend);
    }

    private sealed record KeyCap(TvcKey Key, string? HostKey, string? ShiftedHostKey, bool IsMapped, string Tip);
}
