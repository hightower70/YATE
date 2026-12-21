using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using YATE.Emulator.Z80CPU;
using Xunit;
using Xunit.Abstractions;

namespace YATE.Tests;

/// <summary>
/// Runs Frank Cringle's Z80 instruction exerciser on the bare CPU. Each of its groups compares a checksum with one
/// taken from a real Z80. The groups are independent, so they run in parallel; the two classes let xUnit run both
/// versions side by side. The checksums are only valid with the exerciser's work area at 0103h, so the TVC version
/// in cas/excerciser, which moves it, reports errors on any CPU.
/// </summary>
public abstract class Z80ExerciserTests(ITestOutputHelper output)
{
    private const ushort LoadAddress = 0x00ec;
    private const ushort StartAddress = 0x0100;
    private const ushort StopAddress = 0xfff0;
    private const ushort SystemCall = 0x0030;
    private const byte CharacterOut = 0x21;

    protected void RunAllGroups(string fileName)
    {
        byte[] program = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", fileName));
        byte[] image = new byte[0x10000];
        program.CopyTo(image, LoadAddress);

        // The main loop starts with LD HL,tests / LD A,(HL) / INC HL / OR (HL).
        int loop = image.AsSpan().IndexOf(new byte[] { 0x7e, 0x23, 0xb6 });
        int table = ReadWord(image, loop - 2);
        var groups = new List<int>();
        for (int entry = table; ReadWord(image, entry) != 0; entry += 2)
        {
            groups.Add(ReadWord(image, entry));
        }

        Assert.Equal(67, groups.Count);

        var results = new ConcurrentBag<(string Text, double Seconds)>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 4) };
        Parallel.ForEach(Partitioner.Create(groups, EnumerablePartitionerOptions.NoBuffering), options, group =>
        {
            var stopwatch = Stopwatch.StartNew();
            results.Add((RunGroup(image, table, group), stopwatch.Elapsed.TotalSeconds));
        });

        foreach ((string text, double seconds) in results.OrderByDescending(result => result.Seconds))
        {
            output.WriteLine($"{seconds,6:F1} s  {text}");
        }

        Assert.Equal(67, results.Count);
        Assert.All(results, result => Assert.EndsWith("OK", result.Text));
    }

    private static string RunGroup(byte[] image, int table, int group)
    {
        byte[] memory = (byte[])image.Clone();
        memory[table] = (byte)group;
        memory[table + 1] = (byte)(group >> 8);
        memory[table + 2] = 0;
        memory[table + 3] = 0;
        var cpu = new Z80(new FlatMemory(memory), new NoPorts(), null);
        Z80Registers registers = cpu.Registers;
        registers.SP = StopAddress;
        memory[StopAddress] = unchecked((byte)StopAddress);
        memory[StopAddress + 1] = StopAddress >> 8;
        registers.PC = StartAddress;

        var text = new StringBuilder();
        while (registers.PC != StopAddress)
        {
            if (registers.PC == SystemCall)
            {
                int function = ReadWord(memory, registers.SP);
                if (memory[function] == CharacterOut)
                {
                    text.Append((char)registers.C);
                }

                registers.SP += 2;
                registers.PC = (ushort)(function + 1);
            }

            cpu.Step();
        }

        return text.ToString()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Single(line => line.Contains("..") || line.Contains("OK") || line.Contains("CRC", StringComparison.OrdinalIgnoreCase));
    }

    private static int ReadWord(byte[] memory, int address) => memory[address] | (memory[address + 1] << 8);

    private sealed class FlatMemory(byte[] data) : IZ80Memory
    {
        public void SetCPU(Z80 cpu) { }
        public byte Read(ushort address, bool m1 = false) => data[address];
        public void Write(ushort address, byte value) => data[address] = value;
    }

    private sealed class NoPorts : IZ80Port
    {
        public void SetCPU(Z80 cpu) { }
        public byte Read(ushort address) => 0xff;
        public void Write(ushort address, byte value) { }
    }
}

/// <summary>Documented flags only.</summary>
[Trait("Category", "Slow")]
public sealed class Z80DocumentedTests(ITestOutputHelper output) : Z80ExerciserTests(output)
{
    [Fact]
    public void Instruction_groups_match_a_real_Z80() => RunAllGroups("zexdoc.bin");
}

/// <summary>All flags, including the undocumented bits 3 and 5.</summary>
[Trait("Category", "Slow")]
public sealed class Z80AllFlagsTests(ITestOutputHelper output) : Z80ExerciserTests(output)
{
    [Fact]
    public void Instruction_groups_match_a_real_Z80() => RunAllGroups("zexall.bin");
}
