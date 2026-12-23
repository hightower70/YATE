using YATE.Core.Emulation.States;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using Xunit;

namespace YATE.Tests;

public sealed class PortLogTests
{
    private const ushort Program = 0x4000;

    [Fact]
    public void Every_access_is_noted_with_its_time_and_place()
    {
        EmulatorSession session = Start(0xf3, 0x3e, 0xaa, 0xd3, 0x00, 0xdb, 0x5c, 0x18, 0xfa); // DI / LD A,AAh / l: OUT (0),A / IN A,(5Ch) / JR l
        ulong start = session.Core.TotalTStates;
        session.RunFrames(1);

        IReadOnlyList<PortAccess> accesses = session.Debugger.PortLog.GetNewest(int.MaxValue);
        int firstLine = accesses[0].Line;
        PortAccess write = accesses[0];
        PortAccess read = accesses[1];
        Assert.Equal((true, 0x00, 0xaa, 0x4003), (write.IsWrite, write.Port, write.Value, write.PC));
        Assert.Equal(new TvcAddress(3, TvcBank.U1), write.Location);
        Assert.Equal(start + 4 + 7 + 7 + 2, write.TStates);
        Assert.Equal((false, 0x5c, 0xff, "keyboard columns"), (read.IsWrite, read.Port, read.Value, read.Description));
        Assert.Equal(11ul, read.TStates - write.TStates);

        foreach (PortAccess access in accesses.Skip(20).Take(200))
        {
            int characters = (int)(access.TStates - start + 1) / 2;
            Assert.Equal(characters % 100, access.Character);
            Assert.Equal((firstLine + characters / 100) % 312, access.Line);
        }
    }

    [Fact]
    public void Repeats_are_one_entry()
    {
        EmulatorSession session = Start(0xf3, 0xdb, 0x58, 0x18, 0xfc); // DI / l: IN A,(58h) / JR l
        session.RunFrames(1);

        PortAccess access = Assert.Single(session.Debugger.PortLog.GetNewest(10));
        Assert.InRange(access.Count, 2000, 3000);
    }

    [Fact]
    public void The_log_keeps_the_newest_entries()
    {
        EmulatorSession session = Start(0xf3, 0xd3, 0x00, 0x3c, 0x18, 0xfb); // DI / l: OUT (0),A / INC A / JR l
        session.RunFrames(50);

        PortLog log = session.Debugger.PortLog;
        IReadOnlyList<PortAccess> accesses = log.GetNewest(int.MaxValue);
        Assert.Equal(PortLog.Capacity, log.Count);
        Assert.Equal(PortLog.Capacity, accesses.Count);
        Assert.All(accesses.Zip(accesses.Skip(1)), pair => Assert.Equal((byte)(pair.First.Value + 1), pair.Second.Value));
        Assert.InRange(session.Core.TotalTStates - accesses[^1].TStates, 0ul, 40ul);
    }

