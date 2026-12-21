using System.Text;
using System.Text.Json;
using Xunit;
using YATE.Emulator.Z80CPU;

namespace YATE.Tests;

/// <summary>
/// The CPU against SingleStepTests/z80 (github.com/SingleStepTests/z80, MIT, commit ebe1875, folder v1): 1000 tests of
/// one instruction each per file, from a random state. The files are not part of YATE: set YATE_SST_DIR to a folder
/// with them. These 97 are the ones FreeTVC runs, one for each pattern of machine cycles. A test compares the
/// registers (WZ and R too), memory, the ports written and the T-states with the file's.
/// </summary>
public sealed class Z80SingleStepTests
{
    public static readonly string[] Files =
    [
        "00", "01", "02", "03", "06", "07", "08", "09", "0a", "10", "18", "20", "22", "27", "2a", "32", "34", "36",
        "37", "3a", "3f", "46", "70", "76", "86", "c0", "c1", "c2", "c3", "c4", "c5", "c6", "c7", "c9", "cd", "d3",
        "d9", "db", "e3", "e9", "f3", "f9", "fb", "cb 00", "cb 06", "cb 46", "cb c6", "dd 00", "dd 09", "dd 21",
        "dd 22", "dd 23", "dd 34", "dd 36", "dd 44", "dd 46", "dd 70", "dd 86", "dd e1", "dd e3", "dd e5", "dd e9",
        "dd f9", "dd cb __ 00", "dd cb __ 06", "dd cb __ 46", "dd cb __ c6", "fd 34", "fd 36", "fd cb __ 46",
        "ed 40", "ed 41", "ed 42", "ed 43", "ed 44", "ed 45", "ed 47", "ed 4d", "ed 56", "ed 57", "ed 5f", "ed 67",
        "ed 70", "ed 71", "ed a0", "ed a1", "ed a2", "ed a3", "ed b0", "ed b1", "ed b2", "ed b3", "ed b8", "f1",
        "ed b9", "ed ba", "ed bb"
    ];

    public static TheoryData<string> Names => new(Files);

    /// <summary>Where YATE's Z80 is known to differ, and in what; a file listed here must still fail, in these only.</summary>
    private static readonly Dictionary<string, string[]> KnownDifferences = new()
    {
        // YATE keeps PC on a HALT and executes it again, the tests have the next address and NOPs
        ["76"] = ["pc"],
    };

