using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

public sealed class KeyboardTests
{
    private const HostKeyModifiers None = HostKeyModifiers.None;

    private readonly PortableTvcCore _core = new();

    [Fact]
    public void Three_corners_of_a_rectangle_read_as_four()
    {
        Down(HostKey.A);
        Down(HostKey.D);
        Assert.Equal(0xff, ReadRow(2)); // two keys are never wrong
        Down(HostKey.E);

        // The example of the TVC's operating system manual: Q appears.
        Assert.Equal(0xff & ~0x42, ReadRow(2));
        Assert.Equal(0xff & ~0x42, ReadRow(4));
        Assert.Equal(0xff, ReadRow(3));

        _core.Keyboard.KeyUp(HostKey.D, None);
        Assert.Equal(0xff & ~0x02, ReadRow(2));
        Assert.Equal(0xff & ~0x40, ReadRow(4));
    }

    [Fact]
    public void A_joystick_connects_rows_like_a_key()
    {
        byte joystick = 0xff;
        _core.Keyboard.SetJoystickProviders(() => joystick, null);
        Down(HostKey.T); // 2,0
        Down(HostKey.E); // 2,1
        Assert.Equal(0xff, ReadRow(8));

        joystick = 0xff & ~0x02; // up, 8,1
        Assert.Equal(0xff & ~0x03, ReadRow(8));
        Assert.Equal(0xff & ~0x03, ReadRow(2));
        Assert.Equal(0xff, ReadRow(9));

        _core.Keyboard.KeyUp(HostKey.E, None);
        Assert.Equal(0xff & ~0x02, ReadRow(8));
        Assert.Equal(0xff & ~0x01, ReadRow(2));

        // Joystick 1 and a key in its column bring in the key's row
        Down(HostKey.D8); // 1,1
        Assert.Equal(0xff & ~0x02, ReadRow(1));
        Assert.Equal(0xff & ~0x02, ReadRow(8));
    }

    [Fact]
    public void Connections_can_go_over_several_keys()
    {
        Down(HostKey.D5); // 0,0
        Down(HostKey.T); // 2,0
        Down(HostKey.E); // 2,1
        Down(HostKey.D8); // 1,1
        Down(HostKey.Space); // 7,5 stands alone

        foreach (int row in new[] { 0, 1, 2 })
        {
            Assert.Equal(0xff & ~0x03, ReadRow(row));
        }

        Assert.Equal(0xff & ~0x20, ReadRow(7));
    }

