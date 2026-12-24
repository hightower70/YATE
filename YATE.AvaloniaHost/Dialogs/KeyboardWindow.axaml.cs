using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Dock.Model.Core;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Platform;
using YATE.Core.Emulation;

namespace YATE.AvaloniaHost.Dialogs;

/// <summary>Shows which keys of the PC press the keys of the TVC, and which ones are pressed now.</summary>
public partial class KeyboardWindow : Window
{
    private readonly AvaloniaWindowPlacementSettings? _settings;
    private readonly FloatingDockWindowPlacement _placement;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private KeyboardMap _map = KeyboardMap.Characters;
    private HostKeyNames _names = HostKeyNames.Current;

    public KeyboardWindow()
    {
        InitializeComponent();
    }

    /// <param name="getPressed">See <see cref="PortableTvcKeyboard.GetPressedSwitches"/>.</param>
    internal KeyboardWindow(AvaloniaWindowPlacementSettings settings, Func<byte[]> getPressed)
        : this()
    {
        _settings = settings;
        _placement = settings.LoadKeyboardWindowPlacement();
        Width = Math.Max(MinWidth, _placement.Width);
        Height = Math.Max(MinHeight, _placement.Height);
        if (!double.IsNaN(_placement.X) && !double.IsNaN(_placement.Y))
        {
            var position = new PixelPoint((int)_placement.X, (int)_placement.Y);
            if (Screens.All.Any(screen => screen.WorkingArea.Contains(position + new PixelVector(40, 10)))) // its title can be reached
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
            }
        }

        _timer.Tick += (_, _) =>
        {
            Picture.ShowPressed(getPressed());
            if (!_names.IsCurrent) // the user has switched the language of the keyboard
            {
                _names = HostKeyNames.Current;
                Picture.ShowMap(_map, _names);
            }
        };
        Opened += (_, _) => _timer.Start();
        Closing += (_, e) => SavePlacement(isOpen: e.CloseReason != WindowCloseReason.WindowClosing);
        Closed += (_, _) => _timer.Stop();
    }

    public void ShowMap(KeyboardMap map, string name)
    {
        _map = map;
        Picture.ShowMap(map, _names);
        LayoutText.Text = $"Layout: {name}. The keys of the PC are blue; keys that none of them presses are faint. Point at a key to see all ways to press it.";
    }

    /// <summary>If it is open when YATE closes, it opens with YATE the next time.</summary>
    private void SavePlacement(bool isOpen)
    {
        try
        {
            _settings?.SaveKeyboardWindowPlacement(WindowState == WindowState.Normal
                ? new FloatingDockWindowPlacement(isOpen, DockWindowState.Normal, Width, Height, Position.X, Position.Y)
                : _placement with { Floating = isOpen });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then it opens where it did.
        }
    }
}
