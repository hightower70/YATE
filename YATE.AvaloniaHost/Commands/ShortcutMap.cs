using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;

namespace YATE.AvaloniaHost.Commands;

/// <summary>The keys of each command. A key has only one command in the whole application.</summary>
public sealed class ShortcutMap
{
    // These work on what has the focus. All other commands are entries of the main menu.
    public const string ToggleBreakpoint = "Code.ToggleBreakpoint";
    public const string RunToCaret = "Code.RunToCaret";
    public const string FollowAddress = "Rows.FollowAddress";
    public const string GoBack = "Rows.GoBack";
    public const string GoTo = "Pane.GoTo";
    public const string Find = "Pane.Find";
    public const string FindNext = "Pane.FindNext";
    public const string FindPrevious = "Pane.FindPrevious";

    private readonly Dictionary<string, KeyGesture[]> _keys = new();

    /// <param name="changes">What the user has changed, see <see cref="Changes"/>.</param>
    public ShortcutMap(IReadOnlyDictionary<string, string>? changes = null)
    {
        foreach ((string id, string keys) in Defaults)
        {
            _keys[id] = Parse(keys);
        }

        foreach ((string id, string keys) in changes ?? new Dictionary<string, string>())
        {
            Assign(id, Parse(keys).Where(key => Check(id, key) is null));
        }
    }

    public static IReadOnlyDictionary<string, string> Defaults { get; } = new Dictionary<string, string>
    {
        ["Emulation.SaveGame"] = "F6",
        ["Emulation.LoadNewestSave"] = "Shift+F6",
        ["Emulation.Rewind"] = "Ctrl+F9",
        ["Emulation.SwitchKeyboard"] = "Shift+F7",
        ["Sound.Mute"] = "Shift+F8",
        ["Sound.Louder"] = "F8",
        ["Sound.Quieter"] = "F7",
        ["Debug.Continue"] = "F5",
        ["Debug.BuildAndRun"] = "Ctrl+F5",
        ["Debug.Stop"] = "Shift+F5",
        ["Debug.StepInto"] = "F11",
        ["Debug.StepOver"] = "F10",
        ["Debug.StepOut"] = "Shift+F11",
        ["Debug.StepBack"] = "Ctrl+F11",
        ["Debug.StepBackOver"] = "Ctrl+Shift+F10",
        ["Debug.RunBack"] = "Ctrl+Shift+F5",
        ["View.FullScreen"] = "Alt+Enter",
        ["View.Screenshot"] = "F12",
        ["View.NextPicture"] = "Shift+F12",
        ["View.RecordVideo"] = "Ctrl+F12",
        [ToggleBreakpoint] = "F9",
        [RunToCaret] = "Ctrl+F10",
        [FollowAddress] = "Enter",
        [GoBack] = "Back",
        [GoTo] = "Ctrl+G",
        [Find] = "Ctrl+F",
        [FindNext] = "F3",
        [FindPrevious] = "Shift+F3"
    };

    public IEnumerable<string> Ids => _keys.Keys;

    /// <summary>The commands with other keys than their default ones.</summary>
    public IReadOnlyDictionary<string, string> Changes => _keys
        .Where(entry => !entry.Value.SequenceEqual(GetDefault(entry.Key)))
        .ToDictionary(entry => entry.Key, entry => string.Join(", ", entry.Value.Select(key => key.ToString())));

    public static KeyGesture[] GetDefault(string id) => Parse(Defaults.GetValueOrDefault(id, string.Empty));

    public IReadOnlyList<KeyGesture> GetKeys(string id) => _keys.GetValueOrDefault(id, []);

    public string? FindCommand(KeyGesture key) => _keys.FirstOrDefault(entry => entry.Value.Contains(key)).Key;

    public string? FindCommand(KeyEventArgs e) => FindCommand(new KeyGesture(e.Key, e.KeyModifiers));

    /// <summary>Takes the keys away from other commands.</summary>
    public void Assign(string id, IEnumerable<KeyGesture> keys)
    {
        KeyGesture[] newKeys = keys.Distinct().ToArray();
        foreach (string other in _keys.Keys.ToArray())
        {
            _keys[other] = _keys[other].Except(newKeys).ToArray();
        }

        _keys[id] = newKeys;
    }

    /// <returns>Why a command cannot have a key, or null if it can.</returns>
    public static string? Check(string id, KeyGesture gesture)
    {
        Key key = gesture.Key;
        KeyModifiers modifiers = gesture.KeyModifiers;
        bool isTyping = key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.Oem1 and <= Key.Oem102 or Key.Space;
        if (key is Key.None or >= Key.LeftShift and <= Key.RightAlt or Key.LWin or Key.RWin)
        {
            return "Press another key as well.";
        }

        if (key == Key.F4 && modifiers == KeyModifiers.Alt)
        {
            return "Alt+F4 closes the window.";
        }

        if (modifiers == KeyModifiers.Control && (key is Key.A or Key.C or Key.V or Key.X or Key.Y or Key.Z))
        {
            return "This key edits text everywhere.";
        }

        if (modifiers.HasFlag(KeyModifiers.Control | KeyModifiers.Alt) && isTyping)
        {
            return "Ctrl+Alt is the same as AltGr, which types characters.";
        }

        if (modifiers is not (KeyModifiers.None or KeyModifiers.Shift) || key is >= Key.F1 and <= Key.F24)
        {
            return null;
        }

        if (id is not (FollowAddress or GoBack)) // nothing is typed where these two work
        {
            return "Use it with Ctrl or Alt: without them the key is needed for typing.";
        }

        return key is >= Key.PageUp and <= Key.Down or Key.Tab ? "This key moves in the list." : null;
    }

    private static KeyGesture[] Parse(string keys)
    {
        var gestures = new List<KeyGesture>();
        foreach (string key in keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                gestures.Add(KeyGesture.Parse(key));
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
            {
                // Edited by hand. The other keys are good.
            }
        }

        return [.. gestures];
    }
}
