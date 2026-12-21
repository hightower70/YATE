#nullable enable

using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// Stands between the CPU and the memory and ports while watchpoints are in use, and notes the watched accesses.
/// It is only attached while the debugger runs, so watching costs nothing at other times.
/// </summary>
internal sealed class AccessMonitor
{
    [Flags]
    public enum Watch : byte
    {
        None = 0,
        Execute = 1,
        Read = 2,
        Write = 4
    }

    private readonly Z80 _cpu;
    private readonly MemoryProxy _memoryProxy;
    private readonly PortProxy _portProxy;
    private IZ80Memory? _memory;
    private IZ80Port? _ports;

    public AccessMonitor(Z80 cpu)
    {
        _cpu = cpu;
        _memoryProxy = new MemoryProxy(this);
        _portProxy = new PortProxy(this);
    }

    /// <summary>What to watch at each CPU address, whichever bank it shows.</summary>
    public Watch[] MemoryWatches { get; } = new Watch[0x10000];
    public Watch[] PortWatches { get; } = new Watch[0x100];
    public bool WatchesMemory { get; set; }
    public bool WatchesPorts { get; set; }

    /// <summary>Stamped with every access to memory, by bank, while it is set.</summary>
    public MemoryHeat? Heat { get; set; }

    /// <summary>The machine the heat is of: its paging and frame.</summary>
    public PortableTvcCore? HeatCore { get; set; }

    /// <summary>Told of every access to a port: whether it writes, the address and the value.</summary>
    public Action<bool, ushort, byte>? PortLogger { get; set; }

    /// <summary>The watched accesses of the current instruction.</summary>
    public List<DebugAccess> Accesses { get; } = new();

    public void Attach()
    {
        if (WatchesMemory || Heat is not null)
        {
            _memory = _cpu.m_memory;
            _cpu.m_memory = _memoryProxy;
        }

        if (WatchesPorts || PortLogger is not null)
        {
            _ports = _cpu.m_ports;
            _cpu.m_ports = _portProxy;
        }
    }

    public void Detach()
    {
        _cpu.m_memory = _memory ?? _cpu.m_memory;
        _cpu.m_ports = _ports ?? _cpu.m_ports;
        _memory = null;
        _ports = null;
    }

    public void BeginInstruction()
    {
        Accesses.Clear();
        _memoryProxy.NextFetch = _cpu.Registers.PC;
    }

    private void Stamp(ushort address, MemoryAccessKind kind)
    {
        if (Heat is { } heat && HeatCore is { } core)
        {
            heat.Note(core.Memory.Locate(address), kind, core.Video.FrameCounter);
        }
    }

    private sealed class MemoryProxy(AccessMonitor owner) : IZ80Memory
    {
        public ushort NextFetch;

        public byte Read(ushort address, bool m1State = false)
        {
            // The CPU increments PC before it reads an instruction byte. Only a byte that is next in the
            // instruction counts as fetched, so an instruction that reads its own bytes as data is still seen.
            bool fetch = address == NextFetch && address == (ushort)(owner._cpu.Registers.PC - 1);
            byte value = owner._memory!.Read(address, m1State);
            owner.Stamp(address, fetch ? MemoryAccessKind.Execute : MemoryAccessKind.Read);
            if (fetch)
            {
                NextFetch++;
            }
            else if ((owner.MemoryWatches[address] & Watch.Read) != 0)
            {
                owner.Accesses.Add(new DebugAccess(BreakpointKind.MemoryRead, address, value));
            }

            return value;
        }

        public void Write(ushort address, byte value)
        {
            owner.Stamp(address, MemoryAccessKind.Write);
            if ((owner.MemoryWatches[address] & Watch.Write) != 0)
            {
                owner.Accesses.Add(new DebugAccess(BreakpointKind.MemoryWrite, address, value));
            }

            owner._memory!.Write(address, value);
        }

        public void SetCPU(Z80 cpu)
        {
        }
    }

    private sealed class PortProxy(AccessMonitor owner) : IZ80Port
    {
        public byte Read(ushort address)
        {
            byte value = owner._ports!.Read(address);
            owner.PortLogger?.Invoke(false, address, value);
            if ((owner.PortWatches[address & 0xff] & Watch.Read) != 0)
            {
                owner.Accesses.Add(new DebugAccess(BreakpointKind.PortRead, address, value));
            }

            return value;
        }

        public void Write(ushort address, byte value)
        {
            owner.PortLogger?.Invoke(true, address, value);
            if ((owner.PortWatches[address & 0xff] & Watch.Write) != 0)
            {
                owner.Accesses.Add(new DebugAccess(BreakpointKind.PortWrite, address, value));
            }

            owner._ports!.Write(address, value);
        }

        public void SetCPU(Z80 cpu)
        {
        }
    }
}