    [SstTheory]
    [MemberData(nameof(Names))]
    public void An_instruction_does_what_the_tests_say(string file)
    {
        using JsonDocument tests = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(SstTheoryAttribute.Folder!, file + ".json")));
        var failures = new Dictionary<string, (int Count, string First)>();
        foreach (JsonElement test in tests.RootElement.EnumerateArray())
        {
            foreach ((string what, string detail) in Run(test))
            {
                failures[what] = failures.TryGetValue(what, out var known) ? (known.Count + 1, known.First) : (1, $"{test.GetProperty("name").GetString()}: {detail}");
            }
        }

        string[] expected = KnownDifferences.GetValueOrDefault(file) ?? [];
        string report = string.Join("\n", failures.OrderBy(f => f.Key).Select(f => $"{f.Key}: {f.Value.Count} tests, first {f.Value.First}"));
        Assert.True(failures.Keys.Order().SequenceEqual(expected.Order()),
            $"Expected to differ in [{string.Join(", ", expected)}]; differs in:\n{report}");
    }

    private static IEnumerable<(string What, string Detail)> Run(JsonElement test)
    {
        JsonElement initial = test.GetProperty("initial");
        JsonElement final = test.GetProperty("final");
        var memory = new byte[0x10000];
        foreach (JsonElement cell in initial.GetProperty("ram").EnumerateArray())
        {
            memory[cell[0].GetInt32()] = (byte)cell[1].GetInt32();
        }

        var ports = new Ports(test.TryGetProperty("ports", out JsonElement accesses) ? accesses : default);
        var cpu = new Z80(new FlatMemory(memory), ports, null);
        Z80Registers r = cpu.Registers;
        r.A = Byte(initial, "a"); r.F = Byte(initial, "f"); r.B = Byte(initial, "b"); r.C = Byte(initial, "c");
        r.D = Byte(initial, "d"); r.E = Byte(initial, "e"); r.H = Byte(initial, "h"); r.L = Byte(initial, "l");
        r.I = Byte(initial, "i"); r.R = Byte(initial, "r");
        r.IX = Word(initial, "ix"); r.IY = Word(initial, "iy"); r.SP = Word(initial, "sp"); r.PC = Word(initial, "pc");
        r.WZ = Word(initial, "wz");
        r._AF_ = Word(initial, "af_"); r._BC_ = Word(initial, "bc_"); r._DE_ = Word(initial, "de_"); r._HL_ = Word(initial, "hl_");
        cpu.IM = (Z80.IMMode)initial.GetProperty("im").GetInt32();
        cpu.IFF1 = Byte(initial, "iff1");
        cpu.IFF2 = Byte(initial, "iff2");
        cpu.Q = Byte(initial, "q");

        uint tStates = 0;
        do
        {
            tStates += cpu.Step();
        }
        while (!cpu.InstructionDone);

        foreach ((string name, int value) in new (string, int)[]
                 {
                     ("a", r.A), ("f", r.F), ("b", r.B), ("c", r.C), ("d", r.D), ("e", r.E), ("h", r.H), ("l", r.L),
                     ("i", r.I), ("r", r.R), ("ix", r.IX), ("iy", r.IY), ("sp", r.SP), ("pc", r.PC), ("wz", r.WZ),
                     ("af_", r._AF_), ("bc_", r._BC_), ("de_", r._DE_), ("hl_", r._HL_), ("im", (int)cpu.IM),
                     ("iff1", cpu.IFF1), ("iff2", cpu.IFF2), ("q", cpu.Q)
                 })
        {
            int expected = final.GetProperty(name).GetInt32();
            if (value != expected)
            {
                yield return (name, $"{value:X} instead of {expected:X}");
            }
        }

        foreach (JsonElement cell in final.GetProperty("ram").EnumerateArray())
        {
            int address = cell[0].GetInt32();
            if (memory[address] != cell[1].GetInt32())
            {
                yield return ("ram", $"{address:X4} is {memory[address]:X2} instead of {cell[1].GetInt32():X2}");
                break;
            }
        }

        if (ports.Difference() is { } difference)
        {
            yield return ("ports", difference);
        }

        int cycles = test.GetProperty("cycles").GetArrayLength();
        if (tStates != cycles)
        {
            yield return ("T-states", $"{tStates} instead of {cycles}");
        }
    }

    private static byte Byte(JsonElement state, string name) => (byte)state.GetProperty(name).GetInt32();

    private static ushort Word(JsonElement state, string name) => (ushort)state.GetProperty(name).GetInt32();

    private sealed class FlatMemory(byte[] data) : IZ80Memory
    {
        public void SetCPU(Z80 cpu) { }
        public byte Read(ushort address, bool m1 = false) => data[address];
        public void Write(ushort address, byte value) => data[address] = value;
    }

    /// <summary>Reads get the file's values in order; writes are compared with the file's.</summary>
    private sealed class Ports(JsonElement expected) : IZ80Port
    {
        private readonly List<(int Address, int Value, bool IsWrite)> _expected =
            expected.ValueKind == JsonValueKind.Undefined ? [] :
                expected.EnumerateArray().Select(p => (p[0].GetInt32(), p[1].GetInt32(), p[2].GetString() == "w")).ToList();
        private readonly List<(int Address, int Value, bool IsWrite)> _done = [];

        public void SetCPU(Z80 cpu) { }

        public byte Read(ushort address)
        {
            int index = _done.Count;
            byte value = index < _expected.Count && !_expected[index].IsWrite ? (byte)_expected[index].Value : (byte)0xff;
            _done.Add((address, value, false));
            return value;
        }

        public void Write(ushort address, byte value) => _done.Add((address, value, true));

        public string? Difference() => _done.SequenceEqual(_expected) ? null :
            $"{Describe(_done)} instead of {Describe(_expected)}";

        private static string Describe(List<(int Address, int Value, bool IsWrite)> accesses) =>
            accesses.Count == 0 ? "none" : string.Join(' ', accesses.Select(a => $"{(a.IsWrite ? "out" : "in")} {a.Address:X4}={a.Value:X2}"));
    }
}

/// <summary>Skipped unless YATE_SST_DIR names a folder with the SingleStepTests/z80 v1 files.</summary>
internal sealed class SstTheoryAttribute : TheoryAttribute
{
    public static readonly string? Folder = Environment.GetEnvironmentVariable("YATE_SST_DIR") is { Length: > 0 } folder ? folder : null;

    public SstTheoryAttribute()
    {
        if (Folder is null)
        {
            Skip = "The SingleStepTests/z80 files were not found. Set YATE_SST_DIR to their folder.";
        }
    }
}
