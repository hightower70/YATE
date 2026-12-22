using System.Globalization;
using System.Text;
using Xunit;
using YATE.Automation;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Files;

namespace YATE.Tests;

/// <summary>
/// The contract of the TVC BASIC 1.2 ROM entries that the BASIC compiler calls (BASIC_COMPILER_PLAN.md, section 6).
/// Each test runs a short machine code program at 1A00h with <c>PRINT USR</c>, which saves the registers and the top of
/// the BASIC stack, and checks what the ROM left there.
/// </summary>
public sealed class BasicRomContractTests
{
    private const int D = BasicRom12.DataAddress;
    private const int SavedIyAddress = 0x6ff0;
    private const int StackSize = TvcBasicNumber.StackSize;

    private const byte Carry = 0x01;
    private const byte Zero = 0x40;
    private const byte Sign = 0x80;

    // ----------------------------------------------------------------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------------------------------------------------------------

    private static Z80Code Begin() => new Z80Code().StoreIy(SavedIyAddress);

    private static Z80Code End(Z80Code code) =>
        code.SaveState().CopyStack(BasicRom12.ResultAddress, 40).LdIyFrom(SavedIyAddress).Ret();

    private static byte[] Constants(params string[] numbers) =>
        numbers.SelectMany(n => TvcBasicNumber.Parse(n).ToConstant()).ToArray();

    /// <summary>A string as the ROM keeps it in a variable: maximum length, length, characters.</summary>
    private static byte[] Text(string s) => [(byte)s.Length, (byte)s.Length, .. Encoding.ASCII.GetBytes(s)];

    private static TvcBasicNumber TopNumber(BasicRom12 rom)
    {
        byte[] top = rom.Read(BasicRom12.ResultAddress, StackSize);
        Assert.Equal(TvcBasicNumber.StackNumberId, top[0]);
        return TvcBasicNumber.FromStack(top);
    }

    private static string TopString(BasicRom12 rom)
    {
        byte[] top = rom.Read(BasicRom12.ResultAddress, 40);
        Assert.Equal(0x01, top[0]);
        return Encoding.ASCII.GetString(top, 2, top[1]);
    }

    private static int StackStart(BasicRom12 rom) => rom.PeekWord(SavedIyAddress);

    /// <summary>Runs code that leaves one number on the stack and returns it.</summary>
    private static TvcBasicNumber RunNumber(BasicRom12 rom, Z80Code code, byte[]? data = null)
    {
        rom.Run(End(code), data);
        Assert.Equal(StackStart(rom) - StackSize, rom.SavedIy);
        return TopNumber(rom);
    }

    private static void AssertNumber(string expected, TvcBasicNumber actual) =>
        Assert.Equal(TvcBasicNumber.Parse(expected), actual);

    private static void AssertNear(double expected, TvcBasicNumber actual) =>
        Assert.InRange(actual.ToDouble(), expected - Math.Abs(expected) * 1e-9, expected + Math.Abs(expected) * 1e-9);

    /// <summary>True when the program stopped with a BASIC error message instead of returning to USR.</summary>
    private static bool Failed(BasicRom12 rom, string message) =>
        rom.Screen.Any(r => r.Contains("*** " + message, StringComparison.Ordinal));

    // ----------------------------------------------------------------------------------------------------------------
    // State at the USR entry
    // ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void UsrIsEnteredWithTheInterpreterRegistersSet()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin()));
        Assert.Equal(0x1700, rom.SavedIx);
        Assert.Equal(rom.PeekWord(0x171a), StackStart(rom));
        Assert.Equal(rom.PeekWord(0x0b19), StackStart(rom)); // the BASIC stack starts under HIMEM
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Stack pushes and pops
    // ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(1337, "1337")]
    [InlineData(32767, "32767")]
    [InlineData(32768, "-32768")] // HL is signed
    [InlineData(65535, "-1")]
    public void FA2BPushesHlAsASignedNumber(int hl, string expected)
    {
        using var rom = new BasicRom12();
        AssertNumber(expected, RunNumber(rom, Begin().LdHl(hl).Call(0xfa2b)));
    }

