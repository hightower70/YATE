#nullable enable

namespace YATE.Core.Emulation.Files.TapeDecoding;

/// <summary>Which band-pass filter cleans a recording before it is decoded.</summary>
public enum TapeFilter
{
    /// <summary>No filter.</summary>
    None,

    /// <summary>A Butterworth band-pass of 1-3 kHz: quick, with a wide roll-off; for the audio input.</summary>
    Fast,

    /// <summary>A Chebyshev band-pass of 1-3 kHz with 64 taps: a narrow roll-off; for WAV files.</summary>
    Strong
}

/// <summary>
/// The first two stages of TVCTape (Laszlo Arvai, BSD licence): a band-pass filter, then a level control that sees 64
/// samples ahead. Until the decoder hears a leading signal it only silences the noise; then it brings every period to
/// the same height. Samples are 16-bit at 44.1 kHz.
/// </summary>
public sealed class TapeSignalCleaner(TapeFilter filter)
{
    private const int LookAhead = 64;
    private const int InputAmplitude = 32000;
    private const int TargetAmplitude = 32000;
    private const int HighThreshold = 4096;
    private const int LowThreshold = 2;
    private const int NoiseKillerSilenceLength = 5;

    // WinFilter's Butterworth, order 2, 1-3 kHz at 44 kHz, 16-bit coefficients
    private static readonly int[] FastA = [10231, 0, -20462, 0, 10231];
    private static readonly int[] FastB = [4096, -14300, 19145, -11666, 2737];
    private const int FastGain = 128;

    // WinFilter's Chebyshev, order 5, 1-3 kHz at 44 kHz, ripple 1 dB, 64 taps
    private static readonly int[] StrongTaps =
    [
        4354, 3860, 2932, 1679, 277, -1056, -2106, -2700, -2742, -2249, -1354, -296, 612, 1039, 696, -600, -2875, -5968,
        -9529, -13051, -15939, -17592, -17507, -15366, -11115, -5000, 2440, 10428, 18039, 24337, 28511, 30054, 28511,
        24337, 18039, 10428, 2440, -5000, -11115, -15366, -17507, -17592, -15939, -13051, -9529, -5968, -2875, -600, 696,
        1039, 612, -296, -1354, -2249, -2742, -2700, -2106, -1056, 277, 1679, 2932, 3860, 4354, 4383
    ];
    private const int StrongGain = 262144;

    private enum Slope
    {
        Unknown,
        Rising,
        Falling,
        Constant
    }

    private readonly long[] _fastY = new long[5];
    private readonly int[] _fastX = new int[5];
    private readonly int[] _strongX = new int[StrongTaps.Length];

    private readonly int[] _envelope = new int[LookAhead];
    private readonly int[] _buffer = new int[LookAhead];
    private int _index;
    private int _lastPeak;
    private Slope _previousSlope = Slope.Unknown;
    private int _previousSample;
    private int _peakThreshold = HighThreshold;
    private bool _isLevelControl;
    private int _silenceLength;

    public TapeFilter Filter => filter;

    /// <summary>
    /// The decoder has heard a leading signal: from now on every period is brought to the same height. Without one only
    /// the noise is silenced.
    /// </summary>
    public bool IsLevelControl
    {
        get => _isLevelControl;
        set
        {
            _isLevelControl = value;
            _peakThreshold = value ? LowThreshold : HighThreshold;
        }
    }

    /// <returns>The sample of 64 samples before, filtered and at its level.</returns>
    public int Process(int sample) => ControlLevel(Filter switch
    {
        TapeFilter.Fast => FilterFast(sample),
        TapeFilter.Strong => FilterStrong(sample),
        _ => sample
    });

    private int FilterFast(int sample)
    {
        for (int n = 4; n > 0; n--)
        {
            _fastX[n] = _fastX[n - 1];
            _fastY[n] = _fastY[n - 1];
        }

        _fastX[0] = sample;
        long y = (long)FastA[0] * _fastX[0];
        for (int n = 1; n <= 4; n++)
        {
            y += (long)FastA[n] * _fastX[n] - FastB[n] * _fastY[n];
        }

        _fastY[0] = y / FastB[0];

        return (int)(_fastY[0] / FastGain);
    }

    private int FilterStrong(int sample)
    {
        Array.Copy(_strongX, 0, _strongX, 1, _strongX.Length - 1);
        _strongX[0] = sample;
        long y = 0;
        for (int n = 0; n < StrongTaps.Length; n++)
        {
            y += (long)StrongTaps[n] * _strongX[n];
        }

        return (int)(y / StrongGain);
    }

    private int ControlLevel(int sample)
    {
        int output = _envelope[_index] == 0 ? 0 : (short)((long)_buffer[_index] * TargetAmplitude / _envelope[_index]);
        DetectEnvelope(sample);
        _buffer[_index] = sample;
        _index = (_index + 1) % LookAhead;

        return output;
    }

    private void DetectEnvelope(int sample)
    {
        int peakIndex = (_index + LookAhead - 1) % LookAhead;
        Slope slope = _previousSample > sample ? Slope.Falling : _previousSample < sample ? Slope.Rising : Slope.Constant;
        bool isPeak = false;
        int peak = 0;
        if (_previousSample > 0 && _previousSlope == Slope.Rising && slope == Slope.Falling && _previousSample > _peakThreshold)
        {
            isPeak = true;
            peak = _previousSample;
        }

        if (_previousSample < 0 && _previousSlope == Slope.Falling && slope == Slope.Rising && -_previousSample > _peakThreshold)
        {
            isPeak = true;
            peak = -_previousSample;
        }

        if (_isLevelControl)
        {
            if (isPeak)
            {
                SetEnvelope(peak, peakIndex);
                _lastPeak = peakIndex;
            }
        }
        else if (isPeak)
        {
            // The noise killer: no level control, only a cut below the threshold
            if (peak < _peakThreshold)
            {
                peak = 0;
            }
            else
            {
                peak = Math.Max(peak, InputAmplitude);
                _silenceLength = 0;
            }

            SetEnvelope(peak, peakIndex);
            _lastPeak = peakIndex;
        }
        else if (Math.Abs(sample) < _peakThreshold)
        {
            _silenceLength++;
            if (_silenceLength == NoiseKillerSilenceLength)
            {
                SetEnvelope(0, peakIndex);
                _lastPeak = peakIndex;
            }

            if (_silenceLength > NoiseKillerSilenceLength)
            {
                _envelope[peakIndex] = 0;
                _lastPeak = peakIndex;
            }
        }

        // No peak for a whole buffer: no gain
        if (_lastPeak == (_index + 1) % LookAhead)
        {
            SetEnvelope(0, peakIndex);
            _lastPeak = peakIndex;
        }

        _previousSample = sample;
        if (slope is Slope.Rising or Slope.Falling)
        {
            _previousSlope = slope;
        }
    }

    // A straight line from the last peak to this one, but never below a sample on the way
    private void SetEnvelope(int peak, int peakIndex)
    {
        int steps = _lastPeak < peakIndex ? peakIndex - _lastPeak : LookAhead - _lastPeak + peakIndex;
        int start = _envelope[_lastPeak] == 0 ? 32767 : _envelope[_lastPeak];
        int index = _lastPeak;
        for (int step = 0; index != peakIndex; step++)
        {
            int envelope = start + (peak - start) * step / steps;
            int level = Math.Abs(_buffer[index]);
            if (level > _peakThreshold && envelope < level)
            {
                envelope = level;
            }

            _envelope[index] = envelope;
            index = (index + 1) % LookAhead;
        }

        _envelope[index] = peak;
    }
}
