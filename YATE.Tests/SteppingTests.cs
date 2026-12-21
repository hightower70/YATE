using YATE.Core.Emulation;
using Xunit;

namespace YATE.Tests;

/// <summary>Known defects, see DEBUGGER_LLM_PLAN.md section 2. Phase 1 fixes them and removes the Skip.</summary>
public sealed class SteppingTests
{
    private const string Phase1 = "Known defect, to be fixed in phase 1 of DEBUGGER_LLM_PLAN.md";

    [Fact(Skip = Phase1)]
    public void Step_executes_a_whole_prefixed_instruction()
    {
        var core = new PortableTvcCore();
        core.Memory.Load([0xdd, 0x21, 0x34, 0x12], 0x4000); // LD IX,1234h
        core.Cpu.Registers.PC = 0x4000;

        uint tStates = core.StepInstruction();

        Assert.Equal(0x4004, core.Cpu.Registers.PC);
        Assert.Equal(0x1234, core.Cpu.Registers.IX);
        Assert.Equal(14u, tStates);
    }

    [Fact(Skip = Phase1)]
    public void Stepping_advances_the_video()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcCore core = machine.Core;
        uint firstFrame = core.Video.FrameCounter;
        ulong end = core.TotalTStates + 3 * core.FrameTStates;

        while (core.TotalTStates < end)
        {
            core.StepInstruction();
        }

        Assert.InRange(core.Video.FrameCounter - firstFrame, 2u, 4u);
    }
}
