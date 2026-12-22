using System.Text;
using Xunit;
using YATE.Basic;

namespace YATE.Tests;

/// <summary>
/// Phase 6 of BASIC_COMPILER_PLAN.md: the optimisations change how fast a program runs, never what it prints. The
/// corpus programs opt_*.bas compare them with the interpreter; these tests compare them with the plain build and check
/// what the build report says each optimisation did.
/// </summary>
public sealed class BasicOptimisationTests
{
    private static readonly BasicCompilerOptions Plain = new() { Optimize = false };

    public static IEnumerable<object[]> OptimisationPrograms() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestData", "Basic"), "opt_*.bas")
            .Select(path => new object[] { Path.GetFileName(path) })
            .OrderBy(row => (string)row[0], StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(OptimisationPrograms))]
    public void OptimisedAndPlainBuildsPrintTheSame(string name)
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Basic", name), Encoding.UTF8);
        BasicCompilation optimised = BasicCompiler.Compile(source, name);
        BasicCompilation plain = BasicCompiler.Compile(source, name, Plain);
        Assert.True(optimised.Success && plain.Success);
        Assert.NotEqual(optimised.Code, plain.Code);
        Assert.Equal(BasicRun.Compiled(plain), BasicRun.Compiled(optimised));
    }

    [Fact]
    public void TheReportSaysWhereTheBytesWentAndWhatWasOptimised()
    {
        const string source = "10 K=1:A=2*3\n20 FOR I=1 TO 3:A=A+K:NEXT\n30 PRINT A\n";
        string report = Report(BasicCompiler.Compile(source, "r.bas"));
        Assert.Matches(@"Size: \d+ bytes of statements, \d+ of runtime routines, \d+ of data\.", report);
        Assert.Contains("1 constants folded", report);    // 2*3
        Assert.Contains("1 static FOR loops", report);
        Assert.Contains("2 direct stores", report);       // K=1, A=6
        Assert.Contains("1 integer paths", report);       // A=A+K

        Assert.EndsWith("Not optimised.", Report(BasicCompiler.Compile(source, "r.bas", Plain)));
    }

    [Theory]
    [InlineData("10 A=K/2*3+4-5\n", 0)]     // no reassociation: 4-5 is not worked out on its own
    [InlineData("10 A=3*4-5+K\n", 0)]       // the whole expression is not constant
    [InlineData("10 PRINT 3*4-5\n", 1)]
    [InlineData("10 PRINT 7/2\n", 0)]       // not an integer
    [InlineData("10 PRINT 99999*99999\n", 1)]
    [InlineData("10 PRINT 99999*999999\n", 0)] // 10 digits or more: the ROM rounds
    public void OnlyExactIntegerConstantsAreFolded(string source, int folded)
    {
        Assert.Contains($" {folded} constants folded", Report(BasicCompiler.Compile(source, "f.bas")));
    }

    [Theory]
    [InlineData("10 FOR I=1 TO 3\n20 PRINT I\n30 NEXT I\n", 1)]
    [InlineData("10 FOR I=1 TO 3:FOR J=1 TO 2:NEXT:NEXT\n", 2)]
    [InlineData("10 FOR I=1 TO 3\n20 IF I=2 THEN 40\n30 PRINT I\n40 NEXT I\n", 0)]   // a jump in the body
    [InlineData("5 GOTO 20\n10 FOR I=1 TO 3\n20 PRINT I\n30 NEXT I\n", 0)]           // a jump into the body
    [InlineData("10 FOR I=1 TO 3:GOSUB 40:NEXT:END\n40 RETURN\n", 0)]               // a GOSUB in the body
    [InlineData("10 FOR I=1 TO 3:IF I=2 THEN NEXT I\n20 PRINT I:NEXT I\n", 0)]       // a NEXT IF can skip
    [InlineData("10 FOR I=1 TO 3:FOR J=1 TO 3:IF J=2 THEN NEXT J\n20 NEXT I\n", 0)]  // an inner NEXT IF can skip
    [InlineData("10 FOR I=1 TO 2:FOR I=5 TO 6:NEXT I:NEXT I\n", 1)]                  // only the inner one
    [InlineData("10 DIM A(3):FOR A(1)=1 TO 3:NEXT\n", 0)]                            // an array element counts
    public void OnlyLoopsEnteredByFORAndLeftByNEXTAreStatic(string source, int loops)
    {
        Assert.Contains($" {loops} static FOR loops", Report(BasicCompiler.Compile(source, "l.bas")));
    }

    [Fact]
    public void ThePeepholeDropsOrAWhereCarryIsAlreadyClear()
    {
        BasicCompilation optimised = BasicCompiler.Compile("10 K=K+1\n", "p.bas");
        Assert.Contains(" 1 peephole changes", Report(optimised));
        string[] lines = optimised.Listing.Split('\n');
        int adc = Array.FindIndex(lines, l => l.Contains("ADC HL,DE", StringComparison.Ordinal));
        Assert.Contains("LD DE,0001h", lines[adc - 1]);
        Assert.Contains("JP C,", lines[adc - 2]);
        Assert.Equal(BasicRun.Compiled(BasicCompiler.Compile("10 K=K+1\n20 PRINT K\n", "p.bas", Plain)),
            BasicRun.Compiled(BasicCompiler.Compile("10 K=K+1\n20 PRINT K\n", "p.bas")));
    }

    [Fact]
    public void TheEmittersCleanUpChangesOnlyTheLastInstructionsAndNeverCrossesALabel()
    {
        var code = new Z80Emitter(0x1000) { Peephole = true };
        code.A("CALL far", "RET");                     // becomes JP far
        code.A("JP next", "next:");                    // the jump goes
        code.A("CALL far", "kept:", "RET");             // a label between: unchanged
        code.A("JP C,next", "LD DE,1", "OR A", "ADC HL,DE");
        code.A("JP PE,next", "OR A", "SBC HL,DE");    // carry not known: unchanged
        code.Label("far");
        code.Ret();
        Assert.Equal(3, code.PeepholeChanges);
        byte[] image = code.Link();
        Assert.Equal(
            [0xc3, 0x15, 0x10, 0xcd, 0x15, 0x10, 0xc9, 0xda, 0x03, 0x10, 0x11, 0x01, 0x00, 0xed, 0x5a, 0xea, 0x03, 0x10, 0xb7, 0xed, 0x52, 0xc9],
            image);
        Assert.Equal(0x1015, code.Labels["far"]);
        Assert.Equal(0x1003, code.Labels["next"]);
    }

    private static string Report(BasicCompilation compilation)
    {
        Assert.True(compilation.Success, string.Join("\n", compilation.Diagnostics));
        return compilation.Diagnostics.Last(d => d.Message.StartsWith("Size:", StringComparison.Ordinal)).Message;
    }
}
