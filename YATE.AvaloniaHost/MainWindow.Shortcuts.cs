using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Commands;
using YATE.AvaloniaHost.Dialogs;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window that finds the command of a key. Entries of the main menu are the commands.</summary>
public partial class MainWindow
{
    private TopLevel? _shortcutWindow;

    /// <summary>Where the user has given the command that runs now.</summary>
    private TopLevel CommandWindow => _shortcutWindow ?? this;

    private void LoadShortcuts()
    {
        Shortcuts.Use(new ShortcutMap(_windowPlacementSettings.LoadShortcuts()));
        ShowRunState(_isRunning); // the button has them in its text
    }

    /// <summary>For the main window and floating ones. A shortcut never reaches the TVC.</summary>
    private void HandleShortcut(TopLevel window, KeyEventArgs e)
    {
        if (Shortcuts.Current.FindCommand(e) is not { } id ||
            GetMenuCommands(MainMenu.Items, []).FirstOrDefault(command => command.Id == id).Item is not { } item)
        {
            return;
        }

        e.Handled = true;
        OnTapeMenuOpened(null, new RoutedEventArgs()); // enables what is possible now
        if (item.IsEnabled)
        {
            _shortcutWindow = window;
            try
            {
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally
            {
                _shortcutWindow = null;
            }
        }
    }

    private static IEnumerable<(string Id, string[] Path, MenuItem Item)> GetMenuCommands(IEnumerable<object?> items, string[] path)
    {
        foreach (MenuItem item in items.OfType<MenuItem>())
        {
            string[] itemPath = [.. path, (item.Header as string ?? string.Empty).Replace("_", string.Empty).TrimEnd('.', '…')];
            if (Shortcuts.GetCommand(item) is { } id)
            {
                yield return (id, itemPath, item);
            }

            foreach ((string, string[], MenuItem) command in GetMenuCommands(item.Items, itemPath))
            {
                yield return command;
            }
        }
    }

    private async void OnShortcutsMenuItemClick(object? sender, RoutedEventArgs e)
    {
        IEnumerable<ShortcutRow> rows = GetMenuCommands(MainMenu.Items, []).Select(command => new ShortcutRow(command.Id, string.Join(" › ", command.Path)));
        var dialog = new ShortcutsDialog(rows, Shortcuts.Current);
        bool? accepted = await dialog.ShowDialog<bool?>(this);
        Focus();
        if (accepted != true)
        {
            return;
        }

        try
        {
            _windowPlacementSettings.SaveShortcuts(dialog.Map.Changes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UpdateDiagnosticsPanel($"Settings not saved: {ex.Message}");
        }

        Shortcuts.Use(dialog.Map);
        ShowRunState(_isRunning);
    }
}
