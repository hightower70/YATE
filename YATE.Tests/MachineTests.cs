using Xunit;
using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Automation.Capture;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;
using YATE.Ide.Contracts;

namespace YATE.Tests;

/// <summary>The machine that the command line and the MCP tools drive.</summary>
public sealed class MachineTests : IDisposable
{
    private const string TypableCharacters =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 áéíóöőúüűÁÉÍÓÖŐÚÜŰ.,-:?_'\"+!%/=()*#^~@`;$[{]}<>\\|&";

    private readonly TvcMachine _machine = new();

    [Fact]
    public void EveryCharacterCanBeTyped()
    {
        foreach (char[] part in TypableCharacters.Chunk(40))
        {
            string text = new(part);
            _machine.PowerOn();
            Assert.Equal(DebugStopReason.LimitReached, _machine.Type(KeyboardText.Parse("REM" + text)).Reason);
            _machine.Session.RunFrames(5);

            // The space after REM and at the ends is lost in the trimmed rows, so compare without spaces.
            Assert.Contains(("REM" + text).Replace(" ", ""), string.Concat(_machine.ReadTextScreen()).Replace(" ", ""));
        }

        Assert.Throws<FormatException>(() => KeyboardText.Parse("€"));
    }

    [Fact]
    public void KeyNamesAreUnderstood()
    {
        Assert.Equal(HostKey.Return, KeyboardText.ParseKey("return", 3).Key);
        Assert.Equal(HostKey.D7, KeyboardText.ParseKey("7", 3).Key);
        Assert.Equal(HostKeyModifiers.Control, KeyboardText.ParseKey("Ctrl+Escape", 3).Modifiers);
        Assert.Throws<FormatException>(() => KeyboardText.ParseKey("Hyper+A", 3));
        Assert.Throws<FormatException>(() => KeyboardText.ParseKey("nothing", 3));
        Assert.Throws<FormatException>(() => KeyboardText.ParseKey("", 3));
    }

    [Fact]
    public void ProgramStartsAtItsEntryAndReturnsToBasic()
    {
        Load(0x1a00, 0x00, 0x21, 0x39, 0x05, 0xc9); // NOP; LD HL,1337; RET

        DebugStop stop = _machine.StartProgram(0x1a01);
        Assert.Equal(DebugStopReason.AddressReached, stop.Reason);
        Assert.Equal(0x1a01, _machine.Core.Cpu.Registers.PC);

        _machine.Session.RunFrames(20);
        Assert.Contains(" 1337", _machine.ReadTextScreen());
        Assert.Equal("ok", _machine.ReadTextScreen().Last(row => row.Length > 0));
    }

    [Fact]
    public void ProgramOutsideRamIsRefused()
    {
        Assert.Throws<InvalidOperationException>(() => Load(0xc000, 0));
        Assert.Throws<InvalidOperationException>(() => _machine.LoadProgram([new LoadSegment(0xffff, new byte[2])], null));
    }

    [Fact]
    public void BasicListingRuns()
    {
        using var folder = new TemporaryFolder();
        _machine.LoadBasic(folder.Write("sum.bas", "10 LET S=0\n20 FOR I=1 TO 10:S=S+I:NEXT\n30 PRINT \"SUM\";S\n"));
        _machine.Type(KeyboardText.Parse("RUN\n"));
        _machine.Session.RunFrames(50);

        Assert.Contains("SUM 55", _machine.ReadTextScreen());
    }

    [Fact]
    public void PowerOnClearsTheProgramAndKeepsBreakpoints()
    {
        Load(0x1a00, 0xc9);
        _machine.Debugger.Symbols.Add(new Symbol("mine", 0x1a00, null, ProgramDebugger.ProgramSymbols, ""));
        _machine.Debugger.AddExecute(new TvcAddress(0x1a00));

        _machine.PowerOn();

        Assert.NotEqual(0xc9, _machine.Core.Memory.Peek(0x1a00));
        Assert.Null(_machine.Debugger.Symbols.Find("mine"));
        Assert.Single(_machine.Debugger.Breakpoints);
        Assert.Contains("ok", _machine.ReadTextScreen());
    }

    [Fact]
    public void ToneIsHeardAndItsPortsAreRecorded()
    {
        // LD DE,0E44h; LD BC,190Fh; RST 30h, TONE_SET; RET - half a second of 440 Hz
        Load(0x1a00, 0x11, 0x44, 0x0e, 0x01, 0x0f, 0x19, 0xf7, 0x33, 0xc9);
        _machine.StartProgram(0x1a00);

        _machine.Session.RunFrames(50);

        SoundNote note = Assert.Single(SoundAnalysis.FindNotes(_machine.Sound.Samples.ToArray()));
        Assert.Equal("A4", note.Name);
        Assert.InRange(note.Length, 0.46, 0.54);
        SoundRegisterWrite on = _machine.Sound.Writes.First(write => write.Port == 5 && (write.Value & 0x10) != 0);
        SoundRegisterWrite off = _machine.Sound.Writes.First(write => write.Port == 5 && (write.Value & 0x10) == 0);
        Assert.InRange(off.Time - on.Time, 0.46, 0.54);
        Assert.InRange(Math.Abs(on.Time - note.Start), 0, 0.03);
        Assert.Contains("E44 = 439.9 Hz", SoundReport.DescribePort(4, 0x44, 0x44, on.Value));
    }

