using System.IO.Pipelines;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;
using YATE.Automation;
using YATE.Automation.Building;
using YATE.Automation.Mcp;
using YATE.Ide.Plugin.Sjasmplus;

namespace YATE.Tests;

/// <summary>The MCP server as a client sees it, through the real protocol.</summary>
public sealed partial class McpTests : IAsyncLifetime
{
    private readonly TemporaryFolder _folder = new();
    private readonly Pipe _toServer = new();
    private readonly Pipe _toClient = new();
    private TvcTools _tools = null!;
    private Task _server = null!;
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        var settings = new Dictionary<string, string>
        {
            [SjasmplusPlugin.ExecutablePathSetting] = SjasmplusFactAttribute.Executable ?? "sjasmplus"
        };
        _tools = new TvcTools(
            new Workspace([_folder.Path]), new SjasmplusPlugin().ProjectTypes, new BuildOptions { PluginSettings = settings });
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
    public async Task AllToolsAreOffered()
    {
        IList<McpClientTool> tools = await _client.ListToolsAsync();

        Assert.Equal(
            [
                "audio", "breakpoints", "build", "disassemble", "guide", "io_state", "joystick", "load_program", "machine", "memory",
                "press_keys", "registers", "run", "screen_text", "screenshot", "step", "symbols", "trace", "type_text"
            ],
            tools.Select(tool => tool.Name).Order());
        Assert.All(tools, tool => Assert.NotEmpty(tool.Description));
        Assert.DoesNotContain("cancellationToken", string.Concat(tools.Select(tool => tool.JsonSchema.ToString())));
        Assert.Contains("load_program", _client.ServerInstructions);
    }

    [Fact]
    public async Task GuideIsATool_AndAResource()
    {
        string contents = await Text("guide");
        Assert.Contains("Quick Start", contents);
        Assert.Contains("TONE_SET", await Text("guide", ("search", "TONE_SET")));
        Assert.Contains("2. 1.A Quick Start", contents); // the server's instructions send the model there
        Assert.Contains("RST 30h", await Text("guide", ("chapter", 2)));

        ReadResourceResult resource = await _client.ReadResourceAsync("yate://guide");
        Assert.Contains("RST 30h", Assert.IsType<TextResourceContents>(Assert.Single(resource.Contents)).Text);
    }

    [Theory]
    [InlineData("machine", "action", "explode", "Unknown action")]
    [InlineData("run", "until", "no_such_symbol", "is not an address")]
    [InlineData("build", "path", "../outside.asm", "outside the folders")]
    [InlineData("build", "path", "missing.asm", "There is no file")]
    [InlineData("load_program", "path", "missing.cas", "missing.cas")]
    [InlineData("load_program", "path", "demo.asm", "Use build first")]
    [InlineData("screenshot", "path", "program.asm", "must be a .png")]
    [InlineData("type_text", "text", "€", "cannot type")]
    [InlineData("registers", "set", "HL", "not of the form")]
    public async Task MistakesAreExplained(string tool, string parameter, string value, string message)
    {
        CallToolResult result = await Call(tool, (parameter, value));

        Assert.True(result.IsError);
        string text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.Contains(message, text);
    }

    [Fact]
    public async Task TypingRunsBasic()
    {
        await Text("type_text", ("text", "PRINT 6*7\n"));

        Assert.Contains(" 42", await Text("screen_text"));
        await Text("press_keys", ("keys", new[] { "Shift+A", "b", "Return" }));
        Assert.Contains("\nAb", await Text("screen_text"));
    }

