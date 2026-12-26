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
                "audio", "basic_variables", "breakpoints", "build", "disassemble", "go_back", "guide", "io_state", "joystick", "load_program", "machine", "memory",
                "memory_picture", "port_log", "press_keys", "profile", "registers", "run", "screen_text", "screenshot", "state", "step", "symbols", "tape", "trace", "type_text", "video"
            ],
            tools.Select(tool => tool.Name).Order());
        Assert.All(tools, tool => Assert.NotEmpty(tool.Description));
        Assert.DoesNotContain("cancellationToken", string.Concat(tools.Select(tool => tool.JsonSchema.ToString())));
        Assert.Contains("load_program", _client.ServerInstructions);
    }

    [Fact]
    public async Task GoingBack_FindsTheLastWrite_AndForwardAgain()
    {
        // 6000: LD HL,7000h / loop: INC (HL) / JR loop
        await Text("memory", ("action", "write"), ("address", "6000"), ("data", "21 00 70 34 18 FD"));
        await Text("registers", ("set", "PC=6000"));
        await Text("run", ("frames", 10));
        string value = await Text("memory", ("action", "read"), ("address", "7000"), ("length", 1));
        await Text("breakpoints", ("action", "add"), ("kind", "memory_write"), ("address", "7000"));

        string back = await Text("go_back", ("to", "breakpoint"));
        Assert.Contains($"wrote {value.Split("  ")[1].Trim()} at 7000", back);
        Assert.Contains("Went back", back);
        Assert.Contains("Went back 3124", await Text("go_back", ("to", "frames"), ("count", 5)));
        Assert.Contains("Ran ", await Text("go_back", ("to", "end")));
        Assert.Equal(value, await Text("memory", ("action", "read"), ("address", "7000"), ("length", 1)));
        await Text("go_back", ("to", "frames"), ("count", 3000));
        Assert.Contains("At the start of the history", await Text("go_back"));
    }

    [Fact]
    public async Task States_AreSavedAndLoaded_InTheFolder()
    {
        await Text("memory", ("action", "write"), ("address", "7000"), ("data", "12 34"));
        await Text("state", ("action", "save"), ("path", "a.tvcstate"));
        await Text("memory", ("action", "write"), ("address", "7000"), ("data", "00 00"));
        Assert.Contains("loaded", await Text("state", ("action", "load"), ("path", "a.tvcstate")));
        Assert.Contains("12 34", await Text("memory", ("action", "read"), ("address", "7000"), ("length", 2)));

        await Text("machine", ("action", "power_on"), ("rom", "1.2"));
        Assert.Contains("ROM", ErrorText(await Call("state", ("action", "load"), ("path", "a.tvcstate"))));
        Assert.Contains(".tvcstate", ErrorText(await Call("state", ("action", "save"), ("path", "a.asm"))));
        Assert.Contains("outside the folders", ErrorText(await Call("state", ("action", "save"), ("path", "../a.tvcstate"))));
    }

    [Fact]
    public async Task Profile_ShowsTheSlowestPlaces()
    {
        await Text("memory", ("action", "write"), ("address", "6000"), ("data", "F3 06 00 10 FE 18 FA"));
        await Text("registers", ("set", "PC=6000"));
        await Text("profile", ("action", "start"));
        await Text("run", ("frames", 10));
        await Text("profile", ("action", "stop"));
        string[] report = (await Text("profile", ("by", "instruction"), ("count", 2))).Split('\n');

        Assert.Equal(4, report.Length);
        Assert.Matches(@"^\s+99\.\d%.*U1:2003", report[2]);
    }

    [Fact]
    public async Task Profile_ShowsCallsAndBasicLinesAndSavesATable()
    {
        // 6000: DI / CALL 6010 / JR 6001; 6010: LD B,0 / DJNZ $ / RET
        await Text("memory", ("action", "write"), ("address", "6000"), ("data", "F3 CD 10 60 18 FB"));
        await Text("memory", ("action", "write"), ("address", "6010"), ("data", "06 00 10 FE C9"));
        await Text("registers", ("set", "PC=6000"));
        await Text("profile", ("action", "start"));
        await Text("run", ("frames", 10));

        string report = await Text("profile", ("order", "total"), ("path", "times.csv"));
        Assert.Contains("U1:2010", report);
        Assert.StartsWith("name,address,", File.ReadAllText(Path.Combine(_folder.Path, "times.csv")));
        string calls = await Text("profile", ("action", "calls"), ("routine", "U1:2010"));
        Assert.Contains("of 3340 T on average, 3340 to 3340", calls);
        Assert.Matches(@"No line of a BASIC program|BASIC 1\.2 only", await Text("profile", ("by", "basic")));
        Assert.True((await _client.CallToolAsync("profile", new Dictionary<string, object?> { ["action"] = "calls" })).IsError);
    }

    [Fact]
    public async Task PortLog_ShowsWhatTheProgramWrites()
    {
        // 6000: DI / LD A,0Ch / OUT (70h),A / LD A,3 / OUT (71h),A / IN A,(58h) / JR $
        await Text("memory", ("action", "write"), ("address", "6000"), ("data", "F3 3E 0C D3 70 3E 03 D3 71 DB 58 18 FE"));
        await Text("registers", ("set", "PC=6000"));
        await Text("port_log", ("action", "start"));
        await Text("run", ("frames", 2));
        await Text("port_log", ("action", "stop"));

        string[] report = (await Text("port_log")).Split('\n');
        Assert.Equal(4, report.Length);
        Assert.Matches(@"U1:2003.* OUT 70 = 0C  6845: select R12, start address high$", report[1]);
        Assert.Matches(@"U1:2007.* OUT 71 = 03  6845: R12, start address high$", report[2]);
        Assert.Matches(@"U1:2009.* IN 58 = FF  keyboard columns$", report[3]);
        Assert.Equal(2, (await Text("port_log", ("access", "read"))).Split('\n').Length);
        Assert.Contains("No access", await Text("port_log", ("ports", "!58 !70-71")));
    }

    [Fact]
    public async Task MemoryPicture_ShowsSpritesAndPages()
    {
        await Text("memory", ("action", "write"), ("address", "7000"), ("data", "81 42 24 18"));
        CallToolResult sprite = await Call("memory_picture", ("address", "7000"), ("width", 1), ("lines", 4), ("colors", 2), ("grey", true));
        Assert.StartsWith("7000, 1 bytes per line, 4 lines, 2 colours, enlarged 8 times. On the screen: VID0:0000.", Describe(sprite));
        Assert.Equal("image/png", sprite.Content.OfType<ImageContentBlock>().Single().MimeType);
        Assert.StartsWith("VID0:0000, 64 bytes per line, 240 lines", Describe(await Call("memory_picture")));
        Assert.True((await Call("memory_picture", ("colors", 3))).IsError);

        static string Describe(CallToolResult result) => result.Content.OfType<TextContentBlock>().First().Text;
    }

    [Fact]
    public async Task Tapes_AreRecordedAndLoaded()
    {
        await Text("type_text", ("text", "10 PRINT 6*7\n"));
        await Text("tape", ("action", "record"));
        await Text("type_text", ("text", "SAVE \"A\"\n"), ("frames", 700));
        await Text("tape", ("action", "save"), ("path", "a.wav"));
        await Text("machine", ("action", "power_on"));
        Assert.Contains("PLAY is pressed", await Text("tape", ("action", "insert"), ("path", "a.wav")));
        await Text("type_text", ("text", "LOAD\n"), ("frames", 700));
        await Text("type_text", ("text", "RUN\n"), ("frames", 50));

        Assert.Contains("42", await Text("screen_text"));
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
    public async Task TraceBreakpointsReportAndConditionsAndIgnoresChange()
    {
        await Text("memory", ("action", "write"), ("address", "1A00"), ("data", "06 03 10 FE C9")); // LD B,3; DJNZ self; RET
        Assert.Contains("1: Execute 1A02, 0 hits, trace", await Text("breakpoints", ("action", "add"), ("address", "1A02"), ("trace", true)));
        string stop = await Text("type_text", ("text", "PRINT USR(6656)\n"));
        Assert.Contains("Log:\n#1 exec 1A02, clock ", stop);
        Assert.Equal(3, stop.Split('\n').Count(line => line.StartsWith("#1 exec 1A02", StringComparison.Ordinal)));

        Assert.Contains("1: Execute 1A02 if B == 1", await Text("breakpoints", ("action", "condition"), ("id", 1), ("condition", "B == 1")));
        Assert.Contains("passes over the next 4", await Text("breakpoints", ("action", "ignore"), ("id", 1), ("ignore", 4)));
        Assert.Contains("There is no breakpoint 9", ErrorText(await Call("breakpoints", ("action", "ignore"), ("id", 9), ("ignore", 1))));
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

    [Fact]
    public async Task A_program_built_elsewhere_is_debugged_by_its_C_lines()
    {
        // A loop as a C compiler might make it, with its NoICE file: line 3 at 6000h, line 4 at 6005h, line 5 at 6006h.
        File.WriteAllBytes(Path.Combine(_folder.Path, "prog.bin"), [0x3e, 0x41, 0x32, 0x2a, 0x60, 0x3c, 0x18, 0xf8]);
        File.WriteAllText(Path.Combine(_folder.Path, "prog.c"), "void main(void) {\n  for (;;) {\n    value = 'A';\n    value++;\n  }\n}\n");
        File.WriteAllText(Path.Combine(_folder.Path, "prog.noi"),
            "DEF _main 0x6000\nDEF C$prog.c$3$0_0$1 0x6000\nDEF C$prog.c$4$0_0$1 0x6005\nDEF C$prog.c$5$0_0$1 0x6006\n");

        Assert.Contains("6000", await Text("load_program", ("path", "prog.bin"), ("address", "6000"), ("debug_info", "prog.noi")));
        Assert.Contains("prog.c:4", await Text("step", ("line", true)));
        Assert.Contains("prog.c:5", await Text("step", ("line", true)));
        Assert.Contains("_main", await Text("symbols"));
    }

    [Fact]
    public async Task A_WinTvc_snapshot_is_loaded_as_a_state()
    {
        using var other = new TvcMachine();
        other.PowerOn();
        other.Session.RunFrames(10);
        File.WriteAllBytes(Path.Combine(_folder.Path, "game.tvs"), WinTvcSnapshotTests.Write(other.Core));

        Assert.Contains("The state is loaded", await Text("state", ("action", "load"), ("path", "game.tvs")));
        Assert.Contains("bytes free", await Text("screen_text"));
    }

    [Fact]
    public async Task A_video_records_while_the_machine_runs()
    {
        Assert.Contains("Not recording", await Text("video"));
        Assert.Contains("Recording", await Text("video", ("action", "start"), ("path", "clip.mp4")));
        await Text("run", ("frames", 50));
        Assert.Contains("Recording", await Text("video"));
        Assert.Contains("1.0 s", await Text("video", ("action", "stop")));
        Assert.True(new FileInfo(Path.Combine(_folder.Path, "clip.mp4")).Length > 1000);
        Assert.Contains("Nothing is being recorded", ErrorText(await Call("video", ("action", "stop"))));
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
