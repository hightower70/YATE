using Xunit;
using YATE.Core.Emulation.Basic;

namespace YATE.Tests;

/// <summary>The BCD number format of TVC BASIC 1.2 without the ROM; BasicRomContractTests checks it against F914h.</summary>
public sealed class TvcBasicNumberTests
{
    [Theory]
    [InlineData("1", 0x40)]
    [InlineData("0.5", 0x3f)]
    [InlineData("-3.25", 0xc0)]
    [InlineData("1337", 0x43)]
    public void ConstantsEndWithTheExponentByteAndReadBack(string text, byte exponent)
    {
        byte[] constant = TvcBasicNumber.Parse(text).ToConstant();
        Assert.Equal(TvcBasicNumber.ConstantSize, constant.Length);
        Assert.Equal(exponent, constant[6]);
        TvcBasicNumber back = TvcBasicNumber.FromConstant(constant);
        Assert.Equal(TvcBasicNumber.Parse(text), back);
    }

    [Fact]
    public void TheMantissaBytesAreInMemoryOrder()
    {
        // 1337 = 1.337E3: digits 133700000000, stored lowest pair first
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x37, 0x13, 0x43 }, TvcBasicNumber.Parse("1337").ToConstant());
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x50, 0x32, 0xc0 }, TvcBasicNumber.Parse("-3.25").ToConstant());
    }

    [Fact]
    public void StackEntriesHaveAnIdentifierAndAGuardByte()
    {
        byte[] stack = TvcBasicNumber.Parse("12").ToStack();
        Assert.Equal(new byte[] { 0x09, 0x00, 0x00, 0x00, 0x00, 0x00, 0x12, 0x00, 0x41 }, stack);
        Assert.Equal(TvcBasicNumber.Parse("12"), TvcBasicNumber.FromStack(stack));
    }

    [Fact]
    public void ZeroIsAllZeroBytes()
    {
        Assert.True(TvcBasicNumber.Parse("0").IsZero);
        Assert.Equal(new byte[9] { 0x09, 0, 0, 0, 0, 0, 0, 0, 0 }, TvcBasicNumber.Zero.ToStack());
        Assert.Equal(new byte[6], TvcBasicNumber.Zero.ToVariable());
        Assert.Equal("0", TvcBasicNumber.Zero.ToString());
    }

    [Theory]
    [InlineData("333333333349", "33333333330000")]
    [InlineData("333333333350", "34333333330000")]
    [InlineData("999999999950", "00000000101000")] // rounds up into the next power
    public void VariablesKeepTenDigitsRoundedFromTheLowestPair(string digits, string expectedHex)
    {
        TvcBasicNumber number = TvcBasicNumber.Create(digits, -1, false);
        byte[] variable = number.ToVariable();
        Assert.Equal(TvcBasicNumber.VariableSize, variable.Length);
        byte[] expected = Convert.FromHexString(expectedHex)[..5];
        Assert.Equal(expected, variable[..5]);
        Assert.Equal(digits == "999999999950" ? 0x40 : 0x3f, variable[5]);
    }

    [Theory]
    [InlineData("12345678901234", "1.23456789E13")] // 10 digits kept, the rest cut
    [InlineData("  -12.5", "-1.25E1")]
    [InlineData("+7", "7")]
    [InlineData(".5", "5E-1")]
    [InlineData("5.", "5")]
    [InlineData("2.5E-3", "2.5E-3")]
    [InlineData("1E+10", "1E10")]
    [InlineData("9.99999999999E62", "9.999999999E62")]
    [InlineData("1E-64", "1E-64")]
    [InlineData("1E-65", "0")]
    [InlineData("0E63", "0")]
    public void ParseReadsLiteralsAsF914hDoes(string text, string expected)
    {
        Assert.Equal(expected, TvcBasicNumber.Parse(text).ToString());
    }

    [Theory]
    [InlineData("1E63")]
    [InlineData("10E62")]
    [InlineData("0E64")]
    public void ParseReportsOverflowAsTheRomDoes(string text)
    {
        Assert.False(TvcBasicNumber.TryParse(text, out _, out bool overflow));
        Assert.True(overflow);
        Assert.Throws<OverflowException>(() => TvcBasicNumber.Parse(text));
    }

    [Fact]
    public void ParseRejectsTextWithoutDigits()
    {
        Assert.False(TvcBasicNumber.TryParse("E5", out _, out bool overflow));
        Assert.False(overflow);
        Assert.Throws<FormatException>(() => TvcBasicNumber.Parse("."));
    }

    [Fact]
    public void ValuesConvertToDecimalAndDouble()
    {
        Assert.Equal(-3.25m, TvcBasicNumber.Parse("-3.25").ToDecimal());
        Assert.Equal(1e-10, TvcBasicNumber.Parse("1E-10").ToDouble());
    }
}