    /// <summary>The last instruction of a frame often reaches into the next one.</summary>
    [Fact]
    public void NoSoundIsLostBetweenFrames()
    {
        _machine.Session.RunFrame();
        ulong start = _machine.Core.TotalTStates;
        long samples = 0;
        _machine.Session.AudioFrameReady += stereo =>
        {
            Assert.NotEqual(0, stereo.Length);
            samples += stereo.Length / 2;
        };

        _machine.Session.RunFrames(1000);

        double expected = (_machine.Core.TotalTStates - start) * 44100.0 / PortableTvcCore.CpuClock;
        Assert.InRange(samples - expected, -2, 2);
    }

    [Fact]
    public void RecorderKeepsTheNewestSound()
    {
        _machine.Session.RunFrames((SoundRecorder.MaxSeconds - 1) * 50);
        Load(0x1a00, 0x11, 0x44, 0x0e, 0x01, 0x0f, 0x19, 0xf7, 0x33, 0xc9); // half a second of 440 Hz
        _machine.Session.TypeKeys(KeyboardText.Parse("PRINT USR(6656)\n"));
        _machine.Session.RunFrames(5 * 50);

        double seconds = (double)_machine.Sound.Samples.Count / 44100;
        Assert.InRange(seconds, SoundRecorder.MaxSeconds / 2, SoundRecorder.MaxSeconds);
        Assert.Equal(SoundRecorder.MaxSeconds / 2, _machine.Sound.StartTime);

        // The port writes and the samples still have the same time.
        SoundNote note = Assert.Single(SoundAnalysis.FindNotes(_machine.Sound.Samples.ToArray()), note => note.Name == "A4");
        SoundRegisterWrite on = _machine.Sound.Writes.Last(write => write.Port == 5 && (write.Value & 0x10) != 0);
        Assert.InRange(on.Time - _machine.Sound.StartTime - note.Start, -0.05, 0.05);
    }

    [Fact]
    public void ScreenshotShowsWhatChanged()
    {
        Screenshot before = Screenshot.Take(_machine.Core);
        Assert.Contains("GRAPHICS 4", before.Description);
        Assert.Contains("Nothing", Screenshot.Take(_machine.Core).DescribeChanges(before));

        _machine.Core.Memory.Poke(new TvcAddress(200 * 64 + 10, TvcBank.Vid0), 0xff);
        _machine.Session.RunFrames(2);

        // Byte 10 of line 200. The guide gives models this formula.
        string changes = Screenshot.Take(_machine.Core).DescribeChanges(before);
        Assert.Contains("8 pixels (0 %) have changed, all inside x 142-149, y 222-222", changes);
    }

    [Theory]
    [InlineData("up")]
    [InlineData("fire")]
    public void VirtualJoystickIsRead(string direction)
    {
        _machine.SetJoystick(1, []);
        _machine.Session.RunFrames(2);
        byte released = _machine.Core.Joystick1.GetStateByte();
        _machine.SetJoystick(1, [direction]);
        _machine.Session.RunFrames(2);
        byte pressed = _machine.Core.Joystick1.GetStateByte();
        Assert.Equal(1, System.Numerics.BitOperations.PopCount((uint)(released ^ pressed)));
        Assert.Equal(released, _machine.Core.Joystick2.GetStateByte());

        _machine.SetJoystick(1, []);
        _machine.Session.RunFrames(2);
        Assert.Equal(released, _machine.Core.Joystick1.GetStateByte());
        Assert.Throws<FormatException>(() => _machine.SetJoystick(1, ["sideways"]));
    }

    [Fact]
    public void CapturingChangesNothingInTheMachine()
    {
        using var other = new TvcMachine();
        for (int i = 0; i < 20; i++)
        {
            _machine.Session.Run(12_345);
            other.Session.Run(12_345);
            Screenshot.Take(_machine.Core).ToPng();
            _machine.ReadTextScreen();
        }

        Assert.Equal(other.Core.TotalTStates, _machine.Core.TotalTStates);
        Assert.True(other.Core.Memory.Snapshot().Span.SequenceEqual(_machine.Core.Memory.Snapshot().Span));
        Assert.Equal(other.Sound.Samples, _machine.Sound.Samples);
        Assert.True(Screenshot.Take(other.Core).Pixels.SequenceEqual(Screenshot.Take(_machine.Core).Pixels));
    }

    public void Dispose() => _machine.Dispose();

    private void Load(int address, params byte[] code) => _machine.LoadProgram([new LoadSegment(address, code)], null);
}
