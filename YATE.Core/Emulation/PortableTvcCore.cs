#nullable enable

using YATE.Emulator.Z80CPU;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public sealed class PortableTvcCore : IPortableTvcState
{
    public const int CpuClock = 3_125_000;
    public const int FramesPerSecond = 50;

    private const ulong ScanlineTStates = 200;
    private const uint DebugSnapshotFrameInterval = 5;
    private const int ExecutionHistoryDepth = 2;

    // A run of DD/FD prefixes is legal and endless in theory; a step gives up on it after this many bytes.
    private const int MaxInstructionParts = 64;

    private ulong _nextScanlineTargetTState;
    private bool _frameActive;
    private bool _scanlineActive;
    private bool _lastScanlineOfFrame;
    private ulong _frameStartTStates;
    private ulong _frameStartInstructions;
    private ulong _frameStartInterruptRequests;
    private ulong _frameStartAcceptedInterrupts;
    private ushort _instructionPC;
    private uint _instructionTStates;
    private uint _lastRegisterSnapshotFrame;
    private ClockStretching? _clockStretching;
    private readonly ushort[] _executionHistoryPc = new ushort[ExecutionHistoryDepth];
    private readonly uint[] _executionHistoryTStates = new uint[ExecutionHistoryDepth];
    private readonly byte[,] _executionHistoryBytes = new byte[ExecutionHistoryDepth, ExecutionHistoryEntrySnapshot.ByteCount];

    public PortableTvcCore()
    {
        Ports = new PortableTvcPorts();
        Memory = new PortableTvcMemory(Ports);
        Interrupt = new PortableTvcInterrupt(Ports);
        Ports.AddPortReader(0x59, (ushort _, ref byte data) =>
        {
            if (!ColourSwitch)
            {
                data &= 0xbf;
            }
        });
        Keyboard = new PortableTvcKeyboard(Ports);
        Joystick1 = new PortableTvcJoystick();
        Joystick2 = new PortableTvcJoystick();
        Cpu = new Z80(Memory, Ports, new UndrivenBus(), true);
        Video = new PortableTvcVideo(Memory, Ports, Interrupt, GetAccessTime);
        Sound = new PortableTvcSound(Ports, Interrupt, () => Cpu.TotalTState);
        Printer = new PortableTvcPrinter(Ports, () => Cpu.TotalTState, MicrosecToCpuTicks);
        Tape = new PortableTvcTape(Ports, () => Cpu.TotalTState);
        Cassette = new PortableTvcHostCassette(this);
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
    public PortableTvcTape Tape { get; }
    public PortableTvcHostCassette Cassette { get; }
    public PortableTvcHostInput HostInput { get; } = new();
    public PortableTvcExpansionManager Expansions { get; }
    public PortableTvcCardSlotManager CardSlots { get; }
    public PortableTvcDiagnostics Diagnostics { get; }
    public PortableTvcDebugSnapshots DebugSnapshots { get; }
    public bool RegisterSnapshotsEnabled { get; set; }
    public bool M6845SnapshotsEnabled { get; set; }
    public bool AudioSnapshotsEnabled { get; set; }
    public bool MemoryStatusSnapshotsEnabled { get; set; }
    public bool ExecutionHistorySnapshotsEnabled { get; set; }

    /// <summary>
    /// The CPU waits for its turn at the video memory, as on the real machine. Off by default, because no program has
    /// been compared with a real TVC yet; see <see cref="ClockStretching"/>.
    /// </summary>
    public bool ClockStretchingEnabled
    {
        get => _clockStretching is not null;
        set
        {
            if (value != ClockStretchingEnabled)
            {
                _clockStretching = value ? new ClockStretching(Memory, Cpu) : null;
                Cpu.m_memory = (Emulator.Z80CPU.IZ80Memory?)_clockStretching ?? Memory;
            }
        }
    }

    /// <summary>
    /// The switch at the back of the TVC: on black and white it sends no colour on its TV output (the RGB output keeps
    /// its colours). Programs read it at port 59h, bit 6 (1 = colour).
    /// </summary>
    public bool ColourSwitch { get; set; } = true;

    /// <summary>A tape or a disk moves, so the user only waits.</summary>
    public bool IsLoading => Tape.IsMoving || CardSlots.IsLoading;

    public ulong TotalTStates => Cpu.TotalTState;

    /// <summary>The raster line and character the beam draws now, as in <see cref="PortableTvcVideo.RasterLine"/>.</summary>
    public (int Line, int Character) Beam => Video.GetBeam(TotalTStates);
    public ulong FrameTStates => CpuClock / FramesPerSecond;

    public void Reset() => Reset(isPowerOn: false);

    private void Reset(bool isPowerOn)
    {
        Cpu.Reset();
        Ports.Reset();
        Interrupt.Reset();
        Keyboard.Reset();
        Video.Reset();
        Sound.Reset();
        Tape.Reset();
        Cassette.Reset();
        if (isPowerOn)
        {
            CardSlots.ColdReset();
        }
        else
        {
            CardSlots.Reset();
        }

        Diagnostics.Reset();
        _nextScanlineTargetTState = Cpu.TotalTState;
        _frameActive = false;
        _scanlineActive = false;
        PublishDebugSnapshots(force: true);
    }

    public void ColdReset()
    {
        Memory.Clear();
        Memory.ResetPaging();
        Reset(isPowerOn: true);
    }

    /// <summary>True when the CPU is between two instructions, not after a prefix byte (CB, DD, ED, FD).</summary>
    public bool IsInstructionBoundary => Cpu.InstructionDone;

    /// <summary>True when the next instruction starts a new frame.</summary>
    public bool IsFrameBoundary => !_frameActive;

    /// <summary>
    /// Executes one whole instruction, including its prefixes. The raster, sound, interrupts and cards advance
    /// exactly as they do in <see cref="RunFrame"/>, so stepping and running give the same result.
    /// </summary>
    public uint StepInstruction()
    {
        uint elapsedTStates = (uint)StepWithoutSnapshots(out _);
        PublishDebugSnapshots(force: true);

        return elapsedTStates;
    }

    /// <summary>Runs until the current frame is complete; after stepping that is the rest of the frame.</summary>
    public PortableTvcFrameResult RunFrame(bool renderVideo = true)
    {
        while (!Advance())
        {
        }

        var videoFrame = renderVideo ? Video.GetCompletedFrame() : null;

        return new PortableTvcFrameResult(videoFrame, Diagnostics.LastFrameTStates, Diagnostics.LastFrameInstructions);
    }

    internal ulong StepWithoutSnapshots(out bool frameCompleted)
    {
        ulong startTStates = Cpu.TotalTState;
        ulong startInstructions = Diagnostics.TotalInstructions;
        frameCompleted = false;
        for (int parts = 0; parts < MaxInstructionParts && Diagnostics.TotalInstructions == startInstructions; parts++)
        {
            frameCompleted |= Advance();
        }

        return Cpu.TotalTState - startTStates;
    }

    /// <summary>
    /// The only place where the machine moves forward: executes one CPU step (a prefix byte counts as one) and
    /// starts and ends scanlines and frames around it. Returns true when the step completed a frame.
    /// </summary>
    internal bool Advance()
    {
        if (!_scanlineActive)
        {
            BeginScanline();
        }

        if (Cpu.TotalTState < _nextScanlineTargetTState)
        {
            ExecuteCpuStep();
        }

        return Cpu.TotalTState >= _nextScanlineTargetTState && EndScanline();
    }

    private void BeginScanline()
    {
        if (!_frameActive)
        {
            _frameActive = true;
            _frameStartTStates = Cpu.TotalTState;
            _frameStartInstructions = Diagnostics.TotalInstructions;
            _frameStartInterruptRequests = Interrupt.TotalRequests;
            _frameStartAcceptedInterrupts = Diagnostics.TotalAcceptedInterrupts;
            Sound.BeginFrame();
            Joystick1.Update();
            Joystick2.Update();
        }

        _scanlineActive = true;
        _nextScanlineTargetTState += ScanlineTStates;
        _lastScanlineOfFrame = Video.BeginScanline(_nextScanlineTargetTState - ScanlineTStates);
    }

    private bool EndScanline()
    {
        _scanlineActive = false;
        Video.EndScanline(_lastScanlineOfFrame);
        CardSlots.PeriodicCallback(Cpu.TotalTState);
        Expansions.PeriodicCallback(Cpu.TotalTState);
        if (!_lastScanlineOfFrame)
        {
            return false;
        }

        _frameActive = false;
        Sound.EndFrame(Cpu.TotalTState);
        Diagnostics.TotalFrames++;
        Diagnostics.LastFrameTStates = Cpu.TotalTState - _frameStartTStates;
        Diagnostics.LastFrameInstructions = Diagnostics.TotalInstructions - _frameStartInstructions;
        Diagnostics.TotalInterruptRequests = Interrupt.TotalRequests;
        Diagnostics.LastFrameInterruptRequests = Interrupt.TotalRequests - _frameStartInterruptRequests;
        Diagnostics.LastFrameAcceptedInterrupts = Diagnostics.TotalAcceptedInterrupts - _frameStartAcceptedInterrupts;
        Diagnostics.TotalAudioSampleFrames = Sound.TotalRenderedSampleFrames;
        Diagnostics.LastFrameAudioSampleFrames = Sound.LastFrameSampleFrames;
        Diagnostics.RenderedFrameCount = Video.FrameCounter;
        PublishDebugSnapshots();

        return true;
    }

    private void ExecuteCpuStep()
    {
        if (Cpu.InstructionDone)
        {
            _instructionPC = Cpu.Registers.PC;
            _instructionTStates = 0;
        }

        uint hostTStates = Cpu.InstructionDone ? Cassette.TryCall() : 0;
        Cpu.TotalTState += hostTStates;
        _instructionTStates += (hostTStates > 0 ? hostTStates : Cpu.Step()) + AddLostTStates();
        if (Cpu.InstructionDone)
        {
            if (ExecutionHistorySnapshotsEnabled)
            {
                AddInstructionToExecutionHistory(_instructionPC, _instructionTStates);
            }

            Diagnostics.TotalInstructions++;
        }

        if (Cpu.TotalTState >= Sound.InterruptDue)
        {
            Sound.RaiseInterrupt();
        }

        if (Cpu.TotalTState >= Video.InterruptDue)
        {
            Video.RaiseInterrupt();
        }

        ServiceInterrupt();
    }

    /// <summary>Draws the screen as it is now, without moving the machine forward.</summary>
    public YATE.Core.Platform.HostVideoFrame RenderFrame()
    {
        return Video.RenderStill();
    }

    public ulong RunForTStates(ulong targetTStates)
    {
        ulong startTStates = Cpu.TotalTState;

        while (Cpu.TotalTState - startTStates < targetTStates)
        {
            StepWithoutSnapshots(out _);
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

    /// <summary>No chip puts anything on the bus when the CPU accepts an interrupt, so it reads FFh in modes 0 and 2.</summary>
    private sealed class UndrivenBus : IIRQRead
    {
        public byte Read(Z80 cpu) => 0xff;
    }

    /// <summary>
    /// When the byte that the CPU is just writing, or reading from a port, is on the bus; now, if the CPU does nothing.
    /// </summary>
    internal ulong GetAccessTime()
    {
        if (!Cpu.IsExecuting)
        {
            return Cpu.TotalTState;
        }

        int delay = Cpu.IsAcceptingInterrupt
            ? WriteTiming.GetInterruptDelay(Memory.IsSecondWrite)
            : WriteTiming.GetDelay(Cpu.Prefix, Memory.Peek((ushort)(_instructionPC + (Cpu.Prefix == 0 ? 0 : 1))), Memory.IsSecondWrite);

        return Cpu.TotalTState + (ulong)delay + (_clockStretching?.LostTStates ?? 0);
    }

    private void ServiceInterrupt()
    {
        if (Interrupt.IsInterruptActive())
        {
            _clockStretching?.BeginInterrupt();
            ulong interruptTStates = Cpu.Int();
            if (interruptTStates > 0)
            {
                Diagnostics.TotalAcceptedInterrupts++;
                Interrupt.Accept();
                Cpu.TotalTState += interruptTStates;
                AddLostTStates();
            }
        }
    }

    private uint AddLostTStates()
    {
        if (_clockStretching is null)
        {
            return 0;
        }

        ulong lost = _clockStretching.TakeLostTStates();
        Cpu.TotalTState += lost;

        return (uint)lost;
    }

    /// <summary>
    /// Everything that changes while the machine runs. What stays the same, such as the ROMs, the model and the settings,
    /// must fit already; see <see cref="MachineStateFile"/>.
    /// </summary>
    public void SyncState(StateArchive archive)
    {
        archive.Section("CPU");
        Cpu.SyncState(archive);
        archive.Section("Memory");
        Memory.SyncState(archive);
        archive.Section("Ports");
        Ports.SyncState(archive);
        Interrupt.SyncState(archive);
        Keyboard.SyncState(archive);
        Printer.SyncState(archive);
        Tape.SyncState(archive);
        archive.Section("Sound");
        Sound.SyncState(archive);
        archive.Section("Video");
        Video.SyncState(archive);
        archive.Section("Core");
        Diagnostics.SyncState(archive);
        archive.Sync(ref _nextScanlineTargetTState);
        archive.Sync(ref _frameActive);
        archive.Sync(ref _scanlineActive);
        archive.Sync(ref _lastScanlineOfFrame);
        archive.Sync(ref _frameStartTStates);
        archive.Sync(ref _frameStartInstructions);
        archive.Sync(ref _frameStartInterruptRequests);
        archive.Sync(ref _frameStartAcceptedInterrupts);
        archive.Sync(ref _instructionPC);
        archive.Sync(ref _instructionTStates);
        SyncClockStretching(archive);
        Expansions.SyncState(archive);
        if (!archive.IsLoading || !archive.IsAtEnd)
        {
            Cassette.SyncState(archive);
        }
        else
        {
            Cassette.Reset(); // a state saved before the cassette existed
        }

        if (archive.IsLoading)
        {
            Video.ResumeFrame(_frameActive, _scanlineActive ? _nextScanlineTargetTState - ScanlineTStates : null, Cpu.TotalTState);
            Video.RedrawAll(); // now that the cards have their part of the picture
            PublishDebugSnapshots(force: true);
        }
    }

    /// <summary>A state can be loaded with and without stretching, whichever it was saved with.</summary>
    private void SyncClockStretching(StateArchive archive)
    {
        ClockStretching stretching = _clockStretching ?? new ClockStretching(Memory, Cpu);
        stretching.SyncState(archive);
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
            _executionHistoryBytes[0, i] = Memory.Peek((ushort)(instructionPC + i));
        }
    }

    private ExecutionHistorySnapshot CreateExecutionHistorySnapshot(ushort currentPC)
    {
        byte[] currentBytes = new byte[ExecutionHistoryEntrySnapshot.ByteCount * 3];
        for (int i = 0; i < currentBytes.Length; i++)
        {
            currentBytes[i] = Memory.Peek((ushort)(currentPC + i));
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