    [Fact]
    public void The_picture_has_every_key_of_the_matrix_once()
    {
        IEnumerable<(int, int)> places = TvcKeyboardLayout.Keys.Select(key => (key.Row, key.Column));
        Assert.Equal((6, 3), Assert.Single(places.GroupBy(place => place), group => group.Count() > 1).Key); // two SHIFT keys

        IEnumerable<(int, int)> matrix = Enumerable.Range(0, 64).Select(i => (i / 8, i % 8))
            .Concat([(8, 0)])
            .Concat(new[] { 8, 9 }.SelectMany(row => Enumerable.Range(1, 6).Select(column => (row, column))));
        Assert.Equal(matrix.Order(), places.Distinct().Order());

        foreach (IGrouping<double, TvcKey> line in TvcKeyboardLayout.Keys.GroupBy(key => key.Y))
        {
            TvcKey[] keys = [.. line.OrderBy(key => key.X)];
            Assert.All(keys.Zip(keys.Skip(1)), pair => Assert.True(pair.First.X + pair.First.Width <= pair.Second.X));
            Assert.True(keys[0].X >= 0 && keys[^1].X + keys[^1].Width <= TvcKeyboardLayout.Width);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_keys_told_for_a_TVC_key_press_it(bool byPosition)
    {
        KeyboardMap map = byPosition ? KeyboardMap.Positions : KeyboardMap.Characters;
        int count = 0;
        foreach (TvcKey key in TvcKeyboardLayout.Keys)
        {
            foreach (HostKeyPress press in map.GetPresses(key.Row, key.Column))
            {
                _core.Keyboard.Reset();
                bool isAltGr = press.Modifiers.HasFlag(HostKeyModifiers.Control | HostKeyModifiers.Alt);
                Hold(HostKeyModifiers.Shift, HostKey.LeftShift);
                if (!isAltGr)
                {
                    Hold(HostKeyModifiers.Control, HostKey.LeftCtrl);
                    Hold(HostKeyModifiers.Alt, HostKey.LeftAlt);
                }

                HostKeyModifiers own = press.Key switch
                {
                    HostKey.LeftShift or HostKey.RightShift => HostKeyModifiers.Shift,
                    HostKey.LeftCtrl or HostKey.RightCtrl => HostKeyModifiers.Control,
                    HostKey.LeftAlt or HostKey.RightAlt => HostKeyModifiers.Alt,
                    _ => None
                };
                Down(press.Key, press.Modifiers | own, map);

                byte[] expected = new byte[PortableTvcKeyboard.KeyboardRowCount];
                expected[key.Row] |= (byte)(1 << key.Column);
                expected[6] |= (byte)(press.WithShift ? 0x08 : 0);
                expected[7] |= (byte)((press.WithCtrl ? 0x10 : 0) | (press.WithAlt ? 0x01 : 0));
                Assert.True(expected.SequenceEqual(_core.Keyboard.GetPressedSwitches()), $"{key.Legend}: {press}");
                count++;

                void Hold(HostKeyModifiers modifier, HostKey modifierKey)
                {
                    if (press.Modifiers.HasFlag(modifier))
                    {
                        Down(modifierKey, modifier, map);
                    }
                }
            }
        }

        Assert.True(count > 100, $"{count}");
    }

    [Fact]
    public void A_TVC_key_tells_its_keys_in_the_order_of_the_map()
    {
        Assert.Equal(
            [
                new HostKeyPress(HostKey.D3, None, false, false, false),
                new HostKeyPress(HostKey.D3, HostKeyModifiers.Shift, true, false, false),
                new HostKeyPress(HostKey.NumPad3, None, false, false, false),
                new HostKeyPress(HostKey.Add, None, true, false, false)
            ],
            KeyboardMap.Characters.GetPresses(0, 1));
        Assert.Equal(
            [new HostKeyPress(HostKey.V, HostKeyModifiers.Control | HostKeyModifiers.Alt, false, false, false),
                new HostKeyPress(HostKey.D7, HostKeyModifiers.Control | HostKeyModifiers.Alt, true, false, false)],
            KeyboardMap.Characters.GetPresses(2, 5));
        Assert.Empty(KeyboardMap.Characters.GetPresses(9, 4));
    }

    [Fact]
    public void Pressed_switches_have_the_joysticks_but_not_the_keys_that_only_seem_pressed()
    {
        _core.Keyboard.SetJoystickProviders(() => 0xff & ~0x02, () => 0xff & ~0x08);
        Down(HostKey.A);
        Down(HostKey.D);
        Down(HostKey.E); // the TVC reads Q too
        byte[] expected = new byte[PortableTvcKeyboard.KeyboardRowCount];
        (expected[2], expected[4], expected[8], expected[9]) = (0x02, 0x42, 0x02, 0x08);
        Assert.Equal(expected, _core.Keyboard.GetPressedSwitches());
    }

    [Fact]
    public void Every_key_of_the_TVC_has_a_position()
    {
        var found = new HashSet<(int, int)>();
        foreach (HostKey key in Enum.GetValues<HostKey>().Distinct().Where(key => KeyboardMap.Positions.IsMapped(key, None)))
        {
            Down(key, None, KeyboardMap.Positions);
            for (int row = 0; row < 10; row++)
            {
                for (int column = 0; column < 8; column++)
                {
                    if ((ReadRow(row) & (1 << column)) == 0)
                    {
                        found.Add((row, column));
                    }
                }
            }

            _core.Keyboard.KeyUp(key, None);
        }

        for (int row = 0; row < 8; row++)
        {
            Assert.All(Enumerable.Range(0, 8), column => Assert.Contains((row, column), found));
        }

        Assert.All(new[] { 1, 2, 3, 5, 6 }, column => Assert.True(found.Contains((8, column)) && found.Contains((9, column))));
        for (int row = 0; row < 10; row++)
        {
            Assert.Equal(0xff, ReadRow(row));
        }
    }

    [Theory]
    [InlineData(None)]
    [InlineData(HostKeyModifiers.Shift)]
    [InlineData(HostKeyModifiers.Shift | HostKeyModifiers.Control | HostKeyModifiers.Alt)]
    public void Keys_by_position_work_with_whatever_is_held(HostKeyModifiers modifiers)
    {
        Assert.True(KeyboardMap.Positions.UsesPositions);
        Down(HostKey.LeftShift, HostKeyModifiers.Shift, KeyboardMap.Positions);
        Down(HostKey.Space, modifiers, KeyboardMap.Positions);
        Down(HostKey.RightCtrl, modifiers, KeyboardMap.Positions);

        Assert.Equal(0xff & ~0x08, ReadRow(6));
        Assert.Equal(0xff & ~0x20, ReadRow(7));
        Assert.Equal(0xff & ~0x08, ReadRow(8)); // fire
    }

    /// <summary>The ROM says which key is where.</summary>
    [Fact]
    public void Keys_by_position_type_what_is_on_the_TVC()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        (HostKey Key, char Character)[] keys =
        [
            (HostKey.Backquote, '0'), (HostKey.D1, '1'), (HostKey.D9, '9'), (HostKey.Y, 'z'), (HostKey.Z, 'y'),
            (HostKey.Slash, '-'), (HostKey.Comma, ','), (HostKey.Period, '.'), (HostKey.F1, '@'), (HostKey.F2, ';'),
            (HostKey.F3, '<'), (HostKey.F4, '\\'), (HostKey.PageUp, '['), (HostKey.PageDown, ']'), (HostKey.End, '^'),
            (HostKey.Multiply, '*'), (HostKey.D0, 'ö'), (HostKey.Minus, 'ü'), (HostKey.Equal, 'ó'), (HostKey.LeftBracket, 'ő'),
            (HostKey.RightBracket, 'ú'), (HostKey.Semicolon, 'é'), (HostKey.Quote, 'á'), (HostKey.Backslash, 'ű'), (HostKey.IntlBackslash, 'í')
        ];
        foreach ((HostKey key, _) in keys)
        {
            machine.Core.Keyboard.KeyDown(key, None, KeyboardMap.Positions);
            machine.RunFrames(4);
            machine.Core.Keyboard.KeyUp(key, None);
            machine.RunFrames(4);
        }

        using var session = new EmulatorSession(machine.Core);
        using var reader = new TvcMachine(session, new ProgramDebugger(session));
        Assert.Contains(new string([.. keys.Select(key => key.Character)]), string.Join('\n', reader.ReadTextScreen()));
    }

    [Fact]
    public void Typed_text_does_not_depend_on_the_keys_of_the_user()
    {
        Down(HostKey.Y, None, KeyboardMap.Positions);
        Assert.Equal(0xff & ~0x10, ReadRow(2)); // Z
        _core.Keyboard.KeyUp(HostKey.Y, None);
        Down(HostKey.Y);
        Assert.Equal(0xff & ~0x40, ReadRow(6)); // Y
    }

    [Fact]
    public void Shift_and_space_and_the_fire_key_work_by_character()
    {
        Down(HostKey.Space, HostKeyModifiers.Shift);
        Assert.Equal(0xff & ~0x20, ReadRow(7));
        Down(HostKey.Tab);
        Assert.Equal(0xff & ~0x08, ReadRow(8));
    }

    /// <summary>Programs use ALT+1..ALT+0 where PC programs have F1..F10.</summary>
    [Theory]
    [InlineData("Alt+5", 0, 0x01)]
    [InlineData("Alt+0", 0, 0x08)]
    [InlineData("Alt+9", 1, 0x04)]
    public void Alt_and_a_digit_press_both_keys_of_the_TVC(string key, int row, int column)
    {
        using var session = new EmulatorSession(_core);
        session.TypeKeys([KeyboardText.ParseKey(key, 5)]);
        session.RunFrame();

        Assert.Equal(0xff & ~column, ReadRow(row));
        Assert.Equal(0xff & ~0x01, ReadRow(7)); // ALT
    }

    /// <summary>CTRL + a letter is a control code (CTRL+I: Tab, an AGI game's inventory).</summary>
    [Theory]
    [InlineData("Ctrl+I", 3, 0x02)]
    [InlineData("Ctrl+O", 3, 0x04)]
    [InlineData("Ctrl+A", 4, 0x40)]
    public void Ctrl_and_a_letter_press_both_keys_of_the_TVC(string key, int row, int column)
    {
        using var session = new EmulatorSession(_core);
        session.TypeKeys([KeyboardText.ParseKey(key, 5)]);
        session.RunFrame();

        Assert.Equal(0xff & ~column, ReadRow(row));
        Assert.Equal(0xff & ~0x10, ReadRow(7)); // CTRL
    }

    [Fact]
    public void AltGr_and_a_digit_still_type_a_character()
    {
        Down(HostKey.D3, HostKeyModifiers.Alt | HostKeyModifiers.Control); // ^
        Assert.Equal(0xff & ~0x01, ReadRow(1));
        Assert.Equal(0xff, ReadRow(0));
    }

    [Fact]
    public void A_key_can_add_or_remove_the_Shift_of_the_TVC()
    {
        KeyboardMap map = KeyboardMap.Parse("LeftShift|Any|6|3|None\nA|Any|4|6|RemoveShift\nB|Any|6|0|AddShift");
        Down(HostKey.LeftShift, HostKeyModifiers.Shift, map);
        Assert.Equal(0xff & ~0x08, ReadRow(6));
        Down(HostKey.A, HostKeyModifiers.Shift, map);
        Assert.Equal(0xff, ReadRow(6));
        Down(HostKey.B, HostKeyModifiers.Shift, map);
        Assert.Equal(0xff & ~0x09, ReadRow(6)); // adding wins
    }

    [Fact]
    public void A_map_of_the_user_is_read()
    {
        KeyboardMap map = KeyboardMap.Parse("\uFEFF; mine\r\nhostkeys | characters\r\n enter | any | 5 | 4 | none ; RETURN\r\nQ|Any|7|3|None\r\nQ|Shift|7|5|None\r\n");

        Assert.False(map.UsesPositions);
        Assert.True(map.IsMapped(HostKey.Return, HostKeyModifiers.Control));
        Assert.False(map.IsMapped(HostKey.A, None));
        Down(HostKey.Q, HostKeyModifiers.Shift, map); // the line that says more wins
        Assert.Equal(0xff & ~0x20, ReadRow(7));
        Down(HostKey.Q, HostKeyModifiers.Alt, map);
        Assert.Equal(0xff & ~0x08, ReadRow(7));
    }

    [Theory]
    [InlineData("A|None|4|6", "5 fields")]
    [InlineData("Hyper|None|4|6|None", "'Hyper'")]
    [InlineData("A|Hyper|4|6|None", "'Hyper'")]
    [InlineData("A|None|16|6|None", "row")]
    [InlineData("A|None|4|8|None", "column")]
    [InlineData("A|None|4|6|Hyper", "'Hyper'")]
    [InlineData("HostKeys|Elsewhere", "Positions or Characters")]
    [InlineData("B|Any|6|0|None\nB|Any|6|1|None", "twice")]
    public void A_wrong_line_is_named(string lines, string message)
    {
        var exception = Assert.Throws<InvalidDataException>(() => KeyboardMap.Parse("; first\n" + lines));

        Assert.Contains(message, exception.Message);
        Assert.Contains($"line {1 + lines.Split('\n').Length}:", exception.Message);
    }

    private void Down(HostKey key, HostKeyModifiers modifiers = None, KeyboardMap? map = null) =>
        _core.Keyboard.KeyDown(key, modifiers, map ?? KeyboardMap.Characters);

    private byte ReadRow(int row)
    {
        _core.Ports.Write(0x03, (byte)row);

        return _core.Ports.Read(0x58);
    }
}
