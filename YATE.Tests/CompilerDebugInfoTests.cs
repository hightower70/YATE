using Xunit;
using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Automation.Remote;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;

namespace YATE.Tests;

/// <summary>
/// Source lines and symbols from the debug files of C compilers. The samples are real output, as FreeTVC's tests keep it:
/// SDCC 4.2.0 with --debug on a main.c with twice() on lines 2-4 and main() from line 5, and z88dk 2.4 (z80asm -debug -m
/// on prog2.asm, zcc +z80 -debug -m on main.c).
/// </summary>
public sealed class CompilerDebugInfoTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("yate-debug-").FullName;

    private const string SdccNoi = """
DEF .__.ABS. 0x0
DEF l__CABS 0x0
DEF l__DABS 0x0
DEF l__GSFINAL 0x0
DEF l__GSINIT 0x0
DEF l__HOME 0x0
DEF l__INITIALIZED 0x0
DEF l__INITIALIZER 0x0
DEF s__CABS 0x0
DEF s__DABS 0x0
DEF l__DATA 0x1
DEF l__CODE 0x11
DEF s__CODE 0x8000
DEF s__DATA 0x9000
DEF s__GSFINAL 0x9001
DEF s__GSINIT 0x9001
DEF s__HOME 0x9001
DEF s__INITIALIZED 0x9001
DEF s__INITIALIZER 0x9001
DEF A$main$59 0x8000
DEF C$main.c$2$0_0$2 0x8000
DEF C$main.c$3$1_0$2 0x8000
DEF G$twice$0$0 0x8000
DEF _twice 0x8000
DEF A$main$67 0x8001
DEF C$main.c$4$1_0$2 0x8001
DEF XG$twice$0$0 0x8001
DEF A$main$81 0x8002
DEF C$main.c$5$1_0$5 0x8002
DEF C$main.c$7$3_0$6 0x8002
DEF G$main$0$0 0x8002
DEF _main 0x8002
DEF A$main$82 0x8005
DEF A$main$83 0x8008
DEF A$main$87 0x800B
DEF C$main.c$8$3_0$6 0x800B
DEF A$main$88 0x800E
DEF A$main$96 0x800F
DEF C$main.c$10$2_0$5 0x800F
DEF XG$main$0$0 0x800F
DEF Fmain$counter$0_0$0 0x9000
LOAD main.ihx
""";

    private const string SdccCdb = """
M:main
F:G$twice$0_0$0({2}DF,SC:U),C,0,0,0,0,0
S:Lmain.twice$x$1_0$0({1}SC:U),R,0,0,[c]
F:G$main$0_0$0({2}DF,SV:S),C,0,0,0,0,0
S:Fmain$counter$0_0$0({1}SC:U),E,0,0
S:G$twice$0_0$0({2}DF,SC:U),C,0,0
S:G$main$0_0$0({2}DF,SV:S),C,0,0
L:A$main$59:8000
L:C$main.c$2$0_0$2:8000
L:C$main.c$3$1_0$2:8000
L:G$twice$0$0:8000
L:A$main$67:8001
L:C$main.c$4$1_0$2:8001
L:XG$twice$0$0:8001
L:A$main$81:8002
L:C$main.c$5$1_0$5:8002
L:C$main.c$7$3_0$6:8002
L:G$main$0$0:8002
L:A$main$82:8005
L:A$main$83:8008
L:A$main$87:800B
L:C$main.c$8$3_0$6:800B
L:A$main$88:800E
L:A$main$96:800F
L:C$main.c$10$2_0$5:800F
L:XG$main$0$0:800F
L:Fmain$counter$0_0$0:9000
""";

    private const string SdccMap = """
ASxxxx Linker V03.00 + NoICE + sdld,  page 1.
Hexadecimal  [32-Bits]

Area                                    Addr        Size        Decimal Bytes (Attributes)
--------------------------------        ----        ----        ------- ----- ------------
.  .ABS.                            00000000    00000000 =           0. bytes (ABS,CON)

      Value  Global                              Global Defined In Module
      -----  --------------------------------   ------------------------
     00000000  .__.ABS.                           main
     00000000  l__CABS                         
     00000000  l__DABS                         
     00000000  l__GSFINAL                      
     00000000  l__GSINIT                       
     00000000  l__HOME                         
     00000000  l__INITIALIZED                  
     00000000  l__INITIALIZER                  
     00000000  s__CABS                         
     00000000  s__DABS                         
     00000001  l__DATA                         
     00000011  l__CODE                         
     00008000  s__CODE                         
     00009000  s__DATA                         
     00009001  s__GSFINAL                      
     00009001  s__GSINIT                       
     00009001  s__HOME                         
     00009001  s__INITIALIZED                  
     00009001  s__INITIALIZER                  

ASxxxx Linker V03.00 + NoICE + sdld,  page 2.
Hexadecimal  [32-Bits]

Area                                    Addr        Size        Decimal Bytes (Attributes)
--------------------------------        ----        ----        ------- ----- ------------
_CODE                               00008000    00000011 =          17. bytes (REL,CON)

      Value  Global                              Global Defined In Module
      -----  --------------------------------   ------------------------
     00008000  A$main$59                          main
     00008000  C$main.c$2$0_0$2                   main
     00008000  C$main.c$3$1_0$2                   main
     00008000  G$twice$0$0                        main
     00008000  _twice                             main
     00008001  A$main$67                          main
     00008001  C$main.c$4$1_0$2                   main
     00008001  XG$twice$0$0                       main
     00008002  A$main$81                          main
     00008002  C$main.c$5$1_0$5                   main
     00008002  C$main.c$7$3_0$6                   main
     00008002  G$main$0$0                         main
     00008002  _main                              main
     00008005  A$main$82                          main
     00008008  A$main$83                          main
     0000800B  A$main$87                          main
     0000800B  C$main.c$8$3_0$6                   main
     0000800E  A$main$88                          main
     0000800F  A$main$96                          main
     0000800F  C$main.c$10$2_0$5                  main
     0000800F  XG$main$0$0                        main
ASxxxx Linker V03.00 + NoICE + sdld,  page 3.
Hexadecimal  [32-Bits]

Area                                    Addr        Size        Decimal Bytes (Attributes)
--------------------------------        ----        ----        ------- ----- ------------
_DATA                               00009000    00000001 =           1. bytes (REL,CON)

      Value  Global                              Global Defined In Module
      -----  --------------------------------   ------------------------
     00009000  Fmain$counter$0_0$0                main

ASxxxx Linker V03.00 + NoICE + sdld,  page 4.

Files Linked                              [ module(s) ]

main.rel                                  [ main ]

ASxxxx Linker V03.00 + NoICE + sdld,  page 5.

User Base Address Definitions

_CODE = 0x8000
_DATA = 0x9000


""";

    private const string Z88dkAsm = """
__ASM_LINE_2_prog2_2easm        = $8000 ; addr, local, , prog2, , prog2.asm:2
__ASM_LINE_5_prog2_2easm        = $8005 ; addr, local, , prog2, , prog2.asm:5
__ASM_LINE_7_prog2_2easm        = $8007 ; addr, local, , prog2, , prog2.asm:7
__head                          = $8000 ; const, public, def, , ,
__size                          = $0009 ; const, public, def, , ,
__tail                          = $8009 ; const, public, def, , ,
helper                          = $8007 ; addr, local, , prog2, , prog2.asm:7
loop                            = $8005 ; addr, local, , prog2, , prog2.asm:5
start                           = $8000 ; addr, local, , prog2, , prog2.asm:2
""";

    private const string Z88dkC = """
CLIB_64BIT_FLOATS               = $0000 ; const, public, , z80_crt0, , Z:/opt/z88dk/lib/config/../../lib/crt/classic/crt_rules.inc:223
CLIB_DEFAULT_SCREEN_MODE        = $FFFFFFFF ; const, public, , z80_crt0, , Z:/opt/z88dk/lib/config/../../lib/crt/classic/crt_rules.inc:231
__CDBINFO__F_3aG_24main_24_30_5f_30_24_31_28_7b_30_7dDF_2cDV_29_2cC_2c_30_2c_30_2c_30_2c_30_2c_30 = $0001 ; const, public, , main_c, code_compiler, main.c::main::3::4:9
__C_LINE_0_main_2ec             = $0050 ; addr, local, , main_c, , main.c:0
__C_LINE_1_main_2ec             = $0050 ; addr, local, , main_c, , main.c:1
__C_LINE_2_C_3a_5cusers_5cdey_5cTemp_5czcc6974_2ei = $0050 ; addr, local, , main_c, , C:\users\dey\Temp\zcc6974.i:2
__C_LINE_2_main_2ec             = $0050 ; addr, local, , main_c, , main.c:2
__C_LINE_2_main_2ec_3a_3atwice_3a_3a0_3a_3a0 = $008B ; addr, local, , main_c, code_compiler, main.c::twice::0::0:2
__C_LINE_3_main_2ec_3a_3atwice_3a_3a1_3a_3a1 = $008E ; addr, local, , main_c, code_compiler, main.c::twice::1::1:3
__C_LINE_5_main_2ec_3a_3amain_3a_3a0_3a_3a2 = $00A3 ; addr, local, , main_c, code_compiler, main.c::main::0::2:5
__C_LINE_5_main_2ec_3a_3atwice_3a_3a0_3a_3a1 = $00A3 ; addr, local, , main_c, code_compiler, main.c::twice::0::1:5
__C_LINE_6_main_2ec_3a_3amain_3a_3a1_3a_3a3 = $00A6 ; addr, local, , main_c, code_compiler, main.c::main::1::3:6
__C_LINE_7_main_2ec_3a_3amain_3a_3a3_3a_3a4 = $00A6 ; addr, local, , main_c, code_compiler, main.c::main::3::4:7
__C_LINE_8_main_2ec_3a_3amain_3a_3a3_3a_3a4 = $00A6 ; addr, local, , main_c, code_compiler, main.c::main::3::4:8
__C_LINE_9_main_2ec_3a_3amain_3a_3a3_3a_3a4 = $00BE ; addr, local, , main_c, code_compiler, main.c::main::3::4:9
_counter                        = $012B ; addr, local, , main_c, bss_compiler, main.c::main::3::4:9
_main                           = $00A3 ; addr, public, , main_c, code_compiler, main.c::main::0::2:5
_twice                          = $008B ; addr, public, , main_c, code_compiler, main.c::twice::0::0:2
""";

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private IDebugInfo Load(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text.Replace("\n", Environment.NewLine));
        return DebugFile.Load(path);
    }

    private string At(IDebugInfo info, int address) =>
        info.TryGetLocation(address, out string file, out int line) ? $"{Path.GetRelativePath(_folder, file)}:{line}" : "-";

    [Theory]
    [InlineData("main.noi", "SDCC NoICE")]
    [InlineData("main.cdb", "SDCC CDB")]
    [InlineData("main.map", "SDCC map")]
    public void SDCC_files_give_C_lines_and_symbols(string name, string format)
    {
        string text = name switch { "main.noi" => SdccNoi, "main.cdb" => SdccCdb, _ => SdccMap };
        var info = (CompilerDebugInfo)Load(name, text);
        Assert.Equal(format, info.Format);

        // twice() is `return x + x` and its closing brace; main()'s first code is on line 7.
        Assert.Equal("main.c:3", At(info, 0x8000));
        Assert.Equal("main.c:4", At(info, 0x8001));
        Assert.Equal("main.c:7", At(info, 0x8002));
        Assert.Equal("main.c:7", At(info, 0x8005)); // a line lasts until the next mark
        Assert.Equal("main.c:8", At(info, 0x800e));
        Assert.Equal("main.c:10", At(info, 0x800f));
        Assert.Equal("-", At(info, 0x7fff));
        Assert.Equal("-", At(info, 0x8200)); // at most 256 bytes after the last mark

        Assert.True(info.TryGetAddress(Path.Combine(_folder, "main.c"), 8, out int address));
        Assert.Equal(0x800b, address);
        Assert.True(info.TryGetAddress(Path.Combine(_folder, "main.c"), 5, out address));
        Assert.Equal(0x8002, address);
        Assert.False(info.TryGetAddress(Path.Combine(_folder, "main.c"), 6, out _));

        Assert.Equal(0x8002, info.Symbols["main"]);
        Assert.Equal(0x8000, info.Symbols["twice"]);
        Assert.Equal(0x9000, info.Symbols["counter"]);
        Assert.DoesNotContain(info.Symbols.Keys, symbol => symbol.StartsWith("s__") || symbol.StartsWith("l__") || symbol.Contains('$'));
        if (name != "main.cdb")
        {
            Assert.Equal(0x8000, info.Symbols["_twice"]);
        }
    }

    [Fact]
    public void Without_C_lines_the_generated_assembly_is_used()
    {
        // Only the A$ marks of the NoICE file: lines of main.asm.
        string asmOnly = string.Join("\n", SdccNoi.Split('\n').Where(line => !line.Contains("C$")));
        IDebugInfo info = Load("asm.noi", asmOnly);
        Assert.Equal("main.asm:82", At(info, 0x8005));
        Assert.Equal("main.asm:88", At(info, 0x800e));
    }

    [Fact]
    public void Z88dk_maps_give_C_and_assembly_lines()
    {
        IDebugInfo asm = Load("prog2.map", Z88dkAsm);
        Assert.Equal("prog2.asm:2", At(asm, 0x8000));
        Assert.Equal("prog2.asm:2", At(asm, 0x8004));
        Assert.Equal("prog2.asm:5", At(asm, 0x8005));
        Assert.Equal("prog2.asm:7", At(asm, 0x8007));
        Assert.Equal(0x8005, asm.Symbols["loop"]);
        Assert.True(asm.IsLabel("helper"));
        Assert.False(asm.IsLabel("__size"));

        IDebugInfo c = Load("main.map", Z88dkC);
        Assert.Equal("main.c:2", At(c, 0x008b));
        Assert.Equal("main.c:3", At(c, 0x008e));
        Assert.Equal("main.c:5", At(c, 0x00a3)); // twice's brace and main's line 5 are both there
        Assert.Equal("main.c:8", At(c, 0x00a6)); // three lines start there: the last written wins
        Assert.Equal("main.c:9", At(c, 0x00be));
        Assert.Equal("-", At(c, 0x0050)); // the preprocessor's marks have no section
        Assert.Equal(0x00a3, c.Symbols["_main"]);
        Assert.Equal(0x012b, c.Symbols["_counter"]);
        Assert.DoesNotContain(c.Symbols.Keys, symbol => symbol.StartsWith("__CDBINFO__") || symbol.StartsWith("__C_LINE_"));
        Assert.DoesNotContain("CLIB_DEFAULT_SCREEN_MODE", c.Symbols.Keys); // FFFFFFFF is no address
    }

    [Fact]
    public void Other_files_are_refused_with_the_ones_that_work()
    {
        FormatException error = Assert.Throws<FormatException>(() => Load("notes.txt", "Some notes\nabout nothing\n"));
        Assert.Contains("SDCC", error.Message);
        Assert.Throws<FormatException>(() => Load("prog.sld", "|SLD.data.version|1\n"));
    }

    // --- A program built elsewhere, debugged by its C lines ---

    // prog.c, as if a compiler had made the loop at 6000h: LD A,41h; LD (602Ah),A on line 3, INC A on 4, JR 6000h on 5.
    private const string ProgNoi = """
        DEF _main 0x6000
        DEF C$prog.c$3$0_0$1 0x6000
        DEF C$prog.c$4$0_0$1 0x6005
        DEF C$prog.c$5$0_0$1 0x6006
        DEF Fprog$value$0_0$0 0x602A
        """;

    private const string ProgC = """
        void main(void) {
          for (;;) {
            value = 'A';
            value++;
          }
        }
        """;

    [Fact]
    public async Task The_monitor_loads_a_debug_file_and_steps_by_C_lines()
    {
        using var tvc = new TvcMachine();
        using var remote = new RemoteMachine(tvc, null);
        byte[] program = [0x3e, 0x41, 0x32, 0x2a, 0x60, 0x3c, 0x18, 0xf8];
        for (int i = 0; i < program.Length; i++)
        {
            tvc.Core.Memory.Poke(new TvcAddress((ushort)(0x6000 + i)), program[i]);
        }

        tvc.Core.Cpu.Registers.PC = 0x6000;
        File.WriteAllText(Path.Combine(_folder, "prog.c"), ProgC);
        File.WriteAllText(Path.Combine(_folder, "prog.noi"), ProgNoi);
        var monitor = new RemoteMonitor(remote);
        Assert.Contains("no source lines", await monitor.ExecuteAsync("lstep"));
        Assert.Contains("labels and the lines of 1 source files", await monitor.ExecuteAsync($"ll \"{Path.Combine(_folder, "prog.noi")}\""));
        Assert.Contains("prog.c:4  value++;", await monitor.ExecuteAsync("lstep"));
        Assert.Contains("prog.c:5  }", await monitor.ExecuteAsync("lnext"));
        Assert.Contains("prog.c:3", await monitor.ExecuteAsync("lstep"));
        Assert.Equal(0x6000, tvc.Core.Cpu.Registers.PC);
        Assert.Equal((ushort)0x602a, tvc.Debugger.Symbols.Find("value")?.Address);

        // A breakpoint on a C line.
        Assert.True(tvc.Program.DebugInfo!.TryGetAddress(Path.Combine(_folder, "prog.c"), 4, out int address));
        Assert.Equal(0x6005, address);
    }
}