    [Fact]
    public async Task MemoryRegistersAndWatchpoints()
    {
        // LD HL,8000h; LD (HL),41h; RET
        await Text("memory", ("action", "write"), ("address", "1A00"), ("data", "21 00 80 36 41 C9"));
        Assert.Contains("21 00 80 36 41 C9", await Text("memory", ("action", "read"), ("address", "U0:1A00"), ("length", 16)));
        Assert.Equal("Found at 1A03.", await Text("memory", ("action", "search"), ("address", "1A00"), ("length", 100), ("data", "36 41")));
        Assert.Contains("LD (HL),$41", await Text("disassemble", ("address", "1A00"), ("count", 3)));

        await Text("breakpoints", ("action", "add"), ("kind", "memory_write"), ("address", "8000"));
        await Text("trace", ("record", 100));
        await Text("type_text", ("text", "PRINT USR(6656)\n"), ("frames", 0));
        string stop = await Text("run");

        Assert.Contains("The instruction at 1A03 wrote 41 at 8000", stop);
        Assert.Contains("PC=1A05", stop);
        Assert.Contains("HL=8000", await Text("trace", ("count", 1)));
        Assert.Contains("BC=1234", await Text("registers", ("set", "BC=1234 A=7F")));
        Assert.Contains("AF=7F", await Text("registers"));
        await Text("registers", ("set", "HL=1A00"));
        Assert.Equal(
            await Text("memory", ("action", "read"), ("address", "1A00")),
            await Text("memory", ("action", "read"), ("address", "HL")));
        Assert.Contains("1 hits", await Text("breakpoints"));
        Assert.Equal("There are no breakpoints.", await Text("breakpoints", ("action", "remove"), ("id", 1)));
    }

    [Fact]
    public async Task IoStateShowsPagingAndPorts()
    {
        // DI, because the interrupt handler writes the border; LD A,50h; LD (3),A; OUT (2),A; LD A,0Ah; OUT (0),A; JR self
        await Text("memory", ("action", "write"), ("address", "1A00"), ("data", "F3 3E 50 32 03 00 D3 02 3E 0A D3 00 18 FE"));
        await Text("type_text", ("text", "PRINT USR(6656)\n"));

        string state = await Text("io_state");

        Assert.Contains("8000 VID", state);
        Assert.Contains("00=0A 02=50", state);
        Assert.Contains("Border: dark magenta", state);
    }

    [Fact]
    public async Task LogBreakpointReportsWithoutStopping()
    {
        await Text("memory", ("action", "write"), ("address", "1A00"), ("data", "06 03 10 FE C9")); // LD B,3; DJNZ self; RET
        await Text("breakpoints", ("action", "add"), ("address", "1A02"), ("log", "b is {B:d}"));

        string stop = await Text("type_text", ("text", "PRINT USR(6656)\n"));

        Assert.Contains("Log:\nb is 3\nb is 2\nb is 1", stop);
        Assert.StartsWith("Time limit reached", stop);
    }

