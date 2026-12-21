using System.IO.Compression;
using System.Text;
using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

/// <summary>LOAD and SAVE of the ROM with files of the host, and what else makes loading comfortable.</summary>
public sealed class CassetteTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("yate-cassette").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12)]
    [InlineData(PortableTvcRomVersion.Basic21)]
    [InlineData(PortableTvcRomVersion.Basic22)]
    public void Basic_saves_and_loads_a_program(PortableTvcRomVersion rom)
    {
        using var machine = new TvcMachine(rom);
        machine.Core.Cassette.Folder = _folder;
        Type(machine, "10 PRINT 6*7\nSAVE \"First\"\nNEW\nLOAD \"first\"\nRUN\n");

        Assert.Contains("\n 42", Screen(machine));
        PortableProgramStorage saved = PortableTvcProgramFileLoader.Load(Path.Combine(_folder, "FIRST.CAS"));
        byte[] expected = Tokenize("10 PRINT 6*7\n");
        Assert.Equal(expected, saved.Data[..expected.Length]);
        Assert.Equal(0, new FileInfo(Path.Combine(_folder, "FIRST.CAS")).Length - 144 - saved.Length);
    }

    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12)]
    [InlineData(PortableTvcRomVersion.Basic22)]
    public void Basic_writes_and_reads_a_data_file(PortableTvcRomVersion rom)
    {
        using var machine = new TvcMachine(rom);
        machine.Core.Cassette.Folder = _folder;
        Type(machine, "10 OPEN OUTPUT \"D\"\n20 PRINT #5:\"HELLO\"\n30 PRINT #5:123\n40 CLOSE OUTPUT\nRUN\n");
        byte[] file = File.ReadAllBytes(Path.Combine(_folder, "D.CAS"));
        Assert.Equal(1, file[0]);
        Assert.StartsWith("HELLO", Encoding.Latin1.GetString(file, 128, file.Length - 128));

        Type(machine, "NEW\n10 OPEN \"D\"\n20 INPUT #5:A$\n30 INPUT #5:B\n40 PRINT A$;B+1\n50 CLOSE\nRUN\n");
        Assert.Contains("\nHELLO 124", Screen(machine));
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("zip")]
    [InlineData("64k_paging")]
    public void A_program_finds_its_second_part(string kind)
    {
        byte[] first = Cas("10 LOAD \"PART TWO\"\n");
        byte[] second = Cas("10 PRINT 6*7\n", autoStart: true);
        string file = Path.Combine(_folder, kind == "zip" ? "game.zip" : "game.cas");
        if (kind == "zip")
        {
            using ZipArchive archive = ZipFile.Open(file, ZipArchiveMode.Create);
            Add(archive, "1.cas", first);
            Add(archive, "sub/Part two.cas", second);
        }
        else
        {
            File.WriteAllBytes(file, first);
            File.WriteAllBytes(Path.Combine(_folder, "Part two.cas"), second);
        }

        using var machine = new TvcMachine(model: kind == "64k_paging" ? PortableTvcHardwareVersion.Tvc64kPaging : PortableTvcHardwareVersion.Tvc64k);
        machine.LoadBasic(file);
        Type(machine, "RUN\n");

        Assert.Contains("\n 42", Screen(machine));
    }

    [Fact]
    public void Without_a_name_the_started_program_is_loaded_again()
    {
        File.WriteAllBytes(Path.Combine(_folder, "a.cas"), Cas("10 PRINT 1\n"));
        string file = Path.Combine(_folder, "game.cas");
        File.WriteAllBytes(file, Cas("10 PRINT 6*7\n"));
        using var machine = new TvcMachine();
        machine.LoadBasic(file);
        Type(machine, "NEW\nLOAD\nRUN\n");

        Assert.Contains("\n 42", Screen(machine));
    }

    [Fact]
    public void Problems_are_errors_of_the_operating_system()
    {
        var messages = new List<string>();
        using var machine = new TvcMachine();
        machine.Core.Cassette.Message += messages.Add;
        machine.Core.Cassette.ProgramFile = Path.Combine(_folder, "game.cas");
        File.WriteAllBytes(Path.Combine(_folder, "short.cas"), new byte[100]);
        Type(machine, "10 PRINT 1\nLOAD \"NONE\"\nLOAD \"SHORT\"\nSAVE \"X\"\n");

        string screen = Screen(machine);
        Assert.Contains("236", screen); // end of tape
        Assert.Contains("231", screen); // wrong file
        Assert.Contains("230", screen); // protected
        Assert.Equal(3, messages.Count);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("../X", "_X.CAS")]
    [InlineData("CON", "_CON.CAS")]
    [InlineData("A.CAS", "A.CAS")]
    [InlineData("C:X", "C_X.CAS")]
    public void Names_stay_in_the_folder(string name, string expected)
    {
        string inner = Directory.CreateDirectory(Path.Combine(_folder, "inner")).FullName;
        using var machine = new TvcMachine();
        machine.Core.Cassette.Folder = inner;
        Type(machine, $"10 PRINT 1\nSAVE \"{name}\"\n");

        Assert.Equal([Path.Combine(inner, expected)], Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_tape_comes_before_the_files()
    {
        File.WriteAllBytes(Path.Combine(_folder, "game.cas"), Cas("10 PRINT 1\n"));
        using var machine = new TvcMachine();
        machine.Core.Cassette.Folder = _folder;
        machine.Core.Tape.Insert(PortableTvcTapeFile.FromCas("game", Cas("10 PRINT 6*7\n")));
        Type(machine, "LOAD \"GAME\"\n");

        Assert.True(machine.Core.Tape.IsMotorOn);
    }

    [Fact]
    public void Going_back_does_not_use_the_files_again()
    {
        string file = Path.Combine(_folder, "A.CAS");
        File.WriteAllBytes(file, Cas("10 PRINT 6*7\n"));
        using var machine = new TvcMachine();
        machine.Session.History.IsEnabled = true;
        machine.Core.Cassette.Folder = _folder;
        machine.Session.RunFrames(5);
        ulong start = machine.Session.History.Position;
        Type(machine, "LOAD \"A\"\nSAVE \"B\"\nRUN\n");
        ulong end = machine.Session.History.Position;
        string screen = Screen(machine);
        Assert.Contains("\n 42", screen);

        machine.Session.GoTo(start);
        Assert.DoesNotContain("42\n", Screen(machine));
        File.Delete(file);
        File.Delete(Path.Combine(_folder, "B.CAS"));
        machine.Session.GoTo(end);
        Assert.Equal(screen, Screen(machine));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_state_keeps_an_open_file()
    {
        using var machine = new TvcMachine();
        machine.Core.Cassette.Folder = _folder;
        Type(machine, "OPEN OUTPUT \"D\"\nPRINT #5:\"ONE\"\n");
        byte[] state = machine.Session.SaveState();
        Type(machine, "PRINT #5:\"TWO\"\nCLOSE OUTPUT\n");
        Assert.Contains("TWO", File.ReadAllText(Path.Combine(_folder, "D.CAS")));

        machine.Session.LoadState(state);
        Type(machine, "PRINT #5:\"SIX\"\nCLOSE OUTPUT\n");
        string content = File.ReadAllText(Path.Combine(_folder, "D.CAS"));
        Assert.Contains("ONE", content);
        Assert.Contains("SIX", content);
        Assert.DoesNotContain("TWO", content);
    }

    [Fact]
    public void The_debugger_steps_over_a_call_and_sees_what_is_loaded()
    {
        File.WriteAllBytes(Path.Combine(_folder, "A.CAS"), Cas("10 PRINT 6*7\n"));
        using var machine = new TvcMachine();
        machine.Core.Cassette.Folder = _folder;
        machine.Session.TypeKeys(KeyboardText.Parse("LOAD \"A\"\n"));
        Breakpoint call = machine.Debugger.AddExecute(new TvcAddress(0x0030), "[[SP]] == 0xD3");
        Assert.Equal(DebugStopReason.Breakpoint, machine.Session.RunFrames(300).Reason);
        machine.Debugger.Remove(call.Id);
        ushort after = (ushort)(machine.Core.Memory.PeekWord(machine.Core.Cpu.Registers.SP) + 1);
        Assert.Equal(DebugStopReason.StepCompleted, machine.Session.StepOut(1_000_000).Reason);
        Assert.Equal(after, machine.Core.Cpu.Registers.PC);

        machine.Debugger.Add(new Breakpoint { Kind = BreakpointKind.MemoryWrite, Address = new TvcAddress(0x19ef + 3) });
        Assert.Equal(DebugStopReason.Breakpoint, machine.Session.RunFrames(100).Reason);
    }

    [Fact]
    public void A_tape_loads_at_full_speed_and_starts()
    {
        using var machine = new TvcMachine();
        EmulatorSession session = machine.Session;
        session.FastLoadingEnabled = true;
        string text = $"10 PRINT 6*7\n20 REM {new string('X', 200)}\n30 REM {new string('Y', 200)}\n40 REM {new string('Z', 200)}\n";
        session.Core.Tape.Insert(PortableTvcTapeFile.FromCas("game", Cas(text)));
        ulong before = session.Core.TotalTStates;
        long clock = Environment.TickCount64;
        session.LoadTapeAndRun();
        session.Start();
        while (!Screen(machine).Contains("\n 42") && Environment.TickCount64 - clock < 20_000)
        {
            Thread.Sleep(20);
        }

        double seconds = (Environment.TickCount64 - clock) / 1000.0;
        session.Stop();
        double machineSeconds = (double)(session.Core.TotalTStates - before) / PortableTvcCore.CpuClock;
        Assert.Contains("\n 42", Screen(machine));
        Assert.True(machineSeconds > 2 * seconds, $"{machineSeconds:0.0} seconds of the machine took {seconds:0.0}");
    }

    [Fact]
    public void The_printer_shows_the_rom_when_it_is_ready()
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        core.RunFrame();
        Assert.Equal(0x80, core.Ports.Read(0x59) & 0x80);
        core.Ports.Write(0x06, 0x80);
        core.Ports.Write(0x06, 0x00);
        Assert.Equal(0, core.Ports.Read(0x59) & 0x80);
        core.RunForTStates(100);
        Assert.Equal(0x80, core.Ports.Read(0x59) & 0x80);
    }

    private static void Add(ZipArchive archive, string name, byte[] content)
    {
        using Stream stream = archive.CreateEntry(name).Open();
        stream.Write(content);
    }

    private static byte[] Tokenize(string text)
    {
        PortableProgramStorage program = PortableTvcBasicProgram.Tokenize(text);

        return program.Data[..program.Length];
    }

    private static byte[] Cas(string text, bool autoStart = false) => PortableTvcCasWriter.Wrap(Tokenize(text), autoStart);

    /// <summary>One line after the other, because BASIC loses keys while it works on a line.</summary>
    private static void Type(TvcMachine machine, string text)
    {
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            machine.Type(KeyboardText.Parse(line + "\n"));
            machine.Session.RunFrames(line == "RUN" ? 60 : 25);
        }
    }

    private static string Screen(TvcMachine machine) => string.Join('\n', machine.ReadTextScreen());
}
