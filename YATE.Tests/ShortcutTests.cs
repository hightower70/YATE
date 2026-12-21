using System.Text.RegularExpressions;
using Avalonia.Input;
using YATE.AvaloniaHost.Commands;
using Xunit;

namespace YATE.Tests;

public sealed class ShortcutTests
{
    [Fact]
    public void Default_keys_are_allowed_and_have_one_command()
    {
        var map = new ShortcutMap();

        Assert.Empty(map.Changes);
        foreach (string id in ShortcutMap.Defaults.Keys)
        {
            KeyGesture key = Assert.Single(map.GetKeys(id));
            Assert.Null(ShortcutMap.Check(id, key));
            Assert.Equal(id, map.FindCommand(key));
        }
    }

    [Fact]
    public void A_key_moves_from_its_old_command_to_the_new_one()
    {
        var map = new ShortcutMap();
        map.Assign("Debug.StepInto", [Key("F7"), Key("Ctrl+Shift+OemPlus")]);

        Assert.Equal("Debug.StepInto", map.FindCommand(Key("F7")));
        Assert.Empty(map.GetKeys("Sound.Quieter"));
        Assert.Null(map.FindCommand(Key("F11")));
        Assert.Equal(2, map.Changes.Count);

        var loaded = new ShortcutMap(map.Changes);
        Assert.Equal(map.Changes, loaded.Changes);
        Assert.Equal("Debug.StepInto", loaded.FindCommand(Key("Ctrl+Shift+OemPlus")));
        Assert.Empty(loaded.GetKeys("Sound.Quieter"));

        loaded.Assign("Debug.StepInto", ShortcutMap.GetDefault("Debug.StepInto"));
        loaded.Assign("Sound.Quieter", ShortcutMap.GetDefault("Sound.Quieter"));
        Assert.Empty(loaded.Changes);
    }

    [Fact]
    public void A_command_without_default_keys_can_have_one()
    {
        var map = new ShortcutMap(new Dictionary<string, string> { ["Project.Save"] = "Ctrl+S" });

        Assert.Equal("Project.Save", map.FindCommand(Key("Ctrl+S")));
        map.Assign("Project.Save", []);
        Assert.Empty(map.Changes);
    }

    [Fact]
    public void Every_possible_key_is_the_same_after_loading()
    {
        foreach (Key key in Enum.GetValues<Key>().Distinct())
        {
            var gesture = new KeyGesture(key, KeyModifiers.Control | KeyModifiers.Shift);
            if (ShortcutMap.Check("File.Exit", gesture) is null)
            {
                var map = new ShortcutMap();
                map.Assign("File.Exit", [gesture]);
                Assert.Equal([gesture], new ShortcutMap(map.Changes).GetKeys("File.Exit"));
            }
        }
    }

    [Fact]
    public void Wrong_settings_do_no_harm()
    {
        var map = new ShortcutMap(new Dictionary<string, string> { ["Debug.StepInto"] = "Hyper+F7, A, , F4", ["Unknown"] = "Ctrl+U" });

        Assert.Equal([Key("F4")], map.GetKeys("Debug.StepInto"));
        Assert.Equal("Unknown", map.FindCommand(Key("Ctrl+U")));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Shift+D1")]
    [InlineData("Enter")]
    [InlineData("Delete")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+Alt+F")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+LeftCtrl")]
    public void Keys_for_typing_are_refused(string key) => Assert.NotNull(ShortcutMap.Check("File.Exit", Key(key)));

    [Theory]
    [InlineData("F1")]
    [InlineData("Shift+F12")]
    [InlineData("Ctrl+S")]
    [InlineData("Ctrl+Shift+C")]
    [InlineData("Ctrl+Alt+F7")]
    [InlineData("Alt+Enter")]
    public void Other_keys_are_allowed(string key) => Assert.Null(ShortcutMap.Check("File.Exit", Key(key)));

    [Fact]
    public void Keys_in_the_disassembly_need_no_Ctrl()
    {
        Assert.Null(ShortcutMap.Check(ShortcutMap.GoBack, Key("B")));
        Assert.NotNull(ShortcutMap.Check(ShortcutMap.GoBack, Key("Up")));
    }

    [Fact]
    public void Every_default_belongs_to_a_menu_entry_or_a_pane()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "YATE.AvaloniaHost", "MainWindow.axaml")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        string window = File.ReadAllText(Path.Combine(folder, "YATE.AvaloniaHost", "MainWindow.axaml"));
        string[] ids = Regex.Matches(window, "<MenuItem [^>]*Shortcuts.Command=\"([^\"]+)\"").Select(match => match.Groups[1].Value).ToArray();

        Assert.Equal(ids.Distinct(), ids);
        Assert.All(ShortcutMap.Defaults.Keys, id => Assert.True(ids.Contains(id) || Regex.IsMatch(id, "^(Code|Rows|Pane)\\.")));
    }

    private static KeyGesture Key(string text) => KeyGesture.Parse(text);
}
