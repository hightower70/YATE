using System;
using System.Collections.Generic;
using System.Linq;

namespace YATE.AvaloniaHost.Platform;

public enum FrameBlending
{
    /// <summary>Blends unless the display refreshes at a whole multiple of the TVC's rate (about 50 or 100 Hz).</summary>
    Automatic,
    On,
    Off
}

/// <summary>
/// The TVC draws about 49.8 frames a second, so a 60 Hz display has to show every fifth frame twice, and scrolling jerks.
/// The blender keeps a clock in the machine's time that moves by whole refreshes of the display, and gives the share of
/// the newer of the two frames around it, so that motion is even. The clock follows the frames a little more than one
/// frame behind, so that a frame that comes a few milliseconds late is not waited for.
/// </summary>
/// <summary>A frame's time in the machine and when the host got it, both in seconds.</summary>
public readonly record struct FrameTime(double Time, double Host);

/// <summary>What to draw: the newer frame, the older one if any, and the newer one's share.</summary>
public readonly record struct FrameMix(double Newer, double? Older, double Share);

public sealed class FrameBlender
{
    public const double TvcFrameRate = 49.76; // 314 lines of 64 µs with the ROM's CRTC setting
    private const int Samples = 32;
    private const int Offsets = 50;
    private const double Lag = 1.25 / TvcFrameRate;

    private readonly Queue<double> _intervals = new();
    private readonly Queue<double> _offsets = new(); // the machine's time minus the host's, as frames came
    private double? _lastTick;
    private double? _lastRender;
    private double _lastFrame = double.NaN;
    private double _lastFrameHost;
    private double _clock = double.NaN;

    /// <summary>Seconds between two refreshes of the display, once a few have been seen.</summary>
    public double? RefreshPeriod { get; private set; }

    public double? RefreshRate => 1 / RefreshPeriod;

    /// <summary>Call it on every refresh the display asked for, with its time in seconds.</summary>
    public void NoteRefresh(double seconds)
    {
        if (_lastTick is { } last && seconds - last is > 0.002 and < 0.05)
        {
            _intervals.Enqueue(seconds - last);
            if (_intervals.Count > Samples)
            {
                _intervals.Dequeue();
            }

            if (_intervals.Count >= 8)
            {
                RefreshPeriod = _intervals.Order().ElementAt(_intervals.Count / 2);
            }
        }

        _lastTick = seconds;
    }

    /// <summary>The display's rate is no whole multiple of the TVC's, within 3 %.</summary>
    public bool Blends(FrameBlending mode)
    {
        if (mode != FrameBlending.Automatic || RefreshRate is not { } rate)
        {
            return mode == FrameBlending.On;
        }

        double multiple = rate / TvcFrameRate;
        return Math.Abs(multiple - Math.Round(multiple)) > 0.03 * multiple;
    }

    /// <summary>
    /// Moves the clock to a render at <paramref name="seconds"/> of the host, and picks the two frames around it.
    /// </summary>
    /// <param name="frames">The frames there are, oldest first, all from one run of the machine; at least one.</param>
    public FrameMix Advance(double seconds, IReadOnlyList<FrameTime> frames, int sharpness)
    {
        FrameTime newest = frames[^1];
        NoteFrame(newest);
        double period = RefreshPeriod ?? 1 / 60.0;
        if (_lastRender is { } last && !double.IsNaN(_clock))
        {
            _clock += Math.Round((seconds - last) / period) * period;
        }

        _lastRender = seconds;

        // Where the clock should be, from the earliest frames lately: a slow pull keeps the steps even, a jump only when far off.
        double target = seconds + _offsets.Max() - Lag;
        double drift = target - _clock;
        _clock = double.IsNaN(_clock) || Math.Abs(drift) > 1.5 / TvcFrameRate ? target : _clock + drift * 0.02;

        if (_clock >= newest.Time || frames.Count == 1)
        {
            return new FrameMix(newest.Time, null, 1);
        }

        for (int i = frames.Count - 1; i > 0; i--)
        {
            FrameTime older = frames[i - 1];
            if (_clock >= older.Time)
            {
                double share = (_clock - older.Time) / (frames[i].Time - older.Time);
                return new FrameMix(frames[i].Time, older.Time, Shape(share, sharpness));
            }
        }

        return new FrameMix(frames[0].Time, null, 1);
    }

    /// <summary>The clock has reached the newest frame: nothing changes until the next one comes.</summary>
    public bool IsAtNewest(double newest) => _clock >= newest;

    private void NoteFrame(FrameTime frame)
    {
        if (frame.Time == _lastFrame)
        {
            return;
        }

        if (frame.Host - _lastFrameHost > 0.1 || frame.Time < _lastFrame)
        {
            _offsets.Clear(); // the machine was stopped, or went back
            _clock = double.NaN;
        }

        _lastFrame = frame.Time;
        _lastFrameHost = frame.Host;
        _offsets.Enqueue(frame.Time - frame.Host);
        if (_offsets.Count > Offsets)
        {
            _offsets.Dequeue();
        }
    }

    /// <summary>
    /// With sharpness only the middle of the way is mixed, so that each frame is shown alone around its own time.
    /// 0 % mixes all the way, 100 % never.
    /// </summary>
    public static double Shape(double share, int sharpness)
    {
        if (sharpness >= 100)
        {
            return share < 0.5 ? 0 : 1;
        }

        return Math.Clamp((share - 0.5) / (1 - sharpness / 100.0) + 0.5, 0, 1);
    }
}
