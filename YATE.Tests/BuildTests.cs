using Xunit;
using YATE.Automation;
using YATE.Automation.Building;
using YATE.Ide.Contracts;
using YATE.Ide.Plugin.Sjasmplus;

namespace YATE.Tests;

/// <summary>Building without a window: the shared build steps and the sjasmplus plug-in.</summary>
public sealed class BuildTests : IDisposable
{
    /// <summary>ORG with and without code, code that is stored elsewhere (DISP), and an ORG backwards.</summary>
    private const string SegmentSource =
        """
            ORG 1A00h
        val equ 5
            MODULE m
        a:  ld a,val
        .x: djnz .x
            ret
            ENDMODULE
            ORG 2000h
            ORG 8000h
        b:  db 1,2,3
            DISP 4000h
        c:  nop
            ret
            ENT
        d:  nop
            ORG 1900h
        e:  db 9
        """;

    private readonly TemporaryFolder _folder = new();

    [Fact]
    public void SegmentsFollowOrgAndNotDisp()
    {
        const string Messages =
            """
            m.asm(8): warning[fileorg]: ORG does not pad output file to reach target address, bytes skipped: 1531
            m.asm(9): warning[fileorg]: ORG does not pad output file to reach target address, bytes skipped: 24576
            m.asm(16): warning[fileorg]: ORG does not pad output file to reach target address, bytes skipped: -26374
            """;
        string[] hex =
        [
            ":051A00003E0510FEC9C7", ":0380000001020377", ":0240000000C9F5", ":01800500007A", ":0119000009DD", ":00000001FF"
        ];

        IReadOnlyList<LoadSegment> segments = SjasmplusSegments.Parse(hex, Messages);

        AssertSegments(segments);
    }

    [Fact]
    public void SldLabelsHaveTheirFullNames()
    {
        string sld = _folder.Write("o.sld",
            """
            |SLD.data.version|1
            m.asm|2||0|-1|5|L|,val,,+equ,+used
            m.asm|3||0|-1|6656|L|m,,,+module
            m.asm|4||0|0|6656|L|m,a,
            m.asm|4||0|0|6656|T|
            m.asm|5||0|0|6658|L|m,a,x,+local,+used
            m.asm|7||0|-1|6661|L|m,,,+endmod
            """);

        SjasmplusDebugInfo info = SjasmplusSldParser.Parse(sld, _folder.Path);

        Assert.Equal(["m.a", "m.a.x", "val"], info.Symbols.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(6658, info.Symbols["m.a.x"]);
        Assert.True(((IDebugInfo)info).IsLabel("m.a"));
        Assert.False(((IDebugInfo)info).IsLabel("val"));
        Assert.True(info.TryGetLocation(6656, out string file, out int line));
        Assert.Equal((Path.Combine(_folder.Path, "m.asm"), 4), (file, line));
    }

    [Fact]
    public async Task OutputFilesAreWritten()
    {
        AsmProject project = CreateProject();
        project.OutputFormat = "cas";
        var toolchain = new FakeProjectType([new LoadSegment(0x1a00, [1, 2]), new LoadSegment(0x8000, [3])]);
        var reported = new List<Diagnostic>();

        BuildResult result = await BuildService.BuildAsync(project, toolchain, new BuildOptions(), reported.Add);

        Assert.True(result.Success);
        Assert.Equal("test — build OK (3 bytes @ $1A00)", result.Summary);
        Assert.Equal(["main.bin", "main.1A00.bin", "main.8000.bin", "main.cas"], result.OutputFiles.Select(Path.GetFileName));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(result.OutputFiles[0]));
        Assert.Equal([3], File.ReadAllBytes(result.OutputFiles[2]));
        Assert.Equal(result.Diagnostics, reported);
    }

