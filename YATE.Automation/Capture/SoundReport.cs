using System.Globalization;
using System.Text;
using YATE.Core.Emulation;

namespace YATE.Automation.Capture;

/// <summary>Recorded sound in words.</summary>
public static class SoundReport
{
    private const double SilentPeak = 0.005;

    /// <param name="start">Time of the first sample in seconds.</param>
    public static string DescribeSound(short[] samples, double start, int maxNotes)
    {
        double peak = SoundAnalysis.Peak(samples);
        string header = Format($"{Duration(samples):0.00} s of sound from {start:0.00} s.");
        if (peak < SilentPeak)
        {
            return $"{header} Silence.";
        }

        header += Format($" Loudness {100 * peak:0} % of the maximum.");
        IReadOnlyList<SoundNote> notes = SoundAnalysis.FindNotes(samples);
        if (notes.Count == 0)
        {
            return $"{header} No clear pitch: noise, a chord, samples or clicks.";
        }

        string more = notes.Count > maxNotes ? $"\nand {notes.Count - maxNotes} more" : string.Empty;

        return $"{header} {notes.Count} notes:\n{string.Join('\n', notes.Take(maxNotes).Select(note => note with { Start = note.Start + start }))}{more}";
    }

    public static string DescribeSpectrogram(short[] samples, double start) => Format(
        $"Spectrogram: {start:0.00} s to {start + Duration(samples):0.00} s from left to right, {SoundAnalysis.SpectrogramLowest} Hz (A1) at the bottom to {SoundAnalysis.SpectrogramHighest} Hz (A9) at the top, a thin line at every A.");

    public static string DescribeWrites(IEnumerable<SoundRegisterWrite> writes, double start, int maxWrites)
    {
        var text = new StringBuilder("Writes to the sound ports:");
        byte pitchLow = 0;
        byte control = 0;
        int count = 0;
        foreach (SoundRegisterWrite write in writes)
        {
            pitchLow = write.Port == 4 ? write.Value : pitchLow;
            control = write.Port == 5 ? write.Value : control;
            if (write.Time >= start && ++count <= maxWrites)
            {
                text.Append(Format($"\n{write.Time,8:0.0000} s  {write.Port:X2} = {write.Value:X2}  {DescribePort(write.Port, write.Value, pitchLow, control)}"));
            }
        }

        if (count > maxWrites)
        {
            text.Append($"\nand {count - maxWrites} more; use seconds to see only the last ones");
        }

        return count == 0 ? "There were no writes to the sound ports." : text.ToString();
    }

    /// <summary>
    /// The pitch needs two writes, so the first of them usually gives a frequency that is heard for a moment only.
    /// </summary>
    /// <param name="pitchLow">The value of port 04h after the write.</param>
    /// <param name="control">The value of port 05h after the write.</param>
    public static string DescribePort(byte port, byte value, byte pitchLow, byte control) => port switch
    {
        4 or 5 when (control & 0x10) == 0 => "tone off",
        4 or 5 => Format($"tone on, pitch {(control & 0xf) << 8 | pitchLow:X3} = {PortableTvcSound.CalculateBaudRate(pitchLow, control) / 8:0.0} Hz"),
        _ => $"volume {value >> 2 & 0xf}"
    };

    private static double Duration(short[] samples) => (double)samples.Length / PortableTvcSound.DefaultSampleRate;

    private static string Format(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
