using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Dialogs;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.Views;
using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that gives the host's keys to the TVC.</summary>
public partial class MainWindow
{
    private readonly KeyMapStore _keyMaps = new();

    /// <summary>With the key of the map that each one pressed.</summary>
    private readonly Dictionary<(PhysicalKey, Key), HostKey> _keysDownInTvc = new();

    private KeyboardWindow? _keyboardWindow;
    private KeyboardMap _keyMap = KeyboardMap.Characters;
    private string _keyMapId = KeyMapStore.CharactersId;
    private string _otherKeyMapId = KeyMapStore.PositionsId;

    /// <summary>Uses the key map of the settings.</summary>
    private void LoadKeyMap() => UseKeyMap(_windowPlacementSettings.LoadInputConfiguration().KeyboardMapping);

    /// <summary>Reads the file again if it is the same map.</summary>
    private bool UseKeyMap(string id)
    {
        try
        {
            KeyboardMap map = _keyMaps.Load(id);
            ReleaseKeysInTvc();
            _keyMap = map;
            _keyMapId = id;
            _keyboardWindow?.ShowMap(map, KeyMapStore.GetName(id));
            if (id != KeyMapStore.CharactersId)
            {
                _otherKeyMapId = id;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowNotice($"{KeyMapStore.GetName(id)}: {ex.Message}");

            return false;
        }
    }

    private void ChooseKeyMap(string id)
    {
        if (!UseKeyMap(id))
        {
            return;
        }

        ShowNotice($"Keyboard: {KeyMapStore.GetName(id)}");
        try
        {
            _windowPlacementSettings.SaveKeyboardMapping(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"Settings not saved: {ex.Message}");
        }
    }

    /// <summary>Between typing and playing.</summary>
    private void SwitchKeyMap() => ChooseKeyMap(_keyMapId == KeyMapStore.CharactersId ? _otherKeyMapId : KeyMapStore.CharactersId);

    private void OnSwitchKeyMapClick(object? sender, RoutedEventArgs e) => SwitchKeyMap();

    private void OnKeyboardMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (e.Source != KeyboardMenuItem)
        {
            return;
        }

        ShowKeyboardMenuItem.Icon = _keyboardWindow is null ? null : "●";

        KeyMapsMenuItem.Items.Clear();
        foreach (string id in _keyMaps.GetIds())
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = KeyMapStore.GetName(id) }, // a text of its own keeps underscores
                Icon = id == _keyMapId ? "●" : null
            };
            item.Click += (_, _) => ChooseKeyMap(id);
            KeyMapsMenuItem.Items.Add(item);
        }
    }

    private async void OnKeyMapsFolderClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _keyMaps.CreateExample();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"No example written: {ex.Message}");
        }

        await OpenFolderAsync(_keyMaps.Folder);
    }

    // --- Picture of the keyboard --------------------------------------------------------------------

    private void OnShowKeyboardClick(object? sender, RoutedEventArgs e)
    {
        if (_keyboardWindow is null)
        {
            OpenKeyboardWindow();
        }
        else
        {
            _keyboardWindow.Close();
        }
    }

    private void OpenKeyboardWindow()
    {
        var window = new KeyboardWindow(_windowPlacementSettings, GetPressedSwitches);
        window.ShowMap(_keyMap, KeyMapStore.GetName(_keyMapId));
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            HandleShortcut(window, e);
            if (!e.Handled)
            {
                HandleKeyForTvc(isDown: true, e, isFromKeyboardWindow: true);
            }
        }, RoutingStrategies.Tunnel);
        window.AddHandler(KeyUpEvent, (_, e) => HandleKeyForTvc(isDown: false, e, isFromKeyboardWindow: true), RoutingStrategies.Tunnel);
        window.Deactivated += (_, _) => ReleaseKeysInTvc();
        window.Closed += (_, _) => _keyboardWindow = null;
        _keyboardWindow = window;
        window.Show(this);
    }

    private byte[] GetPressedSwitches()
    {
        lock (_coreLock)
        {
            return _tvcCore.Keyboard.GetPressedSwitches();
        }
    }

    // --- Keys ---------------------------------------------------------------------------------------

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        HandleShortcut(this, e);
        if (!e.Handled)
        {
            HandleKeyForTvc(isDown: true, e);
        }
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e) => HandleKeyForTvc(isDown: false, e);

    /// <summary>Another window gets the messages that these keys go up.</summary>
    private void ReleaseKeysInTvc()
    {
        lock (_coreLock)
        {
            foreach (HostKey key in _keysDownInTvc.Values)
            {
                _tvcCore.Keyboard.KeyUp(key, HostKeyModifiers.None);
            }
        }

        _keysDownInTvc.Clear();
    }

    /// <param name="isFromKeyboardWindow">Its keys are for the TVC whatever is in front in the main window.</param>
    private void HandleKeyForTvc(bool isDown, KeyEventArgs e, bool isFromKeyboardWindow = false)
    {
        // A key goes up as what it went down, even if a breakpoint has shown another window or Shift has changed the
        // meaning of the number pad meanwhile.
        (PhysicalKey, Key) id = e.PhysicalKey == PhysicalKey.None ? (e.PhysicalKey, e.Key) : (e.PhysicalKey, Key.None);
        HostKeyModifiers modifiers = HostKeyModifiers.None;
        bool wasDown = _keysDownInTvc.Remove(id, out HostKey hostKey);
        if (isDown || !wasDown)
        {
            if (wasDown)
            {
                _keysDownInTvc[id] = hostKey;
            }

            if (!isFromKeyboardWindow && (!IsTvcInFront() || IsKeyboardFocusInEditableControl()) ||
                e is { Key: Key.F4, KeyModifiers: KeyModifiers.Alt }) // closes the window
            {
                return;
            }

            HostKey previous = hostKey;
            (hostKey, modifiers) = ToKeyOfMap(e);
            if (wasDown && previous != hostKey)
            {
                lock (_coreLock)
                {
                    _tvcCore.Keyboard.KeyUp(previous, HostKeyModifiers.None);
                }

                _keysDownInTvc.Remove(id);
            }
        }

        if (hostKey == HostKey.None)
        {
            return;
        }

        lock (_coreLock)
        {
            if (isDown)
            {
                _tvcCore.Keyboard.KeyDown(hostKey, modifiers, _keyMap);
                _keysDownInTvc[id] = hostKey;
            }
            else
            {
                _tvcCore.Keyboard.KeyUp(hostKey, modifiers);
            }
        }

        _timingPane.LastKey = $"{(isDown ? "Down" : "Up")}: {hostKey} ({modifiers})";
        _timingPane.Status = _keyMap.IsMapped(hostKey, modifiers) ? "Keyboard matrix updated" : "Host key has no TVC mapping";
        e.Handled = true;
    }

    private (HostKey Key, HostKeyModifiers Modifiers) ToKeyOfMap(KeyEventArgs e)
    {
        HostKeyModifiers modifiers = AvaloniaHostKeyMapper.ToHostKeyModifiers(e.KeyModifiers);

        return _keyMap.UsesPositions ? (AvaloniaHostKeyMapper.ToHostKey(e.PhysicalKey), modifiers)
            : e.Key == Key.Pause ? (HostKey.Escape, HostKeyModifiers.Control)
            : (AvaloniaHostKeyMapper.ToHostKey(e.Key), modifiers);
    }

    private bool IsTvcInFront() =>
        IsDisplayDocumentActive() ||
        (FocusManager?.GetFocusedElement() as Avalonia.Visual)?.FindAncestorOfType<EmulatorDisplayPane>(includeSelf: true) is not null;
}