    [Fact]
    public void EAA2PushesASevenByteConstantAndFA63ASixByteVariable()
    {
        using var rom = new BasicRom12();
        TvcBasicNumber pi = TvcBasicNumber.Create("314159265359", 0, false);
        AssertNumber("-12.5", RunNumber(rom, Begin().PushConstant(D), Constants("-12.5")));
        Assert.Equal(pi, RunNumber(rom, Begin().PushConstant(D), pi.ToConstant()));

        // a variable has 10 digits: FA63h fills the lowest digit pair with 0
        TvcBasicNumber fromVariable = RunNumber(rom, Begin().LdHl(D).Call(0xfa63), pi.ToVariable());
        Assert.Equal(TvcBasicNumber.Create("314159265400", 0, false), fromVariable);
    }

    [Fact]
    public void F9F1PushesZeroAndFA08SetsTheTopToOne()
    {
        using var rom = new BasicRom12();
        Assert.True(RunNumber(rom, Begin().Call(0xf9f1)).IsZero);
        AssertNumber("1", RunNumber(rom, Begin().PushConstant(D).Call(0xfa08), Constants("5"))); // FA08h does not push
    }

    [Fact]
    public void FA1BDropsANumberAndFA21DropsAString()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Call(0xfa1b)), Constants("5"));
        Assert.Equal(StackStart(rom), rom.SavedIy);
        rom.Run(End(Begin().LdHl(D).Call(0xfa7c).Call(0xfa21)), Text("HELLO"));
        Assert.Equal(StackStart(rom), rom.SavedIy);
    }

    [Fact]
    public void FA7CPushesAStringFromItsVariableBytes()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().LdHl(D).Call(0xfa7c)), Text("HELLO"));
        Assert.Equal(StackStart(rom) - 7, rom.SavedIy);
        Assert.Equal("HELLO", TopString(rom));
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("2.5", 2)]
    [InlineData("2.6", 2)] // cut, not rounded
    [InlineData("-1", -1)]
    [InlineData("-2.5", -2)]
    [InlineData("32767", 32767)]
    [InlineData("-32768", -32768)]
    public void FAC3PopsANumberIntoHl(string number, int expected)
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Call(0xfac3)), Constants(number));
        Assert.Equal(StackStart(rom), rom.SavedIy);
        Assert.Equal((ushort)expected, rom.SavedHl);
    }

    [Theory]
    [InlineData("32768")]
    [InlineData("65535")]
    [InlineData("-32769")]
    public void FAC3RejectsNumbersOutsideSixteenBitsSigned(string number)
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Call(0xfac3)), Constants(number));
        Assert.True(Failed(rom, "Bad argument"));
    }

    [Theory]
    [InlineData("0", 0, true)]
    [InlineData("255", 255, true)]
    [InlineData("65.4", 65, true)]
    [InlineData("256", 0, false)]
    [InlineData("-1", 0, false)]
    public void FB1APopsANumberIntoA(string number, int expected, bool fits)
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Call(0xfb1a)), Constants(number));
        if (fits)
        {
            Assert.Equal(StackStart(rom), rom.SavedIy);
            Assert.Equal(expected, rom.SavedA);
        }
        else
        {
            Assert.True(Failed(rom, "Bad argument"));
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Arithmetic: RST 18h ops
    // ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0x00, "7", "2", "9")]
    [InlineData(0x01, "7", "2", "3.5")]
    [InlineData(0x02, "7", "2", "14")]
    [InlineData(0x03, "7", "2", "5")]
    public void Rst18BinaryOpsComputeFirstPushedOpSecond(byte op, string a, string b, string expected)
    {
        using var rom = new BasicRom12();
        AssertNumber(expected, RunNumber(rom, Begin().PushConstant(D).PushConstant(D + 7).Rst18(op), Constants(a, b)));
    }

    [Fact]
    public void Rst18DivideByZeroRaisesError11()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).PushConstant(D + 7).Rst18(0x01)), Constants("1", "0"));
        Assert.True(Failed(rom, "Cannot divide by 0"));
    }

    [Fact]
    public void Rst18Op04Negates()
    {
        using var rom = new BasicRom12();
        AssertNumber("-2.5", RunNumber(rom, Begin().PushConstant(D).Rst18(0x04), Constants("2.5")));
    }

    [Fact]
    public void Rst18Op05PushesARomConstantByIndex()
    {
        using var rom = new BasicRom12();
        // PI's own code is RST 18h, DB 85h, 22h: op 05h with constant index 22h
        Assert.Equal(TvcBasicNumber.Create("314159265359", 0, false), RunNumber(rom, Begin().Rst18(0x05).Db(0x22)));
    }

    [Fact]
    public void Rst18OpsMoveNumbersThroughXAndY()
    {
        using var rom = new BasicRom12();
        // 0Ah: pop into X, 0Bh: pop into Y, 06h: push X, 07h: push Y
        rom.Run(End(Begin().PushConstant(D).Rst18(0x0a).PushConstant(D + 7).Rst18(0x0b)), Constants("2", "3"));
        Assert.Equal(StackStart(rom), rom.SavedIy);
        Assert.Equal(TvcBasicNumber.Parse("2"), TvcBasicNumber.FromConstant(rom.Read(0x19c0, 7)));
        Assert.Equal(TvcBasicNumber.Parse("3"), TvcBasicNumber.FromConstant(rom.Read(0x19c7, 7)));

        rom.Run(End(Begin().PushConstant(D).Rst18(0x0a).PushConstant(D + 7).Rst18(0x0b).Rst18(0x06, 0x07)), Constants("2", "3"));
        Assert.Equal(StackStart(rom) - 2 * StackSize, rom.SavedIy);
        AssertNumber("3", TopNumber(rom));
        AssertNumber("2", TvcBasicNumber.FromStack(rom.Read(BasicRom12.ResultAddress + StackSize, StackSize)));

        // 08h and 09h copy the top into X or Y and keep it
        rom.Run(End(Begin().PushConstant(D).Rst18(0x08).Rst18(0x09)), Constants("4"));
        Assert.Equal(StackStart(rom) - StackSize, rom.SavedIy);
        Assert.Equal(TvcBasicNumber.Parse("4"), TvcBasicNumber.FromConstant(rom.Read(0x19c0, 7)));
        Assert.Equal(TvcBasicNumber.Parse("4"), TvcBasicNumber.FromConstant(rom.Read(0x19c7, 7)));
    }

    [Fact]
    public void Rst18Op0CDuplicatesTheTop()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Rst18(0x0c)), Constants("7"));
        Assert.Equal(StackStart(rom) - 2 * StackSize, rom.SavedIy);
        AssertNumber("7", TopNumber(rom));
        AssertNumber("7", TvcBasicNumber.FromStack(rom.Read(BasicRom12.ResultAddress + StackSize, StackSize)));
    }

    [Fact]
    public void Rst18Op0DStoresTheTopRoundedIntoTheVariableAtHl()
    {
        using var rom = new BasicRom12();
        const int variable = 0x6e00;
        rom.Run(End(Begin().PushConstant(D).PushConstant(D + 7).Rst18(0x01).LdHl(variable).Rst18(0x0d)), Constants("2", "3"));
        Assert.Equal(StackStart(rom), rom.SavedIy);
        Assert.Equal(TvcBasicNumber.Create("666666666700", -1, false), TvcBasicNumber.FromVariable(rom.Read(variable, 6)));

        // FB28h directly, with 12 digits on the stack: rounded up from the lowest pair 50, down below it
        foreach ((string digits, string stored) in new[] { ("333333333350", "333333333400"), ("333333333349", "333333333300") })
        {
            TvcBasicNumber number = TvcBasicNumber.Create(digits, -1, false);
            rom.Run(End(Begin().PushConstant(D).LdHl(variable).Call(0xfb28)), number.ToConstant());
            Assert.Equal(StackStart(rom), rom.SavedIy);
            byte[] bytes = rom.Read(variable, 6);
            Assert.Equal(TvcBasicNumber.Create(stored, -1, false), TvcBasicNumber.FromVariable(bytes));
            Assert.Equal(number.ToVariable(), bytes);
        }
    }

    [Fact]
    public void EF17RaisesToAPowerAndED8BGivesTheRemainder()
    {
        using var rom = new BasicRom12();
        AssertNumber("1024", RunNumber(rom, Begin().PushConstant(D).PushConstant(D + 7).Call(0xef17), Constants("2", "10")));
        AssertNumber("1", RunNumber(rom, Begin().PushConstant(D).PushConstant(D + 7).Call(0xed8b), Constants("7", "3")));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Compares
    // ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1", "2", -1)]
    [InlineData("2", "1", 1)]
    [InlineData("2", "2", 0)]
    [InlineData("-1", "1", -1)]
    [InlineData("1", "-1", 1)]
    [InlineData("-2", "-1", -1)]
    [InlineData("0", "1", -1)]
    [InlineData("0", "-1", 1)]
    [InlineData("1E5", "2", 1)]
    public void F693ComparesTwoNumbersAndPopsBoth(string first, string second, int order)
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).PushConstant(D + 7).Call(0xf693)), Constants(first, second));
        AssertCompare(rom, order);
    }

    [Theory]
    [InlineData("ABC", "ABD", -1)]
    [InlineData("ABD", "ABC", 1)]
    [InlineData("AB", "AB", 0)]
    [InlineData("AB", "ABC", -1)]
    [InlineData("ABC", "AB", 1)]
    [InlineData("", "A", -1)]
    [InlineData("", "", 0)]
    public void F6D7ComparesTwoStringsAndPopsBoth(string first, string second, int order)
    {
        using var rom = new BasicRom12();
        byte[] data = [.. Text(first), .. new byte[20 - Text(first).Length], .. Text(second)];
        rom.Run(End(Begin().LdHl(D).Call(0xfa7c).LdHl(D + 20).Call(0xfa7c).Call(0xf6d7)), data);
        AssertCompare(rom, order);
    }

    /// <summary>Z: equal; CY and M: the first pushed is smaller; NZ, NC: the first pushed is larger.</summary>
    private static void AssertCompare(BasicRom12 rom, int order)
    {
        Assert.Equal(StackStart(rom), rom.SavedIy);
        byte f = rom.SavedF;
        Assert.Equal(order == 0, (f & Zero) != 0);
        Assert.Equal(order < 0, (f & Carry) != 0);
        Assert.Equal(order < 0, (f & Sign) != 0);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Number and text
    // ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("0", "0")]
    [InlineData("1", "1")]
    [InlineData("-1", "-1")]
    [InlineData("0.5", ".5")]
    [InlineData("-3.25", "-3.25")]
    [InlineData("123.456", "123.456")]
    [InlineData("1234567890", "1234567890")]
    [InlineData("1E9", "1000000000")]
    [InlineData("1E10", "1E+10")]
    [InlineData("12345678901", "1.23456789E+10")]
    [InlineData("1E62", "1E+62")]
    [InlineData("0.001", ".001")]
    [InlineData("2.5E-3", ".0025")]
    [InlineData("1E-10", ".0000000001")]
    [InlineData("0.333333333333", ".3333333333")]
    public void F80EWritesTheNumberAsTextAt1930(string number, string text)
    {
        using var rom = new BasicRom12();
        // the buffer is copied out, as PRINT USR writes its own number there afterwards
        rom.Run(End(Begin().PushConstant(D).Call(0xf80e).LdHl(0x1930).LdDe(0x6100).LdBc(32).Db(0xed, 0xb0)), Constants(number));
        Assert.Equal(StackStart(rom) - StackSize, rom.SavedIy); // the number stays
        Assert.Equal(text, Encoding.ASCII.GetString(rom.Read(0x6101, rom.Peek(0x6100))));
    }

    [Fact]
    public void FEBAPrintsANumberFF19PrintsHlAndFE79PrintsInlineText()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Call(0xfeba).PushConstant(D + 7).Call(0xfeba).LdHl(1234).Call(0xff19)
            .Call(0xfe79).Db(3, (byte)'X', (byte)'Y', (byte)'Z')), Constants("12", "-3.5"));
        Assert.Equal(StackStart(rom) - 2 * StackSize, rom.SavedIy); // FEBAh leaves the number on the stack
        Assert.Contains(rom.Screen, r => r.StartsWith(" 12 -3.5 1234 XYZ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"HI THERE\",X", "HI THERE", 10)]
    [InlineData("  ABC,DEF", "ABC", 5)]
    [InlineData("\"\"", "", 2)]
    public void F8A1ReadsAQuotedOrPlainItemFromTextAtHl(string text, string expected, int consumed)
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().LdHl(D).Call(0xf8a1)), [.. Encoding.ASCII.GetBytes(text), 0xff, 0]);
        Assert.Equal(expected, TopString(rom));
        Assert.Equal(D + consumed, rom.SavedHl);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Built-in functions: argument on the stack, called after their own CALL EA68h / EA75h
    // ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0xeaec, "-2.5", 2.5)]
    [InlineData(0xeaf7, "1", 0.785398163397)]
    [InlineData(0xeba7, "0", 1.0)]
    [InlineData(0xebb8, "1", 2.71828182846)]
    [InlineData(0xecaf, "-2.5", -3.0)]
    [InlineData(0xed21, "10", 2.30258509299)]
    [InlineData(0xee3e, "-7", -1.0)]
    [InlineData(0xee5e, "1", 0.841470984808)]
    [InlineData(0xeeca, "2", 1.41421356237)]
    [InlineData(0xeffb, "1", 1.55740772465)]
    public void NumericFunctionsTakeTheirArgumentFromTheStack(int entry, string argument, double expected)
    {
        using var rom = new BasicRom12();
        AssertNear(expected, RunNumber(rom, Begin().PushConstant(D).Call(entry), Constants(argument)));
    }

    [Fact]
    public void ByteFunctionsTakeTheirArgumentFromTheStack()
    {
        using var rom = new BasicRom12();
        rom.Poke(0x6e00, 0x5a);
        AssertNumber("90", RunNumber(rom, Begin().PushConstant(D).Call(0xedc9), Constants("28160"))); // PEEK(6E00h)
        Assert.True(RunNumber(rom, Begin().PushConstant(D).Call(0xec74), Constants("0")).ToDouble() is >= 0 and <= 255); // IN
        Assert.True(RunNumber(rom, Begin().PushConstant(D).Call(0xecee), Constants("0")).ToDouble() is >= 0 and <= 65535); // IO
    }

    [Fact]
    public void StringFunctions()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin().PushConstant(D).Call(0xeb8b)), Constants("65"));
        Assert.Equal("A", TopString(rom)); // CHR$
        rom.Run(End(Begin().PushConstant(D).Call(0xef97)), Constants("12"));
        Assert.Equal("12", TopString(rom)); // STR$ has no leading space
        rom.Run(End(Begin().PushConstant(D).Call(0xef97)), Constants("-1.5"));
        Assert.Equal("-1.5", TopString(rom));

        AssertNumber("5", RunNumber(rom, Begin().LdHl(D).Call(0xfa7c).Call(0xed0a), Text("HELLO"))); // LEN
        AssertNumber("12.5", RunNumber(rom, Begin().LdHl(D).Call(0xfa7c).Call(0xf040), Text("12.5"))); // VAL
        AssertNumber("65", RunNumber(rom, Begin().LdHl(D).Call(0xfa7c).Call(0xedaf), Text("ABC"))); // ORD

        rom.Run(End(Begin().LdHl(D).Call(0xfa7c).Call(0xedaf)), Text(""));
        Assert.True(Failed(rom, "Bad argument"));
    }

    [Fact]
    public void StringDollarInnerEntryTakesCountAndCharacterOnTheCpuStack()
    {
        using var rom = new BasicRom12();
        // return address, then AF with the count in A, then AF with the character in A
        rom.Run(End(Begin().PushLabel("back").LdA(3).Db(0xf5).LdA('*').Db(0xf5).Jp(0xefd7).Label("back")));
        Assert.Equal("***", TopString(rom));
    }

    [Fact]
    public void FunctionsWithoutArgument()
    {
        using var rom = new BasicRom12();
        Assert.Equal(TvcBasicNumber.Create("314159265359", 0, false), RunNumber(rom, Begin().Call(0xede3))); // PI
        AssertNumber("12", RunNumber(rom, Begin().Call(0xf09e))); // VERNUM

        double random = RunNumber(rom, Begin().Call(0xedf2)).ToDouble(); // RND
        Assert.InRange(random, 0.0, 1.0);

        double dice = RunNumber(rom, Begin().PushConstant(D).Call(0xee05), Constants("10")).ToDouble(); // RND(10)
        Assert.InRange(dice, 1.0, 10.0);
        Assert.Equal(Math.Floor(dice), dice);

        rom.Run(End(Begin().Call(0xec8c))); // INKEY$ with no key down
        Assert.Equal("", TopString(rom));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Errors
    // ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void FD5CPrintsTheErrorMessageForANumber()
    {
        string[] messages =
        [
            "Not understood", "Line missing", "Argument missing", "Bad argument", "Bad subscript", "No memory", "No DATA",
            "No FOR", "No GOSUB", "Cannot CONTINUE", "Cannot divide by 0", "Cannot READ", "Overflow", "Type mismatch",
            "Variable declared twice", "Bad file", "BASIC corrupted",
        ];

        using var rom = new BasicRom12();
        for (int n = 1; n <= messages.Length; n++)
        {
            rom.Machine.PowerOn();
            rom.Run(new Z80Code().LdA(n).Jp(0xfd5c));
            Assert.Contains($"*** {messages[n - 1]}.", rom.Screen);
        }

        rom.Machine.PowerOn();
        rom.Run(new Z80Code().LdA(0x85).Jp(0xfd5c));
        Assert.Contains("*** System error 133.", rom.Screen);
    }

    [Fact]
    public void LowRamVectorsAreTheRomCopy()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin()));
        Assert.Equal(Convert.FromHexString("E17EB7E500000000C8E1C35CFD"), rom.Read(0x0008, 13)); // RST 08h, RST 10h
        Assert.Equal(Convert.FromHexString("C382FB321F00F7A1C9"), rom.Read(0x0018, 9)); // RST 18h, SYSCALL_A
    }

    [Fact]
    public void TheRst10hErrorVectorCanBeRedirected()
    {
        using var rom = new BasicRom12();
        // point the JP at 0013h to a handler that keeps A, puts the vector back and goes on to FD5Ch
        rom.Run(new Z80Code()
            .LdHlLabel("handler").StoreHl(0x0013)
            .PushConstant(D).PushConstant(D + 7).Rst18(0x01)
            .Ret()
            .Label("handler").StoreA(0x6e00).LdHl(0xfd5c).StoreHl(0x0013).Jp(0xfd5c), Constants("1", "0"));
        Assert.Equal(11, rom.Peek(0x6e00));
        Assert.Equal(0xfd5c, rom.PeekWord(0x0013));
        Assert.Contains("*** Cannot divide by 0.", rom.Screen);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // F914h, the number literal reader, against TvcBasicNumber.TryParse
    // ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void F914ReadsLiteralsAsTvcBasicNumberParses()
    {
        var literals = new List<string>
        {
            "0", "1", "-1", "+7", "  12", ".5", "5.", "0.0001", "123456789012345", "9999999999", "99999999999",
            "12345678909", "1E10", "1E+10", "1E-10", "-2.5E3", "9.99999999999E62", "1E62", "1E63", "1E-63", "1E-64", "1E-65", "9E-65", "1E-66", "0.1E-63", "0.01E-63",
            "0.00000000001E-55", "1000000000000E50", "0E99", "0E62", "0E63", "0E64", "0E70", "0.001E64", "0.01E64", "0.1E64", "00E63", "0.0E63", "0E-99", "3.", "00012.3400",
        };

        var random = new Random(1234);
        while (literals.Count < 3 * 128)
        {
            literals.Add(RandomLiteral(random));
        }

        using var rom = new BasicRom12();
        for (int start = 0; start < literals.Count; start += 128)
        {
            List<string> batch = literals.GetRange(start, Math.Min(128, literals.Count - start));
            CheckF914Batch(rom, batch);
        }
    }

    private static string RandomLiteral(Random random)
    {
        var text = new StringBuilder();
        if (random.Next(4) == 0)
        {
            text.Append('-');
        }

        int digits = random.Next(1, 15);
        int point = random.Next(-1, digits + 1);
        for (int i = 0; i < digits; i++)
        {
            if (i == point)
            {
                text.Append('.');
            }

            text.Append((char)('0' + random.Next(10)));
        }

        if (random.Next(3) == 0)
        {
            text.Append('E').Append(random.Next(2) == 0 ? "-" : "").Append(random.Next(70).ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private static void CheckF914Batch(BasicRom12 rom, List<string> literals)
    {
        const int results = BasicRom12.ResultAddress;
        const int slot = 12;

        var data = new List<byte>();
        var offsets = new List<int>();
        foreach (string literal in literals)
        {
            offsets.Add(data.Count);
            data.AddRange(Encoding.ASCII.GetBytes(literal));
            data.Add(0);
        }

        Z80Code code = Begin();
        for (int i = 0; i < literals.Count; i++)
        {
            int result = results + i * slot;
            code.LdHl(D + offsets[i]).Call(0xf914)
                .Db(0xf5, 0xc1) // PUSH AF, POP BC
                .Db(0x78).StoreA(result) // A
                .Db(0x79).StoreA(result + 1) // F
                .Db(0x30, 11) // JR NC: no number
                .Db(0xfd, 0xe5, 0xe1) // PUSH IY, POP HL
                .LdDe(result + 2).LdBc(StackSize).Db(0xed, 0xb0)
                .LdIyFrom(SavedIyAddress);
        }

        rom.Run(code.LdIyFrom(SavedIyAddress).Ret(), [.. data], 120);

        var failures = new List<string>();
        for (int i = 0; i < literals.Count; i++)
        {
            int result = results + i * slot;
            byte a = rom.Peek(result);
            bool read = (rom.Peek(result + 1) & Carry) != 0;
            bool romOverflow = (a & 0x80) != 0;
            bool parsed = TvcBasicNumber.TryParse(literals[i], out TvcBasicNumber number, out bool overflow);
            if (!read)
            {
                failures.Add($"{literals[i]}: F914h read no number");
            }
            else if (!parsed && !overflow)
            {
                failures.Add($"{literals[i]}: TryParse read no number");
            }
            else if (overflow != romOverflow)
            {
                failures.Add($"{literals[i]}: overflow ROM {romOverflow}, TryParse {overflow}");
            }
            else if (!overflow)
            {
                TvcBasicNumber fromRom = TvcBasicNumber.FromStack(rom.Read(result + 2, StackSize));
                if (!number.Equals(fromRom))
                {
                    failures.Add($"{literals[i]}: ROM {fromRom}, TryParse {number}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Variables and the way back to BASIC
    // ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void VariablesChainDownFromChainWithTheirTypesAndLayouts()
    {
        using var rom = new BasicRom12();
        rom.Machine.Core.Memory.LoadProgram(PortableTvcBasicProgram.Tokenize(
            "10 A=1.5:S$=\"HI\"\n20 DIM T(2,3)\n30 T(1,2)=7:T(2,1)=5:T(0,1)=3\n"));
        rom.Machine.Type(KeyboardText.Parse("RUN\n"));
        rom.Machine.Session.RunFrames(50);

        var variables = new Dictionary<string, (byte Type, int Data)>();
        int entry = rom.PeekWord(0x1724);
        while (entry != 0xf094 && variables.Count < 10) // the first variable links to the ROM's own names
        {
            int length = rom.Peek(entry + 2);
            string name = Encoding.ASCII.GetString(rom.Read(entry + 3, length));
            variables[name] = (rom.Peek(entry + 3 + length), entry + 4 + length);
            entry = rom.PeekWord(entry);
        }

        Assert.Equal(["T", "S$", "A"], variables.Keys);

        Assert.Equal(0x82, variables["A"].Type);
        Assert.Equal(TvcBasicNumber.Parse("1.5").ToVariable(), rom.Read(variables["A"].Data, 6));

        Assert.Equal(0x80, variables["S$"].Type);
        Assert.Equal([18, 2, (byte)'H', (byte)'I'], rom.Read(variables["S$"].Data, 4)); // maximum length 18 by default

        // array: dimensions, the size of each (largest index + 1), then the elements with the last index fastest
        (byte type, int data) = variables["T"];
        Assert.Equal(0x03, type);
        Assert.Equal([2, 3, 0, 4, 0], rom.Read(data, 5));
        TvcBasicNumber Element(int i, int j) => TvcBasicNumber.FromVariable(rom.Read(data + 5 + (i * 4 + j) * 6, 6));
        AssertNumber("7", Element(1, 2));
        AssertNumber("5", Element(2, 1));
        AssertNumber("3", Element(0, 1));
        Assert.True(Element(1, 0).IsZero);
        Assert.Equal(data + 5 + 12 * 6, rom.PeekWord(0x1726)); // TOP is just past the last variable
    }

    [Fact]
    public void IfUsrThenEndRunsCodeWithoutPrintingAndTheCodeCanRaiseTop()
    {
        using var rom = new BasicRom12();
        PortableProgramStorage storage = PortableTvcBasicProgram.Tokenize("1 IF USR(6703) THEN END\n");
        int length = storage.Length;
        Array.Clear(storage.Data, length, 0x40 - length);

        // at 1A2Fh: move TOP past this code, mark that it ran, return 0
        byte[] code = [0x21, 0x40, 0x1a, 0x22, 0x26, 0x17, 0x3e, 0x5a, 0x32, 0x00, 0x6e, 0x21, 0x00, 0x00, 0xc9];
        code.CopyTo(storage.Data, 0x40);
        storage.Length = (ushort)(0x40 + code.Length);
        rom.Machine.Core.Memory.LoadProgram(storage);

        rom.Machine.Type(KeyboardText.Parse("RUN\n"));
        rom.Machine.Session.RunFrames(50);
        Assert.Equal(0x5a, rom.Peek(0x6e00));
        string[] screen = rom.Screen.Where(r => r.Length > 0).ToArray();
        int run = Array.LastIndexOf(screen, "RUN");
        Assert.Equal(["RUN", "ok"], screen[run..]);

        rom.Machine.Type(KeyboardText.Parse("Q=5:PRINT Q\n"));
        rom.Machine.Session.RunFrames(50);
        Assert.Equal(code, rom.Read(0x1a2f, code.Length));
        Assert.True(rom.PeekWord(0x1726) > 0x1a40);
    }

    [Fact]
    public void NamesAreNotCaseSensitive()
    {
        using var rom = new BasicRom12();
        rom.Run(End(Begin()));
        rom.Machine.Type(KeyboardText.Parse("ab=5:PRINT AB;Ab\n"));
        rom.Machine.Session.RunFrames(30);
        Assert.Contains(" 5  5", rom.Screen);
    }
}
