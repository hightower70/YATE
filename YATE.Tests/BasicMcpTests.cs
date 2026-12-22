using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;
using YATE.Automation;
using YATE.Automation.Building;
using YATE.Automation.Debugging;
using YATE.Automation.Mcp;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;
using YATE.Ide.Plugin.Sjasmplus;
using YATE.Ide.Plugin.TvcBasic;

namespace YATE.Tests;

/// <summary>
/// Phase 4 of BASIC_COMPILER_PLAN.md: a client of the MCP server compiles a <c>.bas</c>, fixes an error from the
/// diagnostics, stops on a BASIC line and reads the variables by name; and the saved debug information.
/// </summary>
public sealed class BasicMcpTests : IAsyncLifetime
{
    private const string Program =
        """
        10 A=0:N$=""
        20 FOR I=1 TO 5
        30 A=A+I:N$=N$&"X"
        40 NEXT I
        50 DIM T(3):T(2)=A*2
        60 PRINT A;N$
        70 LIST

        """;

    private readonly TemporaryFolder _folder = new();
    private readonly Pipe _toServer = new();
    private readonly Pipe _toClient = new();
    private TvcTools _tools = null!;
    private Task _server = null!;
    private McpClient _client = null!;

    private static IReadOnlyList<IProjectType> ProjectTypes => [.. new SjasmplusPlugin().ProjectTypes, .. new TvcBasicPlugin().ProjectTypes];

