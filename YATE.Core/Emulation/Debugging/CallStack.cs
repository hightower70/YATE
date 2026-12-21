#nullable enable

namespace YATE.Core.Emulation.Debugging;

/// <param name="StackAddress">Where the return address is stored.</param>
/// <param name="CallAddress">The call instruction.</param>
/// <param name="Target">The routine that was called, or null if the call goes through a register.</param>
public sealed record CallStackEntry(ushort StackAddress, ushort ReturnAddress, ushort CallAddress, ushort? Target);

/// <summary>
/// Finds the calls that led to the current instruction. The Z80 keeps no list of them, so this takes every word on the
/// stack that follows a CALL or RST. A number that was pushed can look like one, so an entry can be wrong.
/// </summary>
public static class CallStack
{
    private const int MaxWords = 256;
    private const byte Rst30 = 0xf7;

    public static IReadOnlyList<CallStackEntry> Read(PortableTvcCore core, int maxEntries = 32)
    {
        var entries = new List<CallStackEntry>();
        int stack = core.Cpu.Registers.SP;
        for (int i = 0; i < MaxWords && stack < 0xffff && entries.Count < maxEntries; i++, stack += 2)
        {
            ushort value = core.Memory.PeekWord((ushort)stack);
            if (FindCall(core.Memory, value) is { } call)
            {
                entries.Add(new CallStackEntry((ushort)stack, value, call.Address, call.Target));
            }
        }

        return entries;
    }

    private static (ushort Address, ushort Target)? FindCall(PortableTvcMemory memory, ushort returnAddress)
    {
        ushort call = (ushort)(returnAddress - 3);
        byte opcode = memory.Peek(call);
        if (opcode == 0xcd || (opcode & 0xc7) == 0xc4)
        {
            return (call, memory.PeekWord((ushort)(call + 1)));
        }

        // The ROM moves the return address past the function number that follows RST 30h.
        for (int length = 1; length <= 2; length++)
        {
            call = (ushort)(returnAddress - length);
            opcode = memory.Peek(call);
            if (opcode == Rst30 || (length == 1 && (opcode & 0xc7) == 0xc7 && opcode != 0xff))
            {
                return (call, (ushort)(opcode & 0x38));
            }
        }

        return null;
    }
}