    [Fact]
    public async Task ParallelCallsWaitForEachOther()
    {
        string[] reports = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Text("run", ("frames", 10))));

        // A call that did not have the machine for itself would count frames of the others too.
        Assert.All(reports, report => Assert.Contains("(10.0 frames)", report));
        Assert.Contains("ok", await Text("screen_text"));
    }

    /// <summary>What phase 3 is for: write, fix a compile error, find a bug, check the picture and the melody.</summary>
    [SjasmplusFact]
    public async Task ModelCanWriteDebugAndCheckAProgram()
    {
        const string Source =
            """
                ORG 1A00h
            start:
                LD A,50h        ; video memory at 8000h
                LD (0003h),A
                OUT (02h),A
                LD HL,8000h + 100*64
                LD B,64
            fill:
                LD (HL),0FFh
                INC L           ; bug: the line does not end in this page
                DJNZ fill
                LD A,70h
                LD (0003h),A
                OUT (02h),A
                LD HL,notes
            play:
                LD E,(HL)
                INC HL
                LD D,(HL)
                INC HL
                LD A,D
                OR E
                RET Z
                PUSH HL
                LD BC,0A0Fh
                RST 30h
                DB 33h
                LD B,12
            wait:
                HALT
                DJNZ wait
                POP HL
                JR play
            notes: DW 4096-746, 4096-592, 4096-498, 0
            """;

        // Line 99 crosses a page, so a program that starts there shows the bug.
        string planted = Source.Replace("100*64", "99*64 + 32").Replace("\r\n", "\n");
        string failed = await Text("build", ("path", "demo.asm"), ("source", planted.Replace("DJNZ fill", "DJNZ fil")));
        Assert.Matches(@"demo\.asm\(11\): error: .*fil", failed);
        Assert.Contains("There is no successful build", ErrorText(await Call("load_program")));

        Assert.Contains("1A00-", await Text("build", ("path", "demo.asm"), ("source", planted)));
        Assert.Contains("Address reached", await Text("load_program"));
        await Text("screenshot");
        await Text("breakpoints", ("action", "add"), ("address", "demo.asm:11"), ("condition", "L == 0"));
        string stop = await Text("run");
        Assert.Contains("Stopped by breakpoint 1", stop);
        Assert.Contains("demo.asm:11  DJNZ fill", stop);
        Assert.Contains("HL=9800", stop); // it should have gone on to 9900

        await Text("breakpoints", ("action", "clear"));
        string repaired = planted.Replace("INC L ", "INC HL");
        await Text("build", ("path", "demo.asm"), ("source", repaired));
        await Text("load_program");
        await Text("run", ("until", "play"));
        CallToolResult picture = await Call("screenshot", ("path", "shots/demo.png"));
        Assert.Equal("image/png", picture.Content.OfType<ImageContentBlock>().Single().MimeType);
        Assert.True(new FileInfo(Path.Combine(_folder.Path, "shots", "demo.png")).Length > 100);
        string bytes = await Text("memory", ("action", "read"), ("address", $"VID0:{99 * 64 + 32:X4}"), ("length", 64));
        Assert.Equal(64, Regex.Count(bytes, @"\bFF\b"));

        await Text("run", ("frames", 60));
        CallToolResult audio = await Call("audio", ("registers", true), ("spectrogram", true), ("wav", true));
        string melody = audio.Content.OfType<TextContentBlock>().First().Text;
        Assert.Equal(["C4", "E4", "G4"], NoteRegex().Matches(melody).Select(match => match.Groups[1].Value));
        Assert.Contains("tone on, pitch D16", string.Concat(audio.Content.OfType<TextContentBlock>().Select(block => block.Text)));
        Assert.Single(audio.Content.OfType<ImageContentBlock>());
        Assert.Single(audio.Content.OfType<AudioContentBlock>());
    }

    [SjasmplusFact]
    public async Task StepsFollowTheSource()
    {
        await Text("build", ("path", "step.asm"), ("source", " ORG 1A00h\nmain:\n CALL sub\n LD A,B\n RET\nsub:\n LD B,2\n.l: DJNZ .l\n RET\n"));
        await Text("load_program");

        Assert.Contains("step.asm:7", await Text("step", ("line", true)));
        Assert.Contains("step.asm:8", await Text("step", ("line", true)));
        Assert.Contains("step.asm:9", await Text("step", ("line", true)));
        Assert.Contains("step.asm:4", await Text("step", ("kind", "out")));

        await Text("load_program");
        Assert.Contains("step.asm:4", await Text("step", ("kind", "over"), ("line", true)));

        await Text("build", ("path", "rom.asm"), ("source", " ORG 1A00h\n RST 30h\n DB 05h\n LD A,1\n RET\n"));
        await Text("load_program");
        Assert.Contains("rom.asm:4", await Text("step", ("line", true))); // through the ROM, which has no source

        await Text("build", ("path", "step.asm"));
        await Text("load_program");
        Assert.Contains("sub.l = 1A07", await Text("symbols", ("filter", "sub")));
        Assert.Contains("main:", await Text("disassemble", ("address", "main"), ("count", 1)));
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

    [GeneratedRegex(@" s  ([A-G]#?\d) ")]
    private static partial Regex NoteRegex();
}
