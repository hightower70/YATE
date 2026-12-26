using Xunit;
using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;

namespace YATE.Tests;

/// <summary>The profiler's calls, totals and lines: of machine code, C and BASIC.</summary>
public sealed class ProfilerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("yate-profile-").FullName;

    // SUB 100 takes far longer than the rest; it is called from line 20 and through ON from line 30
    private const string Gosub = """
        10 A=0
        20 FOR I=1 TO 3:GOSUB 100:NEXT I
        30 ON 1 GOSUB 200
        40 B=1
        50 END
        100 FOR J=1 TO 40
        110 A=A+SQR(J)
        120 NEXT J
        130 RETURN
        200 GOSUB 100
        210 RETURN

        """;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void TheTotalOfARoutineHasTheTimeOfWhatItCalls()
    {
        // main: CALL draw / CALL quick / JR main; draw: CALL wait / CALL wait / RET; wait: LD B,0 / wait.loop: DJNZ $ / RET; quick: RET
        using TvcMachine machine = Create(0x4000, "CD1040 CD3040 18F8",
            (0x4010, "CD2040 CD2040 C9"), (0x4020, "0600 10FE C9"), (0x4030, "C9"));
        AddLabels(machine, ("main", 0x4000), ("draw", 0x4010), ("wait", 0x4020), ("wait.loop", 0x4022), ("quick", 0x4030));
        Measure(machine, 20);

        Dictionary<string, ProfileEntry> routines = Routines(machine);
        ulong all = machine.Debugger.Profiler.TotalTStates;
        Assert.Equal(all, routines["main"].TotalTStates);
        Assert.Equal(all, routines.Values.Aggregate(0ul, (sum, routine) => sum + routine.TStates));
        Assert.Equal(all, routines["main"].TStates + routines["draw"].TotalTStates + routines["quick"].TotalTStates);
        Assert.Equal(routines["draw"].TStates + routines["wait"].TotalTStates, routines["draw"].TotalTStates);
        Assert.InRange(routines["draw"].Percent, 0.1, 2);
        Assert.InRange(routines["draw"].TotalPercent, 98, 99.9);

        // LD B,0 is 7, DJNZ 255 times 13 and once 8, RET 10
        Assert.Equal(new ProfileCallTimes(3340, 3340, 3340), routines["wait"].Calls);
        Assert.Equal(new ProfileCallTimes(2 * (17 + 3340) + 10, 2 * (17 + 3340) + 10, 2 * (17 + 3340) + 10), routines["draw"].Calls);
        Assert.InRange(routines["wait"].Count, 2 * routines["draw"].Count - 1, 2 * routines["draw"].Count);
        Assert.Equal("main", machine.Program.Profile.GetEntries(ProfileGrouping.Routine, 1, ProfileOrder.Total)[0].Name);

        ProfileReport report = machine.Program.Profile.CreateReport(ProfileGrouping.Routine);
        Assert.Equal(["draw"], report.GetCallers("wait").Select(call => call.Name));
        Assert.Equal(["draw", "quick"], report.GetCallees("main").Select(call => call.Name));
        Assert.Equal(routines["wait"].TotalTStates, report.GetCallees("draw").Single().TStates);
        Assert.Contains("Called by:", machine.Program.Profile.DescribeCalls("WAIT"));
        Assert.Throws<ArgumentException>(() => machine.Program.Profile.DescribeCalls("nothing"));
        string[] csv = machine.Program.Profile.ToCsv(ProfileGrouping.Routine).Split("\r\n");
        Assert.StartsWith("wait,U1:0020,", csv[1]);
        Assert.All(csv[..^1], line => Assert.Equal(csv[0].Count(c => c == ','), line.Count(c => c == ',')));
    }

    [Fact]
    public void InterruptsAreNoPartOfTheRoutineTheyInterrupt()
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        WriteCode(machine, 0x4000, "FB CD1040 18FB"); // EI / main: CALL wait / JR main
        WriteCode(machine, 0x4010, "0600 10FE C9");
        machine.Core.Cpu.Registers.PC = 0x4000;
        AddLabels(machine, ("start", 0x4000), ("main", 0x4001), ("wait", 0x4010));
        Measure(machine, 50);

        Dictionary<string, ProfileEntry> routines = Routines(machine);
        Assert.Equal(3340ul, routines["wait"].Calls!.Shortest);
        Assert.InRange(routines["wait"].Calls!.Longest, 3340ul, 3400ul); // the acceptance counts, the interrupt routine does not
        Profiler profiler = machine.Debugger.Profiler;
        ulong interrupts = profiler.GetInterruptTStates();
        Assert.InRange((double)interrupts / profiler.TotalTStates, 0.001, 0.5);
        Assert.Equal(profiler.TotalTStates - interrupts, routines["main"].TotalTStates + routines["start"].TStates);
        ProfileReport report = machine.Program.Profile.CreateReport(ProfileGrouping.Routine);
        (string handler, ulong count) = routines.Keys
            .SelectMany(name => report.GetCallers(name).Where(call => call.Name == ProfileReport.InterruptName).Select(call => (name, call.Count)))
            .Single();
        Assert.InRange(count, 49ul, 51ul);
        Assert.DoesNotContain(handler, new[] { "main", "wait", "start" });
    }

    [Fact]
    public void CallsThatHandleTheirReturnAddressEndWhereTheyReturn()
    {
        // main: CALL data : DB 1 / CALL borrow / CALL outer / JR main
        // data skips a byte: EX (SP),HL / INC HL / EX (SP),HL / RET
        // borrow takes the address off, calls leaf and goes back: POP IX / CALL leaf / JP (IX)
        // outer: CALL quit / NOP (never) / RET; quit returns for outer: POP HL / RET
        using TvcMachine machine = Create(0x4000, "CD1040 01 CD2040 CD3040 18F4",
            (0x4010, "E3 23 E3 C9"), (0x4020, "DDE1 CD5040 DDE9"), (0x4030, "CD4040 00 C9"), (0x4040, "E1 C9"), (0x4050, "C9"));
        AddLabels(machine, ("main", 0x4000), ("data", 0x4010), ("borrow", 0x4020), ("outer", 0x4030), ("quit", 0x4040), ("leaf", 0x4050));
        Measure(machine, 5);

        Dictionary<string, ProfileEntry> routines = Routines(machine);
        Assert.Equal(machine.Debugger.Profiler.TotalTStates, routines["main"].TotalTStates);
        Assert.Equal(new ProfileCallTimes(19 + 6 + 19 + 10, 54, 54), routines["data"].Calls);
        Assert.Equal(new ProfileCallTimes(14 + 17 + 10 + 8, 49, 49), routines["borrow"].Calls);
        Assert.Equal(new ProfileCallTimes(17 + 10 + 10, 37, 37), routines["outer"].Calls);
        ProfileReport report = machine.Program.Profile.CreateReport(ProfileGrouping.Routine);
        Assert.Equal(["borrow", "data", "outer"], report.GetCallees("main").Select(call => call.Name).Order());
        Assert.Equal(["leaf"], report.GetCallees("borrow").Select(call => call.Name));
        Assert.Equal(["quit"], report.GetCallees("outer").Select(call => call.Name));
    }

    [Fact]
    public void ARoutineThatCallsItselfCountsOnce()
    {
        // main: LD A,5 / CALL down / JR main; down: DEC A / CALL NZ,down / RET
        using TvcMachine machine = Create(0x4000, "3E05 CD1040 18F9", (0x4010, "3D C41040 C9"));
        AddLabels(machine, ("main", 0x4000), ("down", 0x4010));
        Measure(machine, 5);

        Dictionary<string, ProfileEntry> routines = Routines(machine);
        ulong all = machine.Debugger.Profiler.TotalTStates;
        Assert.Equal(all - routines["main"].TStates, routines["down"].TotalTStates);
        Assert.Equal(routines["down"].TStates, routines["down"].TotalTStates);
        Assert.InRange((double)routines["down"].Count / routines["main"].Instructions * 3, 4.9, 5.1);
    }

    [Fact]
    public void AProgramThatNeverReturnsDoesNotFillTheCallTree()
    {
        // main: LD SP,7F00h / CALL again; again: CALL last; last: JP main
        using TvcMachine machine = Create(0x4000, "31007F CD1040", (0x4010, "CD2040"), (0x4020, "C30040"));
        AddLabels(machine, ("main", 0x4000), ("again", 0x4010), ("last", 0x4020));
        Measure(machine, 5);

        Assert.InRange(machine.Debugger.Profiler.WayCount, 2, 8);
        Assert.False(machine.Debugger.Profiler.IsCallTreeFull);
        Assert.InRange(Routines(machine)["main"].TotalPercent, 99, 100);
    }

    [Fact]
    public void AFullCallTreeKeepsTheOwnTimes()
    {
        // 100 calls of 100 routines, then again
        var code = new System.Text.StringBuilder();
        for (int i = 0; i < 100; i++)
        {
            int target = 0x5000 + i;
            code.Append($"CD{target & 0xff:X2}{target >> 8:X2}");
        }

        using TvcMachine machine = Create(0x4000, code + "C30040", (0x5000, string.Concat(Enumerable.Repeat("C9", 100))));
        Profiler profiler = machine.Debugger.Profiler;
        profiler.MaxWays = 10;
        Measure(machine, 3);

        Assert.True(profiler.IsCallTreeFull);
        IReadOnlyList<ProfileEntry> entries = profiler.GetEntries(1000);
        Assert.Equal(201, entries.Count);
        Assert.Equal(profiler.TotalTStates, entries.Aggregate(0ul, (sum, entry) => sum + entry.TStates));
        Assert.Contains("too small", machine.Program.Profile.DescribeTime());
    }

    [Fact]
    public void WaitingInHaltIsMeasured()
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        WriteCode(machine, 0x4000, "FB 76 18FC");
        machine.Core.Cpu.Registers.PC = 0x4000;
        Measure(machine, 10);

        Assert.InRange((double)machine.Debugger.Profiler.WaitingTStates / machine.Debugger.Profiler.TotalTStates, 0.5, 0.999);
        Assert.Contains("waiting in HALT", machine.Program.Profile.DescribeTime());
    }

    [Fact]
    public void ALineOfCHasTheTimeOfTheFunctionsItCalls()
    {
        string file = Path.Combine(_folder, "main.noi");
        File.WriteAllText(Path.Combine(_folder, "main.c"), "\nchar twice(char x) {\n  return x * 2;\n}\nvoid main(void) {\n  for (;;) {\n    counter = twice(counter);\n    }\n}\n");
        File.WriteAllLines(file,
        [
            "DEF C$main.c$2$0_0$2 0x8000", "DEF G$twice$0$0 0x8000", "DEF _twice 0x8000", "DEF C$main.c$3$1_0$2 0x8000",
            "DEF C$main.c$4$1_0$2 0x8004", "DEF XG$twice$0$0 0x8004", "DEF G$main$0$0 0x8010", "DEF _main 0x8010",
            "DEF C$main.c$7$3_0$6 0x8010", "DEF C$main.c$8$3_0$6 0x8016"
        ]);
        // twice: LD B,0 / DJNZ $ / RET; main: CALL twice / LD (9000h),A / JR main
        using TvcMachine machine = Create(0x8000, "0600 10FE C9", (0x8010, "CD0080 320090 18F8"));
        machine.Core.Cpu.Registers.PC = 0x8010;
        machine.Program.Attach(DebugFile.Load(file));
        Measure(machine, 10);

        Dictionary<string, ProfileEntry> functions = Routines(machine);
        Assert.Equal(["main", "twice"], functions.Keys.Order());
        Assert.Equal(3340ul, functions["twice"].Calls!.Average);
        IReadOnlyDictionary<int, ProfileEntry> lines = machine.Program.Profile.GetFileLines(Path.Combine(_folder, "main.c"));
        Assert.Equal([3, 4, 7, 8], lines.Keys.Order());
        Assert.InRange(lines[7].Percent, 0.1, 2);
        Assert.InRange(lines[7].TotalPercent, 99, 99.9);
        Assert.Equal(lines[3].TStates, lines[3].TotalTStates);
        Assert.InRange(lines[7].Count, lines[3].Count, lines[3].Count + 1);
        Assert.Contains("counter = twice(counter);", machine.Program.Profile.Describe(ProfileGrouping.Line, 5));
        Assert.Empty(machine.Program.Profile.GetFileLines(Path.Combine(_folder, "other.c")));
    }

    [Fact]
    public void LabelsInsideARoutineBelongToIt()
    {
        var symbols = new SymbolTable();
        foreach ((string name, ushort address) in new (string, ushort)[]
                 { ("_main", 0x4000), ("l_main_00103", 0x4004), ("screen.draw", 0x4010), ("screen.draw.loop", 0x4014), ("screen.clear", 0x4020) })
        {
            symbols.Add(new Symbol(name, address, null, "program", string.Empty));
        }

        Func<TvcAddress, string?> find = symbols.CreateRoutineLookup();
        Assert.Equal("_main", find(new TvcAddress(0x0006, TvcBank.U1)));
        Assert.Equal("screen.draw", find(new TvcAddress(0x0016, TvcBank.U1)));
        Assert.Equal("screen.clear", find(new TvcAddress(0x0020, TvcBank.U1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BasicLinesHaveTheTimeOfTheirSubroutines(bool isCompiled)
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        if (isCompiled)
        {
            string file = Path.Combine(_folder, "main.bas");
            File.WriteAllText(file, Gosub);
            BasicCompilation compilation = BasicCompiler.Compile(Gosub, file);
            machine.Debugger.IsProfiling = true;
            machine.Program.Restart(compilation.Segments, compilation.DebugInfo);
            machine.Session.RunFrames(1200);
        }
        else
        {
            machine.Core.Memory.LoadProgram(PortableTvcBasicProgram.Tokenize(Gosub));
            machine.Debugger.IsProfiling = true;
            machine.Type(KeyboardText.Parse("RUN\n"));
            machine.Session.RunFrames(1200);
        }

        Dictionary<string, ProfileEntry> lines = machine.Program.Profile.GetEntries(ProfileGrouping.Basic).ToDictionary(entry => entry.Name);
        Assert.Equal(["10", "100", "110", "120", "130", "20", "200", "210", "30", "40", "50"], lines.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(160ul, lines["110"].Count);
        Assert.Equal(4ul, lines["100"].Count);
        Assert.Equal(1ul, lines["20"].Count);
        double subroutine = lines["100"].Percent + lines["110"].Percent + lines["120"].Percent + lines["130"].Percent;
        Assert.InRange(subroutine, 80, 99.999);
        Assert.InRange(lines["20"].TotalPercent, lines["20"].Percent + 0.74 * subroutine, lines["20"].Percent + 0.76 * subroutine);
        Assert.InRange(lines["30"].TotalPercent, 0.24 * subroutine, 0.28 * subroutine + 2);
        Assert.InRange(lines["200"].TotalPercent, 0.24 * subroutine, lines["30"].TotalPercent);
        Assert.Equal(lines["40"].TStates, lines["40"].TotalTStates);
        Assert.Equal(100, lines.Values.Sum(line => line.Percent), 3);

        // The program ends within a second or two; what follows is not a part of line 50
        Assert.InRange(lines["50"].Percent, 0, 2);
        Assert.Contains("A=A+SQR(J)", machine.Program.Profile.Describe(ProfileGrouping.Basic, 3));
    }

    [Fact]
    public void WithoutTheRomOfBasic12ItSaysWhyThereAreNoLines()
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic22);
        machine.PowerOn();
        Measure(machine, 5);
        Assert.Contains("BASIC 1.2", machine.Program.Profile.Describe(ProfileGrouping.Basic, 10));
    }

    [Fact]
    public void AfterGoingBackTheCallsBeginAnew()
    {
        using TvcMachine machine = Create(0x4000, "CD1040 18FB", (0x4010, "0600 10FE C9"));
        AddLabels(machine, ("main", 0x4000), ("wait", 0x4010));
        machine.Session.History.IsEnabled = true;
        Measure(machine, 5);
        machine.Session.StepBack(over: false);
        ulong before = machine.Debugger.Profiler.TotalTStates;
        machine.Session.RunFrames(5);

        Assert.True(machine.Debugger.Profiler.TotalTStates > before);
        Assert.Equal(3340ul, Routines(machine)["wait"].Calls!.Longest);
    }

    private static Dictionary<string, ProfileEntry> Routines(TvcMachine machine) =>
        machine.Program.Profile.GetEntries(ProfileGrouping.Routine).ToDictionary(entry => entry.Name);

    private static void Measure(TvcMachine machine, int frames)
    {
        machine.Debugger.IsProfiling = true;
        machine.Session.RunFrames(frames);
    }

    /// <summary>A machine with code in RAM, interrupts off.</summary>
    private static TvcMachine Create(ushort start, string code, params (int Address, string Code)[] more)
    {
        var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        WriteCode(machine, start, code);
        foreach ((int address, string routine) in more)
        {
            WriteCode(machine, address, routine);
        }

        machine.Core.Cpu.Registers.PC = start;
        machine.Core.Cpu.Registers.SP = 0x7f00;
        machine.Core.Cpu.IFF1 = machine.Core.Cpu.IFF2 = 0;

        return machine;
    }

    private static void WriteCode(TvcMachine machine, int address, string code)
    {
        byte[] bytes = Convert.FromHexString(code.Replace(" ", string.Empty));
        for (int i = 0; i < bytes.Length; i++)
        {
            Assert.True(machine.Core.Memory.Poke(new TvcAddress((ushort)(address + i)), bytes[i]));
        }
    }

    private static void AddLabels(TvcMachine machine, params (string Name, int Address)[] labels)
    {
        foreach ((string name, int address) in labels)
        {
            machine.Debugger.Symbols.Add(new Symbol(name, (ushort)address, null, "program", string.Empty));
        }
    }
}
