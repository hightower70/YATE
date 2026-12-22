using System.Globalization;
using System.Text;
using Xunit;
using Xunit.Abstractions;
using YATE.Automation;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;

namespace YATE.Tests;

/// <summary>
/// The speed report of BASIC_COMPILER_PLAN.md (section 9, item 7, and Phase 6): each program of TestData/BasicBench runs
/// interpreted, compiled without Phase 6's optimisations and compiled with them, timed in emulated T-states from the RUN
/// statement to END, so the numbers repeat. The screens must be the same, and the optimised program must be at least
/// <see cref="Target"/> times faster than the interpreter, except for the ones in <see cref="RomBound"/>, which spend
/// their time in the ROM's own routines.
/// </summary>
public sealed class BasicBenchmarkTests(ITestOutputHelper output)
{
    /// <summary>
    /// The speed-up every benchmark must reach (the plan's Phase 6 target, set from the measurements before it: compiled
    /// programs were 0.85× to 4.2× as fast as interpreted). Integer loops reach 6× to 8×; the others keep fractions in
    /// BASIC's BCD numbers and stay near 2.5×.
    /// </summary>
    private const double Target = 2.0;

    /// <summary>Programs that mostly wait for the ROM (drawing, functions, strings): reported, held to 1×.</summary>
    private static readonly HashSet<string> RomBound = ["plot.bas", "bm8_functions.bas", "strings.bas"];

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "TestData", "BasicBench");

    public static IEnumerable<object[]> Benchmarks() =>
        Directory.GetFiles(Folder, "*.bas").Select(path => new object[] { Path.GetFileName(path) }).OrderBy(row => (string)row[0], StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Benchmarks))]
    public void CompiledProgramsAreFasterAndPrintTheSame(string name)
    {
        string source = File.ReadAllText(Path.Combine(Folder, name), Encoding.UTF8);
        BasicBenchmark.Result interpreted = BasicBenchmark.Interpret(source);
        BasicCompilation compilation = BasicCompiler.Compile(source, name);
        BasicCompilation plainCompilation = BasicCompiler.Compile(source, name, new BasicCompilerOptions { Optimize = false });
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        BasicBenchmark.Result compiled = BasicBenchmark.Compiled(compilation);
        BasicBenchmark.Result plain = BasicBenchmark.Compiled(plainCompilation);
        double speedUp = (double)interpreted.TStates / compiled.TStates;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name}: interpreted {interpreted.TStates} T, not optimised {plain.TStates} T, optimised {compiled.TStates} T, {speedUp:0.0}x, {compilation.Code.Length} bytes"));
        output.WriteLine(string.Join("\n", interpreted.Screen));
        BasicBenchmark.Note(name, interpreted.TStates, plain.TStates, plainCompilation.Code.Length, compiled.TStates, compilation.Code.Length);
        Assert.Equal(interpreted.Screen, plain.Screen);
        Assert.Equal(interpreted.Screen, compiled.Screen);
        Assert.Equal("ok", interpreted.Screen[^1]); // timed to END, not to an error
        Assert.True(speedUp >= (RomBound.Contains(name) ? 1.0 : Target), string.Create(CultureInfo.InvariantCulture, $"{name} is only {speedUp:0.00}x faster."));
    }
}

/// <summary>Times a BASIC program from its RUN statement to its END in emulated T-states.</summary>
internal static class BasicBenchmark
{
    internal sealed record Result(string[] Screen, ulong TStates);

    /// <summary>ROM 1.2's handler of RUN: the dispatcher's table at C067h, at (NOT D8h)·2.</summary>
    private const ushort RunEntry = 0xc067 + (0xff - 0xd8) * 2;

    public static Result Interpret(string source)
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        machine.Core.Memory.LoadProgram(PortableTvcBasicProgram.Tokenize(source));
        return Time(machine);
    }

    public static Result Compiled(BasicCompilation compilation)
    {
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        machine.Core.Memory.LoadProgram(compilation.ToStorage());
        return Time(machine);
    }

    private static Result Time(TvcMachine machine)
    {
        ushort run = machine.Core.Memory.PeekWord(RunEntry);
        machine.Debugger.ClearLog();
        Breakpoint start = machine.Debugger.Add(new Breakpoint { Kind = BreakpointKind.Execute, Address = new TvcAddress(run), Trace = true });
        Breakpoint end = machine.Debugger.Add(new Breakpoint { Kind = BreakpointKind.Execute, Address = new TvcAddress(Rom12.End), Trace = true });
        machine.Type(KeyboardText.Parse("RUN\n"));
        string[] screen = BasicRun.WaitForPrompt(machine, "RUN");
        ulong? started = Clock(machine, start), ended = Clock(machine, end);
        if (started is null || ended is null || ended < started)
        {
            throw new InvalidOperationException("The program did not run from RUN to END:\n" + string.Join("\n", screen));
        }

        return new Result(screen, ended.Value - started.Value);
    }

    /// <summary>The clock of the breakpoint's first hit, from the debugger's log ("#3 exec C0B5, clock 1234").</summary>
    private static ulong? Clock(TvcMachine machine, Breakpoint breakpoint)
    {
        string prefix = $"#{breakpoint.Id} ";
        string? line = machine.Debugger.Log.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        return line is null ? null : ulong.Parse(line[(line.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture);
    }

    /// <summary>Adds a line to the report file named by YATE_BASIC_BENCH, if it is set.</summary>
    public static void Note(string name, ulong interpreted, ulong plain, int plainBytes, ulong compiled, int bytes)
    {
        string? file = Environment.GetEnvironmentVariable("YATE_BASIC_BENCH");
        if (file is not null)
        {
            lock (typeof(BasicBenchmark))
            {
                File.AppendAllText(file, string.Create(CultureInfo.InvariantCulture,
                    $"| {name} | {interpreted:N0} | {plain:N0} | {(double)interpreted / plain:0.0}x | {plainBytes} | {compiled:N0} | {(double)interpreted / compiled:0.0}x | {bytes} |\n"));
            }
        }
    }
}