    [Fact]
    public async Task CommandsNeedPermission()
    {
        AsmProject project = CreateProject();
        project.PreBuild.Add("echo x > before.txt");
        project.PostBuild.Add("echo x > after.txt");
        var type = new FakeProjectType([new LoadSegment(0x1a00, [1])]);

        BuildResult refused = await BuildService.BuildAsync(project, type, new BuildOptions());
        Assert.False(refused.Success);
        Assert.Null(type.Request);
        Assert.Empty(Directory.GetFiles(_folder.Path, "*.txt"));

        BuildResult allowed = await BuildService.BuildAsync(project, type, new BuildOptions { AllowCommands = true });
        Assert.True(allowed.Success);
        Assert.Equal(2, Directory.GetFiles(_folder.Path, "*.txt").Length);
    }

    [Fact]
    public async Task FailedCommandStopsTheBuild()
    {
        AsmProject project = CreateProject();
        project.PreBuild.Add("exit 3");
        var type = new FakeProjectType([]);

        BuildResult result = await BuildService.BuildAsync(project, type, new BuildOptions { AllowCommands = true });

        Assert.Equal("test — pre-build FAILED", result.Summary);
        Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("exit 3"));
        Assert.Null(type.Request);
    }

    [Fact]
    public async Task ProjectCannotChooseTheProgramToRunWithoutPermission()
    {
        AsmProject project = CreateProject();
        project.Settings["sjasmplus.path"] = "evil";
        project.Settings["sjasmplus.extraArgs"] = "evil";
        project.Settings["sjasmplus.loadAddress"] = "$2000";
        var type = new FakeProjectType([]);
        var user = new Dictionary<string, string> { ["sjasmplus.path"] = "good" };

        BuildResult result = await BuildService.BuildAsync(project, type, new BuildOptions { PluginSettings = user });
        Assert.Equal("good", type.Request!.Settings["sjasmplus.path"]);
        Assert.False(type.Request.Settings.ContainsKey("sjasmplus.extraArgs"));
        Assert.Equal("$2000", type.Request.Settings["sjasmplus.loadAddress"]);
        Assert.False(type.Request.AllowCommands);
        Assert.Equal(2, result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning));

        await BuildService.BuildAsync(project, type, new BuildOptions { PluginSettings = user, AllowCommands = true });
        Assert.Equal("evil", type.Request.Settings["sjasmplus.path"]);
    }

    [Fact]
    public async Task MissingAssemblerIsExplained()
    {
        string source = _folder.Write("a.asm", " nop\n");

        BuildResult result = await Build(source, "no-such-assembler");

        Assert.False(result.Success);
        Assert.Contains("Could not run sjasmplus", Assert.Single(result.Diagnostics).Message);
    }

    [SjasmplusFact]
    public async Task RealAssemblerGivesSegmentsLinesAndSymbols()
    {
        string source = _folder.Write(Path.Combine("sub folder", "m.asm"), SegmentSource);

        BuildResult result = await Build(source);

        Assert.True(result.Success);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        AssertSegments(result.Segments);
        Assert.Equal(0x1a02, result.DebugInfo!.Symbols["m.a.x"]);
        Assert.True(result.DebugInfo.TryGetLocation(0x1a02, out string file, out int line));
        Assert.Equal((source, 5), (file, line));
    }

    [SjasmplusFact]
    public async Task ErrorsHaveFileAndLine()
    {
        _folder.Write("part.asm", " nop\n ld q,1\n");
        string source = _folder.Write("a.asm", " org 1a00h\n include \"part.asm\"\n");

        BuildResult result = await Build(source);

        Assert.False(result.Success);
        Diagnostic error = result.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal((Path.Combine(_folder.Path, "part.asm"), 2), (error.File, error.Line));
    }

    [SjasmplusFact]
    public async Task SourceCannotStartProgramsOrWriteFiles()
    {
        string[] sources =
        [
            " SHELLEXEC \"cmd /c echo x > out.txt\"\n",
            " shellexec \"cmd /c echo x > out.txt\"\n",
            " UNDEFINE SHELLEXEC\n SHELLEXEC \"cmd /c echo x > out.txt\"\n",
            " undefine SHELLEXEC\n SHELLEXEC \"cmd /c echo x > out.txt\"\n",
            " DEFINE+ SHELLEXEC SHELLEXEC\n SHELLEXEC \"cmd /c echo x > out.txt\"\n",
            " DEFINE+ LUA LUA\n LUA\n os.execute(\"cmd /c echo x > out.txt\")\n ENDLUA\n",
            " LUA\n os.execute(\"cmd /c echo x > out.txt\")\n ENDLUA\n",
            " OUTPUT \"out.txt\"\n nop\n",
            " org 100h\n nop\n SAVEBIN \"out.txt\",100h,1\n",
        ];

        foreach (string text in sources)
        {
            await Build(_folder.Write("a.asm", text));
            Assert.False(File.Exists(Path.Combine(_folder.Path, "out.txt")), text);
        }

        BuildResult blocked = await Build(_folder.Write("a.asm", sources[0]));
        Assert.Contains(blocked.Diagnostics, d => d.Message.StartsWith("SHELLEXEC is blocked"));

        // The same source does it when it is allowed, so the test above means something.
        await Build(_folder.Write("a.asm", sources[0]), allowCommands: true);
        Assert.True(File.Exists(Path.Combine(_folder.Path, "out.txt")));
    }

    [Fact]
    public void WorkspaceKeepsToItsFolders()
    {
        string inside = Path.Combine(_folder.Path, "work");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(inside + "-other");
        var workspace = new Workspace([inside]);

        Assert.Equal(Path.Combine(inside, "a", "b.asm"), workspace.Resolve("a/b.asm"));
        Assert.Equal(inside, workspace.Resolve("."));
        foreach (string path in new[] { "../x.asm", inside + "-other/x.asm", Path.Combine(_folder.Path, "x.asm"), "a/../../x.asm" })
        {
            Assert.Throws<UnauthorizedAccessException>(() => workspace.Resolve(path));
        }

        Assert.Throws<DirectoryNotFoundException>(() => new Workspace([Path.Combine(_folder.Path, "missing")]));
        Assert.Throws<DirectoryNotFoundException>(() => new Workspace([]));
    }

    [Fact]
    public void WorkspaceFollowsLinks()
    {
        string inside = Directory.CreateDirectory(Path.Combine(_folder.Path, "work")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(_folder.Path, "outside")).FullName;
        string link = Path.Combine(inside, "link");
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no special rights, unlike a symbolic link.
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, outside]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
            process.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, outside);
        }

        Assert.True(Directory.Exists(link));
        Assert.Throws<UnauthorizedAccessException>(() => new Workspace([inside]).Resolve("link/x.asm"));
        Directory.Delete(link);
    }

    public void Dispose() => _folder.Dispose();

    private static void AssertSegments(IReadOnlyList<LoadSegment> segments)
    {
        Assert.Equal([0x1a00, 0x8000, 0x1900], segments.Select(segment => segment.LoadAddress));
        Assert.Equal(["3E0510FEC9", "01020300C900", "09"], segments.Select(segment => Convert.ToHexString(segment.Data)));
    }

    private static Task<BuildResult> Build(string source, string? assembler = null, bool allowCommands = false) =>
        BuildService.BuildAsync(
            ProjectFiles.Open(source),
            new SjasmplusPlugin().ProjectTypes[0],
            new BuildOptions
            {
                PluginSettings = new Dictionary<string, string>
                {
                    [SjasmplusPlugin.ExecutablePathSetting] = assembler ?? SjasmplusFactAttribute.Executable!
                },
                AllowCommands = allowCommands,
            });

    private AsmProject CreateProject() => new() { ProjectFilePath = Path.Combine(_folder.Path, "test.yateproj") };

    private sealed class FakeProjectType(IReadOnlyList<LoadSegment> segments) : IProjectType, IToolchain
    {
        public CompileRequest? Request { get; private set; }
        public string Id => "fake";
        public string DisplayName => "fake";
        public IToolchain Toolchain => this;
        public IReadOnlyList<BuildTarget> Targets => [];
        public string PrimaryLanguageId => "z80";
        public string DefaultMainFileName => "main.asm";

        public Task<CompileResult> CompileAsync(CompileRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;

            return Task.FromResult(new CompileResult { Success = true, Segments = segments });
        }
    }
}
