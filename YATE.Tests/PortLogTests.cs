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

    private static EmulatorSession Start(params byte[] program)
    {
        var session = new EmulatorSession();
        session.Core.Memory.Load(program, Program);
        session.Core.Cpu.Registers.PC = Program;
        session.Debugger.IsLoggingPorts = true;

        return session;
    }
}
