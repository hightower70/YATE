#nullable enable

namespace YATE.Core.Emulation.Debugging;

public enum PictureMarkKind
{
    Out,
    In,
    CursorInterrupt,
    SoundInterrupt,

    /// <summary>A card requested it, perhaps together with the cursor or the sound.</summary>
    CardInterrupt
}

/// <summary>A port access or an interrupt where the beam was then, in the picture's pixels.</summary>
/// <param name="Row">Of the 288 rows; the display shows each twice.</param>
/// <param name="IsThisFrame">It came in the frame the beam is drawing, not in the one before.</param>
public readonly record struct PictureMark(PictureMarkKind Kind, int X, int Row, bool IsThisFrame, string Text, TvcAddress Code);

/// <summary>The marks of the last whole frame and of the one being drawn, as the debugger logged them.</summary>
public static class PictureMarks
{
    /// <param name="outside">How many came while the beam was outside the picture.</param>
    public static IReadOnlyList<PictureMark> Collect(PortableTvcCore core, TvcDebugger debugger, out int outside)
    {
        PortableTvcVideo video = core.Video;
        (int line, int character) = core.Beam;
        ulong now = core.TotalTStates;
        ulong frame = (ulong)video.TotalLines * PortableTvcVideo.LineTStates;
        ulong thisFrame = now - Math.Min(now, (ulong)(line * PortableTvcVideo.LineTStates + character * 2));
        ulong from = thisFrame - Math.Min(thisFrame, frame);
        var marks = new List<PictureMark>();
        int missed = 0;
        void Add(PictureMarkKind kind, int beamLine, int beamCharacter, ulong time, string text, TvcAddress code)
        {
            if (video.GetPicturePosition(beamLine, beamCharacter) is { } at)
            {
                marks.Add(new PictureMark(kind, at.X, at.Row, time >= thisFrame, text, code));
            }
            else
            {
                missed++;
            }
        }

        // The log merges an instruction's repeats into the first; enough are kept for a busy frame.
        foreach (PortAccess access in debugger.PortLog.GetNewest(20_000))
        {
            if (access.TStates >= from)
            {
                Add(access.IsWrite ? PictureMarkKind.Out : PictureMarkKind.In, access.Line, access.Character, access.TStates,
                    $"line {access.Line}, character {access.Character}: {(access.IsWrite ? "OUT" : "IN")} {access.Port:X2}h {(access.IsWrite ? "←" : "→")} {access.Value:X2}h ({access.Description}), from {access.PC:X4}" +
                    (access.Count > 1 ? $", {access.Count} times" : string.Empty),
                    access.Location);
            }
        }

        foreach (InterruptEntry entry in debugger.InterruptLog.GetSince(from))
        {
            Add(GetKind(entry.Sources), entry.Line, entry.Character, entry.TStates,
                $"line {entry.Line}, character {entry.Character}: interrupt by the {entry.SourceText}, the program goes on at {entry.ReturnAddress:X4}",
                core.Memory.Locate(entry.ReturnAddress));
        }

        outside = missed;

        return marks;
    }

    private static PictureMarkKind GetKind(TvcInterruptSources sources) =>
        sources >= TvcInterruptSources.Slot0 ? PictureMarkKind.CardInterrupt
        : sources == TvcInterruptSources.Sound ? PictureMarkKind.SoundInterrupt
        : PictureMarkKind.CursorInterrupt;
}