    [Fact]
    public void Logging_does_not_change_the_machine()
    {
        string Run(bool isLogging)
        {
            using var session = new EmulatorSession();
            session.Core.Memory.LoadRom(PortableRomSet.Load(PortableTvcRomVersion.Basic22));
            session.Core.ColdReset();
            session.Debugger.IsLoggingPorts = isLogging;
            session.RunFrames(100);
            Assert.Equal(isLogging, session.Debugger.PortLog.Count > 0);

            return TvcTestMachine.Hash(session.Core.Memory.Snapshot().Span) + session.Core.TotalTStates;
        }

        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void After_going_back_the_log_goes_on_without_doubles()
    {
        EmulatorSession session = Start(0xf3, 0xd3, 0x00, 0x3c, 0x18, 0xfb);
        session.RunFrames(100);
        int count = session.Debugger.PortLog.GetNewest(1000).Count;
        session.GoTo(session.History.Position - 100_000);
        Assert.Equal(count, session.Debugger.PortLog.GetNewest(1000).Count); // the way forward is still there
        session.RunFrames(1);

        IReadOnlyList<PortAccess> accesses = session.Debugger.PortLog.GetNewest(20_000);
        Assert.All(accesses.Zip(accesses.Skip(1)), pair => Assert.Equal((byte)(pair.First.Value + 1), pair.Second.Value));
    }

    [Theory]
    [InlineData("", 0x00, true)]
    [InlineData("60-63 70h", 0x62, true)]
    [InlineData("60-63, 70", 0x6e, true)] // 6Eh is 62h too
    [InlineData("60-63 70", 0x71, false)]
    [InlineData("!58", 0x5c, false)]
    [InlineData("!58", 0x59, true)]
    [InlineData("!61 60-63", 0x61, false)]
    [InlineData("!61 60-63", 0x00, false)]
    public void Filter_chooses_ports(string text, int port, bool matches)
    {
        var access = new PortAccess(0, default, 0, true, (ushort)(0x1200 | port), 0, 0, 0, 0);

        Assert.Equal(matches, new PortFilter(text).Matches(access));
        Assert.False(new PortFilter(text, isWrite: false).Matches(access));
    }

    [Theory]
    [InlineData("border")]
    [InlineData("63-60")]
    [InlineData("60-")]
    [InlineData("1-2-3")]
    [InlineData("123")]
    [InlineData("!")]
    public void Filter_refuses_mistakes(string text) => Assert.Throws<FormatException>(() => new PortFilter(text));

    [Fact]
    public void The_beam_at_the_first_character_of_line_0_is_where_the_picture_starts()
    {
        // The whole picture lit, on the black border.
        using EmulatorSession session = Booted();
        int shown = session.Core.Memory.VisibleVideoPage;
        for (int offset = 0; offset < 0x4000; offset++)
        {
            session.Core.Memory.Poke(new TvcAddress((ushort)offset, TvcBank.Vid0 + shown), 0xff);
        }

        session.RunFrames(2);
        int[] pixels = session.Core.RenderFrame().Int32Pixels;
        int At(int x, int row) => pixels[row * PortableTvcVideo.Width + x];
        int top = Enumerable.Range(0, PortableTvcVideo.Height).First(row => At(320, row) != At(320, 0));
        int left = Enumerable.Range(0, PortableTvcVideo.Width).First(x => At(x, top) != At(0, top));

        Assert.Equal((left, top), session.Core.Video.GetPicturePosition(0, 0));
        Assert.Equal((left + 8, top + 1), session.Core.Video.GetPicturePosition(1, 1));
        Assert.Null(session.Core.Video.GetPicturePosition(290, 0)); // the retrace
    }

    [Fact]
    public void The_marks_on_the_picture_show_the_ports_and_interrupts_of_a_frame()
    {
        using EmulatorSession session = Booted();
        session.Debugger.IsLoggingPorts = true;
        session.RunFrames(3);
        IReadOnlyList<PictureMark> marks = PictureMarks.Collect(session.Core, session.Debugger, out int outside);

        // BASIC reads the keyboard and takes the cursor's interrupt every frame, at line 239 right of the picture.
        Assert.All(session.Debugger.InterruptLog.GetSince(0), entry => Assert.Equal(239, entry.Line));
        Assert.All(session.Debugger.InterruptLog.GetSince(0), entry => Assert.Equal("cursor", entry.SourceText));
        Assert.Equal(3, session.Debugger.InterruptLog.GetSince(0).Count);
        Assert.True(outside >= 1, "the interrupts are outside");
        Assert.Contains(marks, mark => mark.Kind == PictureMarkKind.In && mark.Text.Contains("IN 58h"));
        Assert.Contains(marks, mark => mark.Kind == PictureMarkKind.Out);
        Assert.All(marks, mark => Assert.True(mark.X is >= 0 and < PortableTvcVideo.Width && mark.Row is >= 0 and < PortableTvcVideo.Height));
    }

    [Fact]
    public void The_marks_tell_the_cursor_the_sound_and_a_card_apart()
    {
        // The generator at C00h with its interrupt on: about every 16 384 T-states.
        byte[] program = [0xf3, 0x3e, 0x00, 0xd3, 0x04, 0x3e, 0x2c, 0xd3, 0x05, 0xfb, 0x18, 0xfe];
        using EmulatorSession session = Booted();
        PortableTvcCore core = session.Core;
        core.Memory.Load(program, Program);
        core.Cpu.Registers.PC = Program;
        session.Debugger.IsLoggingPorts = true;
        session.RunFrames(4);
        IReadOnlyList<InterruptEntry> entries = session.Debugger.InterruptLog.GetSince(0);

        Assert.Contains(entries, entry => entry.Sources == TvcInterruptSources.Cursor && entry.Line == 239);
        Assert.True(entries.Count(entry => entry.Sources == TvcInterruptSources.Sound) >= 8, string.Join(", ", entries));
        IReadOnlyList<PictureMark> marks = PictureMarks.Collect(core, session.Debugger, out _);
        Assert.Contains(marks, mark => mark.Kind == PictureMarkKind.SoundInterrupt && mark.Text.Contains("interrupt by the sound,"));

        // The ROM does not answer the card, so the CPU takes its interrupt again and again.
        core.Interrupt.SetSlotInterrupt(1, true);
        session.RunFrames(2);
        marks = PictureMarks.Collect(core, session.Debugger, out _);
        Assert.Contains(marks, mark => mark.Kind == PictureMarkKind.CardInterrupt && mark.Text.Contains("interrupt by the card in slot 1,"));
    }

    [Fact]
    public void Interrupts_that_wait_together_name_all_their_sources_also_after_a_state()
    {
        // DI, some NOPs, EI, JR $
        byte[] program = [0xf3, 0x00, 0x00, 0xfb, 0x18, 0xfe];
        using EmulatorSession session = Start(program);
        PortableTvcCore core = session.Core;
        session.StepInto();
        core.Interrupt.GenerateCursorSoundInterrupt(TvcInterruptSources.Sound);
        core.Interrupt.GenerateCursorSoundInterrupt(TvcInterruptSources.Cursor);
        core.Interrupt.SetSlotInterrupt(2, true);
        byte[] state = MachineStateFile.Save(core);
        core.Interrupt.Reset();
        MachineStateFile.Load(core, state);
        for (int i = 0; i < 6 && session.Debugger.InterruptLog.GetSince(0).Count == 0; i++)
        {
            session.StepInto();
        }

        Assert.Equal("cursor and sound and card in slot 2", Assert.Single(session.Debugger.InterruptLog.GetSince(0)).SourceText);
    }

    private static EmulatorSession Booted()
    {
        var session = new EmulatorSession { FastBootEnabled = true };
        session.ColdReset();
        session.CompleteFastBoot();

        return session;
    }

    private static EmulatorSession Start(params byte[] program)
    {
        var session = new EmulatorSession();
        session.Core.Memory.Load(program, Program);
        session.Core.Cpu.Registers.PC = Program;
        session.Debugger.IsLoggingPorts = true;

        return session;
    }
}
