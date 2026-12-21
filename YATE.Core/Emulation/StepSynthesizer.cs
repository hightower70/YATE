using System.Numerics;
using System.Runtime.InteropServices;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

/// <summary>
/// Turns the steps of a sound chip into samples. A step lies anywhere between two samples and is drawn without the
/// frequencies that the samples cannot hold; taking the level at each sample instead makes false tones of them.
/// The output is late by half of the kernel, 0.4 ms, and has no constant part, like that of the real machine.
/// After the AudioSynth of FreeTVC. In integers, so that it is the same on every computer and never drifts.
/// </summary>
public sealed class StepSynthesizer : IPortableTvcState
{
    /// <summary>The places between two samples where a step can be.</summary>
    public const int Phases = 512;

    private const int Taps = 32;
    private const int KernelBits = 14;
    private const double Cutoff = 0.41; // of the sample rate: 18 kHz, and nothing is left at the half of it

    /// <summary>The constant part follows the level with a time constant of 512 samples, so the output starts at 14 Hz.</summary>
    private const int AverageBits = 9;

    private static readonly int[] s_kernel = CreateKernel();

    private readonly int[] _steps = new int[256]; // still to add, from _position
    private int _position;
    private int _level;
    private int _sum;
    private long _average;

    public void Reset()
    {
        Array.Clear(_steps);
        _position = 0;
        _level = 0;
        _sum = 0;
        _average = 0;
    }

    public void SyncState(StateArchive archive)
    {
        if (archive.Format < 2)
        {
            if (archive.IsLoading)
            {
                Reset();
            }

            return;
        }

        archive.Sync(ref _level);
        archive.Sync(ref _sum);
        archive.Sync(ref _average);
        if (archive.IsLoading)
        {
            Array.Clear(_steps);
            _position = 0;
        }

        archive.Sync(_steps.AsSpan(_position, Taps));
    }

    /// <summary>The phase of a time after the last sample.</summary>
    /// <param name="length">From one sample to the next.</param>
    public static int GetPhase(long time, long length) => (int)Math.Clamp(time * Phases / length, 0, Phases - 1);

    public void SetLevel(int level, int phase) => AddStep(level - _level, phase);

    /// <summary>For several sources; their steps can come in any order.</summary>
    public void AddStep(int delta, int phase)
    {
        if (delta == 0)
        {
            return;
        }

        _level += delta;
        ReadOnlySpan<Vector<int>> kernel = MemoryMarshal.Cast<int, Vector<int>>(s_kernel.AsSpan(phase * Taps, Taps));
        Span<Vector<int>> steps = MemoryMarshal.Cast<int, Vector<int>>(_steps.AsSpan(_position, Taps));
        for (int i = 0; i < steps.Length; i++)
        {
            steps[i] += kernel[i] * delta;
        }
    }

    public int NextSample()
    {
        _sum += _steps[_position];
        _steps[_position++] = 0;
        if (_position > _steps.Length - Taps)
        {
            _steps.AsSpan(_position).CopyTo(_steps);
            _steps.AsSpan(_position).Clear();
            _position = 0;
        }

        int average = (int)(_average >> AverageBits);
        _average += _sum - average;

        return (_sum - average + (1 << (KernelBits - 1))) >> KernelBits;
    }

    /// <summary>For each phase the samples of an impulse with a Blackman window. Their sum is exactly one.</summary>
    private static int[] CreateKernel()
    {
        const double half = Taps / 2.0;
        var kernel = new int[Phases * Taps];
        var taps = new double[Taps];
        for (int phase = 0; phase < Phases; phase++)
        {
            for (int i = 0; i < Taps; i++)
            {
                double x = i + 0.5 - half - (double)phase / Phases;
                double angle = 2 * Math.PI * Cutoff * x;
                double window = Math.Abs(x) >= half ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * x / half) + 0.08 * Math.Cos(2 * Math.PI * x / half);
                taps[i] = window * (angle == 0 ? 1 : Math.Sin(angle) / angle);
            }

            // Rounding the running sum keeps the total.
            double sum = taps.Sum();
            double running = 0;
            int done = 0;
            for (int i = 0; i < Taps; i++)
            {
                running += taps[i];
                int next = (int)Math.Round(running / sum * (1 << KernelBits));
                kernel[phase * Taps + i] = next - done;
                done = next;
            }
        }

        return kernel;
    }
}
