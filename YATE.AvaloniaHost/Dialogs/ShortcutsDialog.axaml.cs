using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using YATE.AvaloniaHost.Commands;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Dialogs;

/// <summary>Gives other keys to the commands. Works on a copy of the shortcuts.</summary>
public partial class ShortcutsDialog : Window
{
    private readonly ShortcutRow[] _rows = [];
    private KeyGesture? _key;

    public ShortcutsDialog()
    {
        InitializeComponent();
        KeyBox.AddHandler(KeyDownEvent, OnKeyBoxKeyDown, RoutingStrategies.Tunnel);
    }

    public ShortcutsDialog(IEnumerable<ShortcutRow> menuCommands, ShortcutMap map)
        : this()
    {
        Map = new ShortcutMap(map.Changes);
        _rows =
        [
            .. menuCommands,
            new(ShortcutMap.ToggleBreakpoint, "Code › Breakpoint on or off"),
            new(ShortcutMap.RunToCaret, "Code › Run to here"),
            new(ShortcutMap.FollowAddress, "Disassembly and listing › Go to the address in the instruction"),
            new(ShortcutMap.GoBack, "Disassembly and listing › Go back"),
            new(ShortcutMap.GoTo, "Code, memory and disk images › Go to an address"),
            new(ShortcutMap.Find, "Memory and disk images › Find"),
            new(ShortcutMap.FindNext, "Disk images › Find next"),
            new(ShortcutMap.FindPrevious, "Disk images › Find previous")
        ];
        ShowKeys();
        ShowRows();
        ShowKey(null);
    }

    public ShortcutMap Map { get; private set; } = new();

    private ShortcutRow? Selected => CommandList.SelectedItem as ShortcutRow;

    private void ShowRows()
    {
        ShortcutRow? selected = Selected;
        string[] words = (FilterBox.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        CommandList.ItemsSource = _rows
            .Where(row => words.All(word => $"{row.Name} {row.Keys}".Contains(word, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();
        CommandList.SelectedItem = selected;
    }

    private void ShowKeys()
    {
        IReadOnlyDictionary<string, string> changes = Map.Changes;
        foreach (ShortcutRow row in _rows)
        {
            row.Show(string.Join(", ", Map.GetKeys(row.Id).Select(Shortcuts.Format)), changes.ContainsKey(row.Id));
        }
    }

    private void ShowKey(KeyGesture? key)
    {
        _key = key;
        KeyBox.Text = key is null ? string.Empty : Shortcuts.Format(key);
        string? problem = key is null || Selected is null ? null : ShortcutMap.Check(Selected.Id, key);
        string? owner = key is null ? null : Map.FindCommand(key);
        MessageText.Text = problem
            ?? (Selected is null ? "Choose a command."
                : owner is null || owner == Selected.Id ? string.Empty
                : $"{KeyBox.Text} is now for “{_rows.FirstOrDefault(row => row.Id == owner)?.Name ?? owner}”, which will lose it.");
        SetButton.IsEnabled = AddButton.IsEnabled = key is not null && Selected is not null && problem is null;
        RemoveButton.IsEnabled = DefaultButton.IsEnabled = Selected is not null;
    }

    private void Assign(IEnumerable<KeyGesture> keys)
    {
        if (Selected is { } row)
        {
            Map.Assign(row.Id, keys);
            ShowKeys();
            ShowKey(null);
        }
    }

    private void OnKeyBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Tab, KeyModifiers: KeyModifiers.None or KeyModifiers.Shift })
        {
            return; // moves on in the dialog
        }

        e.Handled = true;
        if (e.Key is not (>= Key.LeftShift and <= Key.RightAlt or Key.LWin or Key.RWin or Key.None))
        {
            ShowKey(new KeyGesture(e.Key, e.KeyModifiers));
        }
    }

    private void OnFilterChanged(object? sender, TextChangedEventArgs e) => ShowRows();
    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowKey(_key);
    private void OnSetClick(object? sender, RoutedEventArgs e) => Assign([_key!]);
    private void OnAddClick(object? sender, RoutedEventArgs e) => Assign([.. Map.GetKeys(Selected!.Id), _key!]);
    private void OnRemoveClick(object? sender, RoutedEventArgs e) => Assign([]);
    private void OnDefaultClick(object? sender, RoutedEventArgs e) => Assign(ShortcutMap.GetDefault(Selected!.Id));

    private void OnAllToDefaultClick(object? sender, RoutedEventArgs e)
    {
        Map = new ShortcutMap();
        ShowKeys();
        ShowKey(null);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}

/// <summary>A command in the list.</summary>
public sealed class ShortcutRow(string id, string name) : ViewModelBase
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Keys { get; private set; } = string.Empty;

    /// <summary>Bold if the user has changed them.</summary>
    public FontWeight KeysWeight { get; private set; }

    public void Show(string keys, bool isChanged)
    {
        Keys = keys.Length == 0 && isChanged ? "none" : keys;
        KeysWeight = isChanged ? FontWeight.Bold : FontWeight.Normal;
        OnPropertyChanged(nameof(Keys));
        OnPropertyChanged(nameof(KeysWeight));
    }
}
