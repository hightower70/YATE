#nullable enable

using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Debugging;

/// <summary>
/// The way to the present as steps back over calls see it. It is told of every instruction from some moment on, and keeps
/// where each began; when a call or an interrupt has returned, it forgets what happened inside. The end of it is where a
/// step back goes.
/// <para>
/// Calls are matched with their returns by the return address, because a routine may take it off the stack, and arguments
/// with it, and make calls of its own before it returns.
/// </para>
/// </summary>
/// <param name="keepsCall">Whether to keep the inside of a call that a return at this address ends; null for never.</param>
internal sealed class WayBack(Func<ushort, bool>? keepsCall)
{
    /// <param name="Place">The moment before the instruction.</param>
    public readonly record struct Step(HistoryPlace Place, ushort Address);

    /// <param name="Stack">SP before the call.</param>
    /// <param name="Length">Of the way when the call was made, with the call.</param>
    private readonly record struct OpenCall(ushort ReturnAddress, int Stack, int Length);

    // The ROM's calls are followed by up to this much data, which they skip when they return
    private const int MaxInlineData = 64;

    // Calls that were left without a return stay open; do not search all of them
    private const int MaxSearchedCalls = 256;

    private readonly List<Step> _steps = new();
    private readonly List<OpenCall> _calls = new();
    private int _highestStack = -1;

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<Step> Steps => _steps;

    /// <param name="afterCall">For a call, which may not have been taken, the address behind it.</param>
    /// <param name="returned">The instruction is a return, which may not have been taken.</param>
    /// <param name="stack">SP after the instruction, before the interrupt if there was one. The same for <paramref name="next"/>.</param>
    public void Add(Step step, int stackBefore, ushort? afterCall, bool returned, int stack, ushort next, bool interrupted)
    {
        _highestStack = Math.Max(_highestStack, stackBefore);
        _steps.Add(step);
        if (afterCall is { } returnAddress && stack == stackBefore - 2)
        {
            _calls.Add(new OpenCall(returnAddress, stackBefore, _steps.Count));
        }
        else if (returned && !(stack == stackBefore && next == (ushort)(step.Address + 1))) // not a RET cc not taken
        {
            Return(step.Address, stack, next);
        }

        if (interrupted)
        {
            _calls.Add(new OpenCall(next, stack, _steps.Count));
        }
    }

    private void Return(ushort address, int stack, ushort next)
    {
        int index = FindCall(stack, call => call.ReturnAddress == next);
        if (index < 0)
        {
            index = FindCall(stack, call => (ushort)(next - call.ReturnAddress) <= MaxInlineData);
        }

        if (index >= 0)
        {
            int length = _calls[index].Length;
            _calls.RemoveRange(index, _calls.Count - index);
            if (keepsCall?.Invoke(address) != true && length < _steps.Count)
            {
                _steps.RemoveRange(length, _steps.Count - length);
            }
        }
        else if (stack > _highestStack && keepsCall?.Invoke(address) != true)
        {
            // From a call made before the first instruction told
            _steps.Clear();
            _calls.Clear();
            _highestStack = stack;
        }

        // Otherwise it is a jump by a pushed address, or JP (HL)
    }

    private int FindCall(int stack, Predicate<OpenCall> isMatch)
    {
        for (int i = _calls.Count - 1; i >= Math.Max(0, _calls.Count - MaxSearchedCalls); i--)
        {
            if (stack >= _calls[i].Stack && isMatch(_calls[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
