using YATE.Core.Emulation.Files;
using Xunit;

namespace YATE.Tests;

public sealed class ProgramFileTests
{
    [Fact]
    public void Typed_program_survives_a_CAS_file_and_runs()
    {
        var source = new TvcTestMachine();
        source.BootToPrompt();
        source.TypeLine("10 print 4321");
        PortableProgramStorage typed = source.Core.Memory.ExtractBasicProgram();

        string path = Path.Combine(Path.GetTempPath(), $"yate-test-{Guid.NewGuid():N}.cas");
        PortableProgramStorage loaded;
        try
        {
            File.WriteAllBytes(path, PortableTvcCasWriter.Wrap(typed.Data[..typed.Length], autoStart: false));
            loaded = PortableTvcProgramFileLoader.Load(path);
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Equal(typed.Data[..typed.Length], loaded.Data[..loaded.Length]);
        Assert.False(loaded.AutoStart);

        var target = new TvcTestMachine();
        target.BootToPrompt();
        target.Core.Memory.LoadProgram(loaded);
        target.TypeLine("run");

        Assert.Contains(" 4321", target.ReadScreen());
    }
}
