#nullable enable

using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

/// <summary>
/// The way for cards to use the host computer: its files, disks, mice and joysticks. The <see cref="MachineHistory"/>
/// keeps what the host answered. When it runs the machine again, the card gets the same answers and the host is not asked,
/// so nothing is written to a file twice.
/// </summary>
public sealed class PortableTvcHostInput
{
    internal MachineHistory? History { get; set; }

    /// <summary>The machine is going through its past. Cards must not show or do anything outside the machine.</summary>
    public bool IsReplaying => History?.IsReplaying == true;

    /// <summary>Call it when the user has exchanged something in a card: the past before that cannot be repeated.</summary>
    public void ForgetPast() => History?.Clear();

    /// <summary>
    /// Asks the host. A card must ask in the same order whenever it is in the same state, and must not change the answer.
    /// </summary>
    /// <param name="ask">Reads or changes something of the host. An exception is not kept, so it has to be part of the answer.</param>
    public byte[] Read(Func<byte[]> ask)
    {
        if (IsReplaying)
        {
            return History!.NextAnswer() ?? [];
        }

        byte[] answer = ask();
        History?.RecordAnswer(answer.Length == 0 ? null : answer);

        return answer;
    }

    /// <summary>Asks for a value that is nearly always the same. Only answers that differ from the expected one take up memory.</summary>
    public byte Read(Func<byte> ask, byte expected)
    {
        if (IsReplaying)
        {
            return History!.NextAnswer()?[0] ?? expected;
        }

        byte answer = ask();
        History?.RecordAnswer(answer == expected ? null : [answer]);

        return answer;
    }
}
