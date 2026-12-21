#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <summary>What the ports of the TVC do.</summary>
public static class TvcPortNames
{
    private static readonly string[] s_videoRegisters =
    [
        "characters per line", "characters shown", "horizontal retrace", "retrace widths", "rows", "extra lines", "rows shown",
        "vertical retrace", "interlace", "lines per row", "cursor start line", "cursor end line", "start address high", "start address low",
        "cursor address high", "cursor address low", "light pen high", "light pen low"
    ];

    public static string Describe(PortAccess access)
    {
        int port = PortableTvcPorts.Decode(access.Address);

        return port switch
        {
            >= 0x10 and < 0x50 => $"card slot {(port >> 4) - 1}, register {port & 0x0f:X}",
            >= 0x50 and < 0x58 => "tape output",
            >= 0x60 and < 0x64 when access.IsWrite => $"palette colour {port & 3}",
            0x70 when access.IsWrite => $"6845: select {DescribeVideoRegister(access.Value & 0x1f)}",
            0x71 => $"6845: {DescribeVideoRegister(access.VideoRegister)}",
            _ => (access.IsWrite, port) switch
            {
                (true, 0x00) => "border colour",
                (true, 0x01) => "printer data",
                (true, 0x02) => "memory pages",
                (true, 0x03) => "keyboard row, card page",
                (true, 0x04) => "pitch, low byte",
                (true, 0x05) => "pitch, sound on, tape motor",
                (true, 0x06) => "graphics mode, volume, printer strobe",
                (true, 0x07) => "clear cursor/sound interrupt",
                (true, 0x0f) => "video memory pages",
                (true, >= 0x58 and < 0x5c) => $"clear interrupt of card slot {port & 3}",
                (false, 0x58) => "keyboard columns",
                (false, 0x59) => "interrupts, tape input, printer",
                (false, 0x5a) => "card types",
                (false, 0x5b) => "restart sound period",
                _ => "unused"
            }
        };
    }

    private static string DescribeVideoRegister(int register) =>
        register < s_videoRegisters.Length ? $"R{register}, {s_videoRegisters[register]}" : $"R{register}, unused";
}
