using System.Globalization;
using System.Numerics;
using YATE.Core.Emulation;

namespace YATE.Automation.Capture;

/// <param name="Frequency">In Hz.</param>
public readonly record struct SoundNote(double Start, double Length, double Frequency)
{
    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>Semitones as in MIDI: 69 is A4, 440 Hz.</summary>
    public double Pitch => 69 + 12 * Math.Log2(Frequency / 440);

    public string Name
    {
        get
        {
            int note = (int)Math.Round(Pitch);

            return $"{Names[(note % 12 + 12) % 12]}{(int)Math.Floor(note / 12.0) - 1}";
        }
    }

    public int Cents => (int)Math.Round(100 * (Pitch - Math.Round(Pitch)));

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"{Start,7:0.00} s  {Name,-4} {Frequency,7:0.0} Hz ({Cents:+0;-0;0} cents)  for {Length:0.00} s");
}

/// <summary>
/// Describes sound in words and as a picture, for models that cannot listen. The notes are measured in the samples, so
/// expansion cards count too. Only one note at a time is found; in a chord it is the common base note or nothing.
/// </summary>
public static class SoundAnalysis
{
    public const int SpectrogramWidth = 800;
    public const int SpectrogramHeight = 256;
    public const double SpectrogramLowest = 55;
    public const double SpectrogramHighest = 14080;

    private const int SampleRate = PortableTvcSound.DefaultSampleRate;
    private const int WindowLength = 2048;
    private const int Hop = SampleRate / 100;
    private const double SilenceLevel = 100;
    private const double MinClarity = 0.85;
    private const double MaxDrift = 0.4; // semitones inside one note
    private const int MinNoteHops = 3;

    /// <summary>
    /// The notes in order. Times are exact to about 0.02 s. A note that is started again without a pause cannot be told
    /// from a longer one.
    /// </summary>
    public static IReadOnlyList<SoundNote> FindNotes(ReadOnlySpan<short> samples)
    {
        var notes = new List<SoundNote>();
        var pitches = new List<double>();
        int first = 0;
        int hops = samples.Length / Hop;
        for (int hop = 0; hop <= hops; hop++)
        {
            double? frequency = hop < hops ? MeasureFrequency(samples, hop * Hop + Hop / 2) : null;
            double pitch = frequency is { } f ? 12 * Math.Log2(f) : double.NaN;
            if (pitches.Count > 0 && !(Math.Abs(pitch - Median(pitches)) < MaxDrift))
            {
                if (pitches.Count >= MinNoteHops)
                {
                    notes.Add(new SoundNote(first * 0.01, pitches.Count * 0.01, Math.Pow(2, Median(pitches) / 12)));
                }

                pitches.Clear();
            }

            if (frequency is not null)
            {
                if (pitches.Count == 0)
                {
                    first = hop;
                }

                pitches.Add(pitch);
            }
        }

        return notes;
    }

    /// <summary>Loudest sample as a part of full scale, from 0 to 1, without a constant level.</summary>
    public static double Peak(ReadOnlySpan<short> samples)
    {
        int peak = 0;
        for (int start = 0; start < samples.Length; start += WindowLength)
        {
            ReadOnlySpan<short> window = samples.Slice(start, Math.Min(WindowLength, samples.Length - start));
            short low = short.MaxValue;
            short high = short.MinValue;
            foreach (short sample in window)
            {
                low = Math.Min(low, sample);
                high = Math.Max(high, sample);
            }

            peak = Math.Max(peak, (high - low) / 2);
        }

        return peak / 32768.0;
    }

    /// <summary>
    /// A PNG with time from left to right and pitch from bottom to top, one octave every 32 rows; the thin lines are the
    /// notes A1 to A9. Louder is brighter.
    /// </summary>
    public static byte[] DrawSpectrogram(ReadOnlySpan<short> samples)
    {
        var pixels = new int[SpectrogramWidth * SpectrogramHeight];
        var spectrum = new Complex[WindowLength];
        double octaves = Math.Log2(SpectrogramHighest / SpectrogramLowest);
        for (int x = 0; x < SpectrogramWidth; x++)
        {
            int start = (int)((x + 0.5) * samples.Length / SpectrogramWidth) - WindowLength / 2;
            for (int i = 0; i < WindowLength; i++)
            {
                int index = start + i;
                double sample = index >= 0 && index < samples.Length ? samples[index] / 32768.0 : 0;
                spectrum[i] = sample * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / WindowLength));
            }

