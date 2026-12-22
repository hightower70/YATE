using System.Globalization;
using System.Text;
using Xunit;
using Xunit.Abstractions;
using YATE.Automation;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using YATE.Core.Platform;
using YATE.Ide.Contracts;

namespace YATE.Tests;

/// <summary>
/// Runs BASIC programs both in the ROM 1.2 interpreter and compiled, and compares the screens (BASIC_COMPILER_PLAN.md,
/// section 9). When they differ, the interpreter is right.
/// </summary>
public sealed class BasicCompilerTests(ITestOutputHelper output)
{
    private static string Corpus(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Basic", name), Encoding.UTF8);

    /// <summary>Every program of TestData/Basic; <c>name.in</c> holds the lines typed while it runs.</summary>
    public static IEnumerable<object[]> CorpusPrograms() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestData", "Basic"), "*.bas")
            .Select(path => new object[] { Path.GetFileName(path) })
            .OrderBy(row => (string)row[0], StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(CorpusPrograms))]
    public void CompiledProgramsPrintWhatTheInterpreterPrints(string name)
    {
        string source = Corpus(name);
        string typedFile = Path.Combine(AppContext.BaseDirectory, "TestData", "Basic", Path.ChangeExtension(name, ".in"));
        string[]? typed = File.Exists(typedFile) ? File.ReadAllText(typedFile).Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries) : null;
        BasicEnding? interpretedEnding = null, compiledEnding = null;
        using var interpretedTape = new TapeFolder();
        using var compiledTape = new TapeFolder();
        string[] interpreted = BasicRun.Interpret(source, typed: typed, ending: e => interpretedEnding = e, cassette: interpretedTape.Path);
        BasicCompilation compilation = BasicCompiler.Compile(source, name);
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        string[] compiled = BasicRun.Compiled(compilation, typed: typed, ending: e => compiledEnding = e, cassette: compiledTape.Path);
        output.WriteLine("interpreted:\n" + string.Join("\n", interpreted) + "\ncompiled:\n" + string.Join("\n", compiled));
        Assert.Equal(interpreted, compiled);
        Assert.Equal(interpretedTape.Files(), compiledTape.Files()); // what OPEN and PRINT # wrote
        if (typed is null)
        {
            // the picture and the sound when the program ends, at END or after an error message
            Assert.NotNull(interpretedEnding);
            Assert.Equal(interpretedEnding.Sound, compiledEnding!.Sound);
            if (interpretedEnding.Picture != compiledEnding.Picture)
            {
                string folder = Path.Combine(Path.GetTempPath(), "yate-basic-pictures");
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, Path.ChangeExtension(name, ".interpreted.ppm")), interpretedEnding.Ppm);
                File.WriteAllBytes(Path.Combine(folder, Path.ChangeExtension(name, ".compiled.ppm")), compiledEnding.Ppm);
                Assert.Fail($"The pictures differ; both are in {folder}.");
            }
        }
    }

    [Fact]
    public void LprintSendsThePrinterWhatTheInterpreterSends()
    {
        const string source = "10 LPRINT \"HELLO\";12,-3\n20 LPRINT AT 1,1:TAB(5);\"X\",\"Y\"\n30 LPRINT\n40 A$=\"END\":LPRINT A$;\n50 LPRINT USING \"##.#|\":1.25,2\n60 PRINT \"DONE\"\n";
        string interpretedFile = Path.GetTempFileName(), compiledFile = Path.GetTempFileName();
        try
        {
            string[] interpreted = BasicRun.Interpret(source, printTo: interpretedFile);
            string[] compiled = BasicRun.Compiled(BasicCompiler.Compile(source), printTo: compiledFile);
            Assert.Equal(interpreted, compiled);
            string printed = File.ReadAllText(interpretedFile);
            output.WriteLine(printed);
            Assert.Contains("HELLO", printed, StringComparison.Ordinal);
            Assert.Contains(" 1.2|", printed, StringComparison.Ordinal);
            Assert.Equal(printed, File.ReadAllText(compiledFile));
        }
        finally
        {
            File.Delete(interpretedFile);
            File.Delete(compiledFile);
        }
    }

    [Fact]
    public void MachineCodeAfterTheProgramStaysWhereItWas()
    {
        // The code after the program's end mark is "LD HL,(a+4) : RET" and the word it reads; the program changes the word.
        // It uses no variable: RUN in the interpreter puts them just after the end mark, over the machine code.
        static string Lines(int a) => string.Create(CultureInfo.InvariantCulture,
            $"10 PRINT USR({a})\n20 POKE {a + 4},57:POKE {a + 5},48:PRINT USR({a})\n30 PRINT PEEK({a}),PEEK({a + 3})\n");
        int offset = PortableTvcBasicProgram.Tokenize(Lines(1000)).Length; // as many digits as the address;
        int address = 0x19ef + offset;
        string source = Lines(address) + $"BYTESOFFSET {offset}\nBYTES \\x2a\\x{address + 4 & 0xff:x2}\\x{address + 4 >> 8:x2}\\xc9\\x07\\x00\n";
        string[] interpreted = BasicRun.Interpret(source);
        BasicCompilation compilation = BasicCompiler.Compile(source, "bytes.bas");
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        string[] compiled = BasicRun.Compiled(compilation);
        output.WriteLine(string.Join("\n", interpreted));
        Assert.Equal(["RUN", " 7", " 12345", " 42      201", "ok"], interpreted);
        Assert.Equal(interpreted, compiled);
        Assert.Equal(address + 6, compilation.EntryAddress);
    }

    [Fact]
    public void CtrlEscStopsACompiledProgramAsItStopsTheInterpreter()
    {
        const string source = "10 I=0\n20 I=I+1\n30 GOTO 20\n";
        string[] interpreted = BasicRun.Interpret(source, stopAfterFrames: 20);
        string[] compiled = BasicRun.Compiled(BasicCompiler.Compile(source), stopAfterFrames: 20);
        Assert.Equal(interpreted, compiled);
        Assert.Contains(compiled, row => row.StartsWith("STOP at line ", StringComparison.Ordinal));
    }

    [Fact]
    public void CtrlEscInInputStopsTheProgramAsInTheInterpreter()
    {
        const string source = "10 PRINT \"A\"\n20 INPUT A\n30 PRINT \"NEVER\"\n";
        string[] interpreted = BasicRun.Interpret(source, stopAfterFrames: 60);
        string[] compiled = BasicRun.Compiled(BasicCompiler.Compile(source), stopAfterFrames: 60);
        Assert.Equal(interpreted, compiled);
        Assert.Contains(compiled, row => row.StartsWith("STOP at line 20", StringComparison.Ordinal));
    }

    [Fact]
    public void VariablesStayVisibleToBasicAfterTheProgram()
    {
        BasicCompilation compilation = BasicCompiler.Compile("10 A=6*7:B=A/2\n");
        string[] screen = BasicRun.Compiled(compilation, then: "PRINT A;B:C=1:PRINT C+A\n");
        Assert.Equal(["RUN", "ok", "PRINT A;B:C=1:PRINT C+A", " 42  21", " 43", "ok"], screen);
    }

    [Fact]
    public void TheProgramRunsAgainFromZero()
    {
        BasicCompilation compilation = BasicCompiler.Compile("10 PRINT A:A=A+1\n");
        string[] screen = BasicRun.Compiled(compilation, then: "RUN\n");
        Assert.Equal(["RUN", " 0", "ok", "RUN", " 0", "ok"], screen);
    }

    [Fact]
    public void TheCasFileLoadsAndStartsInAFreshMachine()
    {
        string folder = Path.Combine(Path.GetTempPath(), "yate-basic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            BasicCompilation compilation = BasicCompiler.Compile(Corpus("count.bas"));
            string cas = Path.Combine(folder, "count.cas");
            File.WriteAllBytes(cas, compilation.CasFile);

            using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
            machine.PowerOn();
            Assert.True(machine.LoadBasic(cas)); // it asks to be started
            machine.Type(KeyboardText.Parse("RUN\n"));
            string[] screen = BasicRun.WaitForPrompt(machine, "RUN");
            Assert.Equal(["RUN", " 1  2  3  4  5  6  7  8  9  10", "DONE 11", "ok"], screen);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ABreakpointOnABasicLineStopsTheCompiledProgramThere()
    {
        string file = Path.Combine(Path.GetTempPath(), "count.bas");
        BasicCompilation compilation = BasicCompiler.Compile(Corpus("count.bas"), file);
        BasicDebugInfo debugInfo = compilation.DebugInfo!;
        Assert.True(debugInfo.TryGetAddress(file, 4, out int line40)); // text line 4 is BASIC line 40
        Assert.Equal(compilation.DebugInfo!.Symbols["L40"], line40);

        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        machine.LoadProgram(compilation.Segments, debugInfo);
        DebugStop start = machine.StartProgram((ushort)compilation.EntryAddress);
        Assert.Equal(compilation.EntryAddress, start.ProgramCounter);

        machine.Program.SourceBreakpoints.Toggle(file, 4);
        DebugStop stop = machine.Session.RunFrames(50);
        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(line40, stop.ProgramCounter);
        Assert.True(debugInfo.TryGetLocation(stop.ProgramCounter + 3, out string where, out int textLine));
        Assert.Equal((file, 4), (where, textLine));
        Assert.Equal(1m, TvcBasicNumberOf(machine, debugInfo.Symbols["I"])); // I=I+1 has not run yet
        stop = machine.Session.RunFrames(50);
        Assert.Equal(line40, stop.ProgramCounter);
        Assert.Equal(2m, TvcBasicNumberOf(machine, debugInfo.Symbols["I"]));
    }

    [Fact]
    public void TheDebuggersStartRunsTheCodeWithoutTheLoaderLine()
    {
        // Build and run, and Compile and run, load only the code and start it with PRINT USR
        BasicCompilation compilation = BasicCompiler.Compile(Corpus("count.bas"));
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        machine.LoadProgram(compilation.Segments, compilation.DebugInfo);
        machine.StartProgram((ushort)compilation.EntryAddress);
        string[] screen = BasicRun.WaitForPrompt(machine, "PRINT USR(" + compilation.EntryAddress + ")");
        Assert.Equal(["PRINT USR(" + compilation.EntryAddress + ")", " 1  2  3  4  5  6  7  8  9  10", "DONE 11", "ok"], screen);
    }

    [Theory]
    [InlineData("10 GOTO 20\n", "Line 10: There is no line 20: Line missing.", 1)]
    [InlineData("10 PRINT 1\n20 LIST\n", "Line 20: LIST does not work in a compiled program.", 2)]
    [InlineData("10 PRINT 1;#1,\"X\"\n", "Line 10: # can only come first in PRINT: Not understood.", 1)]
    [InlineData("10 INPUT #5,A$\n", "Line 10: , is not expected after INPUT #n; a colon is: Not understood.", 1)]
    [InlineData("10 OPEN #5 \"A\"\n", "Line 10: \"A\" is not expected after #n; a colon is: Not understood.", 1)]
    [InlineData("10 PRINT \"A\";AT 1,1\n", "Line 10: AT can only come first in PRINT: Not understood.", 1)]
    [InlineData("10 SET CHARACTER 128,\"AB\"\n", "Line 10: A string in SET PALETTE or SET CHARACTER is not compiled; give the bytes.", 1)]
    [InlineData("10 PLOT 1,2 3,4\n", "Line 10: 3 is not expected after a point; ; or , is: Not understood.", 1)]
    [InlineData("10 PRINT 1+\"A\"\n", "Line 10: A number is needed here, not a string: Type mismatch.", 1)]
    [InlineData("\n\n10 PRINT (1\n", "Line 10: ) is missing before the end of the statement: Not understood.", 3)]
    [InlineData("10 RENUMBER\n", "Line 10: RENUMBER is not in BASIC 1.2.", 1)]
    public void ErrorsPointAtTheTextLine(string source, string message, int textLine)
    {
        BasicCompilation compilation = BasicCompiler.Compile(source, "x.bas");
        Diagnostic error = Assert.Single(compilation.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((message, textLine, "x.bas"), (error.Message, error.Line, error.File));
    }

    [Fact]
    public void TheListingCanBeReadBackAsADebugFile()
    {
        BasicCompilation compilation = BasicCompiler.Compile(Corpus("count.bas"));
        var listing = YATE.Automation.Debugging.ListingFile.Parse("count.lst", compilation.Listing.Split('\n'));
        Assert.Equal(compilation.EntryAddress, listing.Symbols["rt_start"]);
        int row = listing.FindRow((ushort)compilation.DebugInfo!.Symbols["L30"]);
        Assert.Contains("L30:", listing.Lines[row - 1].Text);
        Assert.Contains("30 PRINT I;", string.Join("\n", listing.Lines.Take(row).Select(l => l.Text)));
    }

    [Fact]
    public async Task TheToolchainCompilesTheMainFileAndWritesTheTapeFile()
    {
        string folder = Path.Combine(Path.GetTempPath(), "yate-basic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string main = Path.Combine(folder, "main.bas");
            File.WriteAllText(main, Corpus("count.bas"));
            var plugin = new YATE.Ide.Plugin.TvcBasic.TvcBasicPlugin();
            IProjectType type = Assert.Single(plugin.ProjectTypes);
            Assert.Equal(".bas", Assert.Single(Assert.Single(plugin.Languages).FileExtensions));
            Assert.Contains("PRINT", Assert.Single(plugin.Languages).GetHighlightingXshd());

            CompileResult result = await type.Toolchain.CompileAsync(new CompileRequest
            {
                ProjectDirectory = folder,
                MainFile = main,
                Target = type.Targets[0],
                Settings = new Dictionary<string, string> { [YATE.Ide.Plugin.TvcBasic.TvcBasicPlugin.StopKeySetting] = "false" },
            });

            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.True(File.Exists(Path.Combine(folder, "build", "main.cas")));
            Assert.True(File.Exists(Path.Combine(folder, "build", "main.lst")));
            Assert.True(result.DebugInfo!.TryGetAddress(main, 5, out _));
            BasicCompilation withStopKey = BasicCompiler.Compile(Corpus("count.bas"));
            Assert.True(result.Segments[0].Data.Length < withStopKey.Code.Length); // no CALL FF9Dh at each line

            File.WriteAllText(main, "10 GOTO 99\n");
            result = await type.Toolchain.CompileAsync(new CompileRequest { ProjectDirectory = folder, MainFile = main, Target = type.Targets[0] });
            Assert.False(result.Success);
            Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Line == 1 && d.File == main);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static decimal TvcBasicNumberOf(TvcMachine machine, int address)
    {
        byte[] bytes = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            bytes[i] = machine.Core.Memory.Peek(new TvcAddress((ushort)(address + i)));
        }

        return YATE.Core.Emulation.Basic.TvcBasicNumber.FromVariable(bytes).ToDecimal();
    }
}

/// <summary>Runs a BASIC program in the interpreter or compiled, from <c>RUN</c> to the prompt, and reads the screen.</summary>
/// <summary>The picture and the sound register writes when a program reached END or an error.</summary>
internal sealed record BasicEnding(string Picture, string Sound, byte[] Ppm);

internal static class BasicRun
{
    private const int MaxFrames = 3000;

    /// <param name="typed">Lines typed while the program runs, for INPUT and GET, one each 60 frames.</param>
    /// <param name="ending">Without typed lines: called with the picture and sound at END or at an error.</param>
    /// <param name="printTo">A file the printer writes to.</param>
    /// <param name="cassette">The folder that OPEN, PRINT # and INPUT # use instead of a tape.</param>
    public static string[] Interpret(
        string source, int? stopAfterFrames = null, string[]? typed = null, Action<BasicEnding>? ending = null, string? printTo = null,
        string? cassette = null)
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.Core.Cassette.Folder = cassette;
        machine.PowerOn();
        machine.Core.Memory.LoadProgram(PortableTvcBasicProgram.Tokenize(source));
        return RunToPrompt(machine, stopAfterFrames, null, typed, ending, printTo);
    }

    public static string[] Compiled(
        BasicCompilation compilation, int? stopAfterFrames = null, string? then = null, string[]? typed = null, Action<BasicEnding>? ending = null,
        string? printTo = null, string? cassette = null)
    {
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.Core.Cassette.Folder = cassette;
        machine.PowerOn();
        machine.Core.Memory.LoadProgram(compilation.ToStorage());
        return RunToPrompt(machine, stopAfterFrames, then, typed, ending, printTo);
    }

    private static string[] RunToPrompt(
        TvcMachine machine, int? stopAfterFrames, string? then, string[]? typed, Action<BasicEnding>? ending = null, string? printTo = null)
    {
        if (printTo is not null)
        {
            machine.Core.Printer.StartLogging(printTo);
        }

        try
        {
            return RunToPromptPrinting(machine, stopAfterFrames, then, typed, ending);
        }
        finally
        {
            machine.Core.Printer.StopLogging();
        }
    }

    private static string[] RunToPromptPrinting(TvcMachine machine, int? stopAfterFrames, string? then, string[]? typed, Action<BasicEnding>? ending)
    {
        if (ending is not null && typed is null && stopAfterFrames is null)
        {
            ending(RunToEnd(machine));
        }
        else
        {
            machine.Type(KeyboardText.Parse("RUN\n"));
        }

        foreach (string line in typed ?? [])
        {
            machine.Session.RunFrames(60);
            machine.Type(KeyboardText.Parse(line.Replace("\\r", "\n")));
        }

        if (stopAfterFrames is { } frames)
        {
            machine.Session.RunFrames(frames);
            machine.Type([KeyboardText.ParseKey("Ctrl+Escape", 5)]);
        }

        WaitForPrompt(machine, "RUN");
        if (then is not null)
        {
            machine.Type(KeyboardText.Parse(then));
            machine.Session.RunFrames(50);
        }

        return FromLine(machine, "RUN");
    }

    /// <summary>
    /// Runs until the program is over: the last line on the screen is the prompt, or, after an error (the ROM shows no prompt
    /// then), the screen stays the same. Returns the screen from <paramref name="command"/>.
    /// </summary>
    public static string[] WaitForPrompt(TvcMachine machine, string command)
    {
        string[] last = [];
        int still = 0;
        for (int frame = 0; frame < MaxFrames; frame += 10)
        {
            string[] rows = FromLine(machine, command);
            bool cleared = !machine.ReadTextScreen().Any(r => r.TrimEnd() == command); // CLS or GRAPHICS
            if ((rows.Length > 1 || cleared && rows.Length == 1) && rows[^1] == "ok")
            {
                return rows;
            }

            still = rows.SequenceEqual(last) ? still + 1 : 0;
            if (still >= 10 && rows.Any(r => r.StartsWith("*** ", StringComparison.Ordinal)))
            {
                return rows;
            }

            last = rows;
            machine.Session.RunFrames(10);
        }

        throw new TimeoutException("The program did not come back to the prompt:\n" + string.Join("\n", FromLine(machine, command)));
    }

    /// <summary>Types RUN and runs to the prompt's code (DADAh), which both the interpreter and the compiled program reach at
    /// END, after an error message and after STOP, before the prompt's cursor blinks.</summary>
    private static BasicEnding RunToEnd(TvcMachine machine)
    {
        Breakpoint point = machine.Debugger.AddExecute(new TvcAddress(0xdada));
        try
        {
            DebugStop stop = machine.Type(KeyboardText.Parse("RUN\n"));
            for (int frame = 0; frame < MaxFrames; frame += 10)
            {
                if (stop.Reason != DebugStopReason.Breakpoint)
                {
                    stop = machine.Session.RunFrames(10);
                }

                if (stop.Reason == DebugStopReason.Breakpoint)
                {
                    HostVideoFrame picture = machine.Core.Video.RenderStill();
                    int[] pixels = picture.Int32Pixels;
                    var bytes = new byte[pixels.Length * 4];
                    Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
                    string sound = string.Join(" ", machine.Sound.Writes.Select(w => $"{w.Port}:{w.Value:X2}"));
                    return new BasicEnding(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), sound, Ppm(picture));
                }
            }

            throw new TimeoutException("The program did not come back to the prompt's code.");
        }
        finally
        {
            machine.Debugger.Remove(point.Id);
        }
    }

    private static byte[] Ppm(HostVideoFrame picture)
    {
        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes($"P6 {picture.Width} {picture.Height} 255\n"));
        for (int y = 0; y < picture.Height; y++)
        {
            for (int x = 0; x < picture.Width; x++)
            {
                int pixel = picture.Int32Pixels[y * picture.Stride / 4 + x];
                stream.WriteByte((byte)(pixel >> 16));
                stream.WriteByte((byte)(pixel >> 8));
                stream.WriteByte((byte)pixel);
            }
        }

        return stream.ToArray();
    }

    private static string[] FromLine(TvcMachine machine, string command)
    {
        string[] rows = machine.ReadTextScreen().Select(r => r.TrimEnd()).ToArray();
        int start = Array.IndexOf(rows, command);
        int end = Array.FindLastIndex(rows, r => r.Length > 0);
        return start < 0 ? rows.Where(r => r.Length > 0).ToArray() : rows[start..(end + 1)].Where(r => r.Length > 0).ToArray();
    }
}

/// <summary>A new folder for the cassette of one run, deleted afterwards.</summary>
internal sealed class TapeFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("yate-tape-").FullName;

    /// <summary>The files written, by name, as hex.</summary>
    public string[] Files() => [.. Directory.GetFiles(Path).Order(StringComparer.Ordinal)
        .Select(file => System.IO.Path.GetFileName(file) + ": " + Convert.ToHexString(File.ReadAllBytes(file)))];

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
