using YATE.Core.Emulation;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

public sealed class SteppingTests
{
    [Fact]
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

    [Fact]
    public void Step_ends_in_memory_full_of_prefixes()
    {
        var core = new PortableTvcCore();
        core.Memory.Load(Enumerable.Repeat((byte)0xdd, 0x1000).ToArray(), 0x4000);
        core.Cpu.Registers.PC = 0x4000;

        core.StepInstruction();

        Assert.InRange(core.Cpu.Registers.PC, 0x4001, 0x4100);
    }

    /// <summary>The same keys and tone, once run by frames, once stepped, once mixed: everything must be identical.</summary>
    [Fact]
    public void Stepping_and_running_are_identical()
    {
        string running = Play((core, _) => core.RunFrame());
        string stepping = Play((core, _) => StepToFrameEnd(core));
        string mixed = Play((core, frame) =>
        {
            for (int i = 0; i < frame * 37 % 5000; i++)
            {
                core.StepInstruction();
                if (i % 100 == 0)
                {
                    core.RenderFrame(); // looking at the screen must not change anything
                }
            }

            core.RunFrame();
        });

        Assert.Equal(running, stepping);
        Assert.Equal(running, mixed);
    }

    [Fact]
    public void A_still_shows_the_same_picture_as_the_finished_frame()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        machine.TypeLine("print 42");
        machine.Core.Video.InterruptMarkerMode = TvcInterruptMarkerMode.Off;
        machine.RunFrames(3);

        int[] frame = machine.Core.Video.GetCompletedFrame().Int32Pixels.ToArray();

        Assert.True(frame.Distinct().Count() > 1);
        Assert.Equal(frame, machine.Core.RenderFrame().Int32Pixels.ToArray());
    }

    private static void StepToFrameEnd(PortableTvcCore core)
    {
        ulong frame = core.Diagnostics.TotalFrames;
        while (core.Diagnostics.TotalFrames == frame)
        {
            core.StepInstruction();
        }
    }

    private static string Play(Action<PortableTvcCore, int> runFrame)
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcCore core = machine.Core;
        SoundTests.StartTone(machine, 3652);
        var audio = new List<short>();
        HostKey[] keys = [HostKey.L, HostKey.I, HostKey.S, HostKey.T, HostKey.Return];
        for (int frame = 0; frame < 60; frame++)
        {
            if (frame / 8 < keys.Length && frame % 8 is 0 or 4)
            {
                HostKey key = keys[Math.Min(frame / 8, keys.Length - 1)];
                if (frame % 8 == 0)
                {
                    core.Keyboard.KeyDown(key, HostKeyModifiers.None);
                }
                else
                {
                    core.Keyboard.KeyUp(key, HostKeyModifiers.None);
                }
            }

            // Frames can end after a prefix byte when running, but not when stepping.
            runFrame(core, frame);
            audio.AddRange(core.Sound.FrameSamples.ToArray());
            if (!core.IsInstructionBoundary)
            {
                core.StepInstruction();
            }
        }

        int[] picture = core.Video.GetCompletedFrame().Int32Pixels.ToArray();

        return string.Join(' ', machine.MemoryHash, core.TotalTStates, core.Cpu.Registers.PC, audio.Count,
            TvcTestMachine.Hash<short>(audio.ToArray()), TvcTestMachine.Hash<int>(picture));
    }
}