    public async Task InitializeAsync()
    {
        _tools = new TvcTools(new Workspace([_folder.Path]), ProjectTypes, new BuildOptions());
        _server = TvcMcpServer.RunAsync(new StreamServerTransport(_toServer.Reader.AsStream(), _toClient.Writer.AsStream(), "test"), _tools);
        _client = await McpClient.CreateAsync(new StreamClientTransport(_toServer.Writer.AsStream(), _toClient.Reader.AsStream()));
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _toServer.Writer.CompleteAsync();
        await _server.WaitAsync(TimeSpan.FromSeconds(10));
        _tools.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task AClientCompilesFixesStopsOnALineAndReadsVariables()
    {
        Assert.Contains("BASIC", _client.ServerInstructions);
        await Text("machine", ("action", "power_on"), ("rom", "1.2"));

        string failed = await Text("build", ("path", "prog.bas"), ("source", Program));
        Assert.Matches(@"prog\.bas\(7\): error: Line 70: LIST", failed);
        Assert.Contains("There is no successful build", ErrorText(await Call("load_program")));

        string built = await Text("build", ("path", "prog.bas"), ("source", Program.Replace("70 LIST", "70 END")));
        Assert.Contains("build OK", built);
        Assert.Contains("Variables: A N$ I T()", built);
        Assert.Matches(@"Lines \(BASIC line=address\): 10=[0-9A-F]{4} 20=", built);
        foreach (string output in new[] { "prog.cas", "prog.lst", "prog.bin", "prog" + BasicDebugInfo.FileEnding })
        {
            Assert.True(File.Exists(Path.Combine(_folder.Path, "build", output)), output);
        }

        Assert.Contains("Address reached", await Text("load_program"));
        await Text("breakpoints", ("action", "add"), ("address", "prog.bas:4"));
        string stop = await Text("run");
        Assert.Contains("Stopped by breakpoint 1", stop);
        Assert.Contains("prog.bas:4", stop);
        string first = await Text("basic_variables", ("names", "A, I N$ T(1)"));
        Assert.Contains("The compiled program is in line 40.", first);
        Assert.Contains("A = 1\n", first);
        Assert.Contains("I = 1\n", first);
        Assert.Contains("N$ = \"X\"", first);
        Assert.Contains("T(1) = T does not exist yet", first);
        Assert.Contains("Not made yet (DIM has not run): T()", await Text("basic_variables"));

        // NEXT goes back to the loop's code in the FOR line, which sets the line for errors again, then to line 30
        Assert.Contains("prog.bas:2", await Text("step", ("line", true)));
        Assert.Contains("prog.bas:3", await Text("step", ("line", true)));

        await Text("breakpoints", ("action", "clear"));
        await Text("breakpoints", ("action", "add"), ("address", "L60"));
        Assert.Contains("prog.bas:6", await Text("run"));
        string all = await Text("basic_variables");
        Assert.Contains("A = 15", all);
        Assert.Contains("N$ = \"XXXXX\"", all);
        Assert.Contains("T() = (3) 4 numbers", all);
        Assert.Contains("T(2) = 30", await Text("basic_variables", ("names", "T(2)")));

        // The symbols say what the BASIC names are
        Assert.Contains("N$ = ", await Text("symbols", ("filter", "N$")));
        Assert.Contains("BASIC string variable", await Text("symbols", ("filter", "N$")));
        Assert.Contains("BASIC line 60", await Text("symbols", ("filter", "L60")));
    }

    [Fact]
    public async Task TheTapeFileWithItsDebugFileCanBeDebuggedWithoutTheBuild()
    {
        await Text("machine", ("action", "power_on"), ("rom", "1.2"));
        await Text("build", ("path", "prog.bas"), ("source", Program.Replace("70 LIST", "70 END")));
        Assert.Contains("needs the ROM of BASIC 1.2", await CallWithRom22());

        await Text("machine", ("action", "power_on"), ("rom", "1.2"));
        await Text("load_program", ("path", "build/prog.cas"), ("start", false), ("debug_info", "build/prog" + BasicDebugInfo.FileEnding));
        await Text("breakpoints", ("action", "add"), ("address", "L60"));
        string typed = await Text("type_text", ("text", "RUN\n"));
        string ran = typed.Contains("prog.bas:6") ? typed : await Text("run", ("frames", 100));
        Assert.True(ran.Contains("prog.bas:6"), typed + "\n---\n" + ran);
        Assert.Contains("A = 15", await Text("basic_variables", ("names", "A")));

        async Task<string> CallWithRom22()
        {
            await Text("machine", ("action", "power_on"), ("rom", "2.2"));
            return ErrorText(await Call("load_program"));
        }
    }

    [Fact]
    public async Task TheBasicChapterOfTheGuideIsTheLast()
    {
        string contents = await Text("guide");
        Assert.Contains(". Compiling BASIC programs (", contents.Split('\n')[^1]);
        int last = contents.Split('\n').Length;
        Assert.Contains("basic_variables", await Text("guide", ("chapter", last)));
    }

    [Fact]
    public void TheSavedDebugInformationReadsBackTheSame()
    {
        string file = _folder.Write("prog.bas", Program.Replace("70 LIST", "70 END"));
        BasicCompilation compilation = BasicCompiler.Compile(File.ReadAllText(file), file);
        BasicDebugInfo saved = compilation.DebugInfo!;
        string path = Path.Combine(_folder.Path, "build", "prog" + BasicDebugInfo.FileEnding);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        saved.Save(path);

        IDebugInfo loaded = DebugFile.Load(path);
        BasicDebugInfo read = Assert.IsType<BasicDebugInfo>(loaded);
        Assert.Equal(Path.GetFullPath(file), read.File);
        Assert.Equal(saved.Symbols.OrderBy(s => s.Key), read.Symbols.OrderBy(s => s.Key));
        Assert.Equal(saved.Lines, read.Lines);
        Assert.Equal(saved.Variables, read.Variables);
        Assert.False(read.IsLabel("N$"));
        Assert.True(read.IsLabel("L30"));
        for (int line = 1; line <= 7; line++)
        {
            Assert.Equal(saved.TryGetAddress(file, line, out int a), read.TryGetAddress(file, line, out int b));
            Assert.Equal(a, b);
        }

        Assert.Equal("BASIC number array: pointer set by DIM", read.DescribeSymbol("T()"));
    }

    [Fact]
    public void WatchesReadCompiledArraysAndTheSymbolTableHasTheVariables()
    {
        string file = _folder.Write("prog.bas", Program.Replace("70 LIST", "70 END"));
        BasicCompilation compilation = BasicCompiler.Compile(File.ReadAllText(file), file);
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        machine.LoadProgram(compilation.Segments, compilation.DebugInfo);
        machine.StartProgram((ushort)compilation.EntryAddress);
        machine.Debugger.AddExecute(new TvcAddress((ushort)compilation.DebugInfo!.Symbols["L60"]));
        Assert.Equal(DebugStopReason.Breakpoint, machine.Session.RunFrames(100).Reason);

        Func<ushort, byte> peek = YATE.Core.Emulation.Basic.TvcBasicVariables.RamReader(machine.Core.Memory);
        var variables = compilation.DebugInfo.ReadVariables(peek);
        Assert.Equal("30", YATE.Core.Emulation.Basic.TvcBasicVariables.Evaluate(peek, variables, "T(2)"));
        Assert.Equal("index 4 is more than 3", YATE.Core.Emulation.Basic.TvcBasicVariables.Evaluate(peek, variables, "T(4)"));

        Symbol symbol = machine.Debugger.Symbols.Symbols.Single(s => s.Name == "A" && s.Source == ProgramDebugger.ProgramSymbols);
        Assert.Equal("BASIC number variable (6 bytes)", symbol.Comment);
        Assert.False(symbol.IsLabel);
    }

    private async Task<CallToolResult> Call(string tool, params (string Name, object Value)[] arguments) =>
        await _client.CallToolAsync(tool, arguments.ToDictionary(argument => argument.Name, argument => (object?)argument.Value));

    private async Task<string> Text(string tool, params (string Name, object Value)[] arguments)
    {
        CallToolResult result = await Call(tool, arguments);
        string text = string.Join('\n', result.Content.OfType<TextContentBlock>().Select(block => block.Text));
        Assert.False(result.IsError ?? false, text);

        return text.Replace("\r\n", "\n");
    }

    private static string ErrorText(CallToolResult result)
    {
        Assert.True(result.IsError);

        return result.Content.OfType<TextContentBlock>().Single().Text;
    }
}
