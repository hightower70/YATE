#nullable enable

using YATE.Emulator.Z80CPU;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Debug;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public sealed class PortableTvcCore
{
    public const int CpuClock = 3_125_000;
    public const int FramesPerSecond = 50;

    private const ulong ScanlineTStates = 200;
    private const uint DebugSnapshotFrameInterval = 5;
    private const int ExecutionHistoryDepth = 2;

    private ulong _nextScanlineTargetTState;
    private uint _lastRegisterSnapshotFrame;
    private readonly ushort[] _executionHistoryPc = new ushort[ExecutionHistoryDepth];
    private readonly uint[] _executionHistoryTStates = new uint[ExecutionHistoryDepth];
    private readonly byte[,] _executionHistoryBytes = new byte[ExecutionHistoryDepth, ExecutionHistoryEntrySnapshot.ByteCount];

    public PortableTvcCore()
    {
        Ports = new PortableTvcPorts();
        Memory = new PortableTvcMemory(Ports);
        Interrupt = new PortableTvcInterrupt(Ports);
        Keyboard = new PortableTvcKeyboard(Ports);
        Joystick1 = new PortableTvcJoystick();
        Joystick2 = new PortableTvcJoystick();
        Cpu = new Z80(Memory, Ports, null, true);
        Video = new PortableTvcVideo(Memory, Ports, Interrupt);
        Sound = new PortableTvcSound(Ports, Interrupt, () => Cpu.TotalTState);
        Printer = new PortableTvcPrinter(Ports, () => Cpu.TotalTState, MicrosecToCpuTicks);
        Expansions = new PortableTvcExpansionManager(this);
        CardSlots = new PortableTvcCardSlotManager(this);
        Memory.SetCardSlots(CardSlots);
        Diagnostics = new PortableTvcDiagnostics();
        DebugSnapshots = new PortableTvcDebugSnapshots();
        _nextScanlineTargetTState = Cpu.TotalTState;

        // Wire up joystick providers to keyboard
        Keyboard.SetJoystickProviders(
            () => Joystick1.GetStateByte(),
            () => Joystick2.GetStateByte());

        PublishDebugSnapshots(force: true);
    }

    public Z80 Cpu { get; }
    public PortableTvcMemory Memory { get; }
    public PortableTvcPorts Ports { get; }
    public PortableTvcInterrupt Interrupt { get; }
    public PortableTvcKeyboard Keyboard { get; }
    public PortableTvcJoystick Joystick1 { get; }
    public PortableTvcJoystick Joystick2 { get; }
    public PortableTvcVideo Video { get; }
    public PortableTvcSound Sound { get; }
    public PortableTvcPrinter Printer { get; }
    public PortableTvcExpansionManager Expansions { get; }
    public PortableTvcCardSlotManager CardSlots { get; }
    public PortableTvcDiagnostics Diagnostics { get; }
    public PortableTvcDebugSnapshots DebugSnapshots { get; }
    public bool RegisterSnapshotsEnabled { get; set; }
    public bool M6845SnapshotsEnabled { get; set; }
    public bool AudioSnapshotsEnabled { get; set; }
    public bool MemoryStatusSnapshotsEnabled { get; set; }
    public bool ExecutionHistorySnapshotsEnabled { get; set; }

    public ulong TotalTStates => Cpu.TotalTState;
    public ulong FrameTStates => CpuClock / FramesPerSecond;

    public void Reset()
    {
        Cpu.Reset();
        Ports.Reset();
        Interrupt.Reset();
        Keyboard.Reset();
        Video.Reset();
        Sound.Reset();
        CardSlots.Reset();
        Diagnostics.Reset();
        _nextScanlineTargetTState = Cpu.TotalTState;
        PublishDebugSnapshots(force: true);
    }

    public void ColdReset()
    {
        Memory.Clear();
        Memory.ResetPaging();
        Reset();
    }

    public uint StepInstruction()
    {
        uint elapsedTStates = ExecuteInstruction();
        Sound.PeriodicCallback();
        PublishDebugSnapshots(force: true);

        return elapsedTStates;
    }

    private uint ExecuteInstruction()
    {
        ushort instructionPC = Cpu.Registers.PC;
        uint elapsedTStates = Cpu.Step();
        if (ExecutionHistorySnapshotsEnabled)
        {
            AddInstructionToExecutionHistory(instructionPC, elapsedTStates);
        }

        Diagnostics.TotalInstructions++;
        ServiceInterrupt();

        return elapsedTStates;
    }

    public PortableTvcFrameResult RunFrame(bool renderVideo = true)
    {
        ulong startTStates = Cpu.TotalTState;
        ulong startInstructionCount = Diagnostics.TotalInstructions;
        ulong startInterruptRequests = Interrupt.TotalRequests;
        ulong startAcceptedInterrupts = Diagnostics.TotalAcceptedInterrupts;

        Sound.BeginFrame();
        Joystick1.Update();
        Joystick2.Update();
        bool frameFinished;
        do
        {
            _nextScanlineTargetTState += ScanlineTStates;
            frameFinished = Video.RenderScanline();

            while (Cpu.TotalTState < _nextScanlineTargetTState)
            {
                ExecuteInstruction();
            }

            Sound.PeriodicCallback();
            CardSlots.PeriodicCallback(Cpu.TotalTState);
            Expansions.PeriodicCallback(Cpu.TotalTState);
        }
        while (!frameFinished);

        Sound.AdvanceTo(Cpu.TotalTState);
        Diagnostics.TotalFrames++;
        Diagnostics.LastFrameTStates = Cpu.TotalTState - startTStates;
        Diagnostics.LastFrameInstructions = Diagnostics.TotalInstructions - startInstructionCount;
        Diagnostics.TotalInterruptRequests = Interrupt.TotalRequests;
        Diagnostics.LastFrameInterruptRequests = Interrupt.TotalRequests - startInterruptRequests;
        Diagnostics.LastFrameAcceptedInterrupts = Diagnostics.TotalAcceptedInterrupts - startAcceptedInterrupts;
        Diagnostics.TotalAudioSampleFrames = Sound.TotalRenderedSampleFrames;
        Diagnostics.LastFrameAudioSampleFrames = Sound.LastFrameSampleFrames;

        var videoFrame = renderVideo ? Video.GetCompletedFrame() : null;
        Diagnostics.RenderedFrameCount = Video.FrameCounter;
        PublishDebugSnapshots();

        return new PortableTvcFrameResult(videoFrame, Cpu.TotalTState - startTStates, Diagnostics.LastFrameInstructions);
    }

    public YATE.Core.Platform.HostVideoFrame RenderFrame()
    {
        var frame = Video.RenderFrame(Cpu.TotalTState);
        Diagnostics.RenderedFrameCount = Video.FrameCounter;

        return frame;
    }

    public ulong RunForTStates(ulong targetTStates)
    {
        ulong startTStates = Cpu.TotalTState;

        while (Cpu.TotalTState - startTStates < targetTStates)
        {
            StepInstruction();
        }

        return Cpu.TotalTState - startTStates;
    }

    public void PublishDebugSnapshotsNow()
    {
        PublishDebugSnapshots(force: true);
    }

    public ulong MillisecToCpuTicks(int milliseconds)
    {
        return (ulong)milliseconds * CpuClock / 1000ul;
    }

    public ulong MicrosecToCpuTicks(int microseconds)
    {
        return (ulong)microseconds * CpuClock / 1_000_000ul;
    }

    private void ServiceInterrupt()
    {
        if (Interrupt.IsInterruptActive())
        {
            ulong interruptTStates = Cpu.Int();
            if (interruptTStates > 0)
            {
                Diagnostics.TotalAcceptedInterrupts++;
                Cpu.TotalTState += interruptTStates;
            }
        }
    }

    private void PublishDebugSnapshots(bool force = false)
    {
        uint frame = Video.FrameCounter;
        if (!force && frame - _lastRegisterSnapshotFrame < DebugSnapshotFrameInterval)
        {
            return;
        }

        _lastRegisterSnapshotFrame = frame;
        Z80Registers registers = Cpu.Registers;
        if (RegisterSnapshotsEnabled)
        {
            DebugSnapshots.PublishRegisters(new Z80RegisterSnapshot(
                registers.AF,
                registers.BC,
                registers.DE,
                registers.HL,
                registers._AF_,
                registers._BC_,
                registers._DE_,
                registers._HL_,
                registers.IX,
                registers.IY,
                registers.PC,
                registers.SP,
                registers.IR,
                registers.WZ));
        }

        if (M6845SnapshotsEnabled)
        {
            DebugSnapshots.PublishM6845Registers(Video.CreateM6845RegisterSnapshot());
        }

        if (AudioSnapshotsEnabled)
        {
            DebugSnapshots.PublishAudio(Sound.CreateDebugSnapshot());
        }

        if (MemoryStatusSnapshotsEnabled)
        {
            DebugSnapshots.PublishMemory(Memory.CreateStatusSnapshot());
        }

        if (ExecutionHistorySnapshotsEnabled)
        {
            DebugSnapshots.PublishExecutionHistory(CreateExecutionHistorySnapshot(registers.PC));
        }
    }

    private void AddInstructionToExecutionHistory(ushort instructionPC, uint elapsedTStates)
    {
        for (int i = ExecutionHistoryDepth - 1; i > 0; i--)
        {
            _executionHistoryPc[i] = _executionHistoryPc[i - 1];
            _executionHistoryTStates[i] = _executionHistoryTStates[i - 1];
            for (int byteIndex = 0; byteIndex < ExecutionHistoryEntrySnapshot.ByteCount; byteIndex++)
            {
                _executionHistoryBytes[i, byteIndex] = _executionHistoryBytes[i - 1, byteIndex];
            }
        }

        _executionHistoryPc[0] = instructionPC;
        _executionHistoryTStates[0] = elapsedTStates;
        for (int i = 0; i < ExecutionHistoryEntrySnapshot.ByteCount; i++)
        {
            _executionHistoryBytes[0, i] = Memory.Read((ushort)(instructionPC + i));
        }
    }

    private ExecutionHistorySnapshot CreateExecutionHistorySnapshot(ushort currentPC)
    {
        byte[] currentBytes = new byte[ExecutionHistoryEntrySnapshot.ByteCount * 3];
        for (int i = 0; i < currentBytes.Length; i++)
        {
            currentBytes[i] = Memory.Read((ushort)(currentPC + i));
        }

        return new ExecutionHistorySnapshot(
            CreateExecutionHistoryEntrySnapshot(0),
            CreateExecutionHistoryEntrySnapshot(1),
            currentPC,
            currentBytes);
    }

    private ExecutionHistoryEntrySnapshot? CreateExecutionHistoryEntrySnapshot(int index)
    {
        if (_executionHistoryTStates[index] == 0)
        {
            return null;
        }

        byte[] bytes = new byte[ExecutionHistoryEntrySnapshot.ByteCount];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = _executionHistoryBytes[index, i];
        }

        return new ExecutionHistoryEntrySnapshot(_executionHistoryPc[index], _executionHistoryTStates[index], bytes);
    }
}