            Transform(spectrum);
            for (int y = 0; y < SpectrogramHeight; y++)
            {
                double from = Bin(SpectrogramHeight - 1 - y);
                double to = Bin(SpectrogramHeight - y);
                double magnitude = 0;
                for (int bin = (int)Math.Round(from); bin <= Math.Max(Math.Round(from), to); bin++)
                {
                    magnitude = Math.Max(magnitude, spectrum[bin].Magnitude * 4 / WindowLength);
                }

                double level = Math.Clamp(1 + Math.Log10(magnitude + 1e-9) / 3.5, 0, 1); // 70 dB
                bool line = (SpectrogramHeight - 1 - y) % (int)(SpectrogramHeight / octaves) == 0;
                pixels[y * SpectrogramWidth + x] = Heat(line ? Math.Max(level, 0.18) : level);
            }
        }

        return PngWriter.Write(pixels, SpectrogramWidth, SpectrogramHeight);

        double Bin(int row) =>
            SpectrogramLowest * Math.Pow(2, octaves * row / SpectrogramHeight) * WindowLength / SampleRate;
    }

    /// <summary>
    /// McLeod's method: the first strong peak of the normalised autocorrelation is the period, which is then measured
    /// over as many periods as fit, so that high notes are exact too.
    /// </summary>
    private static double? MeasureFrequency(ReadOnlySpan<short> samples, int center)
    {
        int start = Math.Clamp(center - WindowLength / 2, 0, Math.Max(0, samples.Length - WindowLength));
        ReadOnlySpan<short> window = samples.Slice(start, Math.Min(WindowLength, samples.Length - start));
        int length = window.Length;
        double mean = 0;
        foreach (short sample in window)
        {
            mean += (double)sample / length;
        }

        var spectrum = new Complex[2 * WindowLength];
        var energy = new double[length + 1];
        for (int i = 0; i < length; i++)
        {
            double value = window[i] - mean;
            spectrum[i] = value;
            energy[i + 1] = energy[i] + value * value;
        }

        if (length < WindowLength / 2 || Math.Sqrt(energy[length] / length) < SilenceLevel || IsMiddleSilent(window))
        {
            return null;
        }

        Transform(spectrum);
        for (int i = 0; i < spectrum.Length; i++)
        {
            spectrum[i] = spectrum[i].Magnitude * spectrum[i].Magnitude;
        }

        Transform(spectrum); // of a real, even spectrum this is the inverse, apart from the scale
        int maxLag = length / 2;
        var correlation = new double[maxLag + 2];
        for (int lag = 0; lag < correlation.Length; lag++)
        {
            double sum = energy[length - lag] + energy[length] - energy[lag];
            correlation[lag] = sum <= 0 ? 0 : 2 * spectrum[lag].Real / spectrum.Length / sum;
        }

        int from = 1;
        while (from < maxLag && correlation[from] > 0)
        {
            from++;
        }

        double best = 0;
        for (int lag = from; lag <= maxLag; lag++)
        {
            best = Math.Max(best, correlation[lag]);
        }

        if (best < MinClarity)
        {
            return null;
        }

        for (int lag = from; lag <= maxLag; lag++)
        {
            // The period of a high note is rarely a whole number of samples, which lowers its own peak but not that of
            // some multiple; a square wave loses up to 2 / period.
            if (correlation[lag] >= 0.95 * best - 2.0 / lag && correlation[lag] >= correlation[lag - 1] && correlation[lag] >= correlation[lag + 1])
            {
                return SampleRate / RefinePeriod(correlation, lag, maxLag);
            }
        }

        return null;
    }

    private static double RefinePeriod(double[] correlation, int lag, int maxLag)
    {
        double period = lag + PeakOffset(correlation, lag);
        for (int count = 2; count * period < maxLag - 2; count++)
        {
            int guess = (int)Math.Round(count * period);
            int peak = guess;
            for (int i = guess - 2; i <= guess + 2; i++)
            {
                if (correlation[i] > correlation[peak])
                {
                    peak = i;
                }
            }

            period = (peak + PeakOffset(correlation, peak)) / count;
        }

        return period;
    }

    private static double PeakOffset(double[] values, int index)
    {
        double curve = values[index - 1] - 2 * values[index] + values[index + 1];

        return curve >= 0 ? 0 : Math.Clamp(0.5 * (values[index - 1] - values[index + 1]) / curve, -0.5, 0.5);
    }

    /// <summary>The window is longer than a hop, so a short pause has to be looked for in its middle.</summary>
    private static bool IsMiddleSilent(ReadOnlySpan<short> window)
    {
        short low = short.MaxValue;
        short high = short.MinValue;
        foreach (short sample in window.Slice((window.Length - Hop) / 2, Hop))
        {
            low = Math.Min(low, sample);
            high = Math.Max(high, sample);
        }

        return high - low < SilenceLevel;
    }

    private static double Median(List<double> values)
    {
        double[] sorted = values.ToArray();
        Array.Sort(sorted);

        return sorted[sorted.Length / 2];
    }

    private static int Heat(double level)
    {
        int red = (int)(255 * Math.Clamp(level * 3 - 1, 0, 1));
        int green = (int)(255 * Math.Clamp(level * 3 - 2, 0, 1));
        int blue = (int)(255 * Math.Clamp(level < 0.5 ? level * 2 : level < 0.8 ? 2.5 - level * 3 : level * 5 - 4, 0, 1));

        return red << 16 | green << 8 | blue;
    }

    /// <summary>Fourier transform in place. The length must be a power of two.</summary>
    private static void Transform(Complex[] data)
    {
        for (int i = 1, j = 0; i < data.Length; i++)
        {
            int bit = data.Length >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (data[i], data[j]) = (data[j], data[i]);
            }
        }

        for (int size = 2; size <= data.Length; size *= 2)
        {
            Complex step = Complex.FromPolarCoordinates(1, -2 * Math.PI / size);
            for (int start = 0; start < data.Length; start += size)
            {
                Complex factor = 1;
                for (int i = start; i < start + size / 2; i++)
                {
                    Complex odd = data[i + size / 2] * factor;
                    data[i + size / 2] = data[i] - odd;
                    data[i] += odd;
                    factor *= step;
                }
            }
        }
    }
}
