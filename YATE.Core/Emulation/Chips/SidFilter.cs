using System;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Chips;

/// <summary>
/// The SID analog filter, ported from reSID 0.16 (Dag Lem, GPL). A state-variable filter
/// (low-/band-/high-pass) with resonance and per-voice routing, driven by the 6581's characteristic
/// non-linear cutoff curve (including the famous FC=1023/1024 discontinuity), or the 8580's nearly straight one. It is clocked once per
/// SID cycle alongside the oscillators and envelopes.
/// <para>
/// The real TVC256k++ vSID is documented as filter-less; this is an optional enhancement for
/// authentic SID-music playback and is only engaged when enabled in the card configuration.
/// </para>
/// </summary>
internal sealed class SidFilter : IPortableTvcState
{
    private const int TableSize = 2048;

    // 6581 cutoff calibration {FC, Hz}. The endpoints are repeated so the spline has tangents at the
    // borders, and FC=1023/1024 is repeated to force the 6581's abrupt cutoff drop (its "filter jump").
    private static readonly int[,] Points6581 =
    {
        { 0, 220 }, { 0, 220 }, { 128, 230 }, { 256, 250 }, { 384, 300 }, { 512, 420 },
        { 640, 780 }, { 768, 1600 }, { 832, 2300 }, { 896, 3200 }, { 960, 4300 }, { 992, 5000 },
        { 1008, 5400 }, { 1016, 5700 }, { 1023, 6000 }, { 1023, 6000 }, { 1024, 4600 }, { 1024, 4600 },
        { 1032, 4800 }, { 1056, 5300 }, { 1088, 6000 }, { 1120, 6600 }, { 1152, 7200 }, { 1280, 9500 },
        { 1408, 12000 }, { 1536, 14500 }, { 1664, 16000 }, { 1792, 17100 }, { 1920, 17700 },
        { 2047, 18000 }, { 2047, 18000 }
    };

    // The 8580's {FC, Hz}, both ends repeated
    private static readonly int[,] Points8580 =
    {
        { 0, 0 }, { 0, 0 }, { 128, 800 }, { 256, 1600 }, { 384, 2500 }, { 512, 3300 }, { 640, 4100 }, { 768, 4800 },
        { 896, 5600 }, { 1024, 6500 }, { 1152, 7500 }, { 1280, 8400 }, { 1408, 9200 }, { 1536, 9800 }, { 1664, 10500 },
        { 1792, 11000 }, { 1920, 11700 }, { 2047, 12500 }, { 2047, 12500 }
    };

    private static readonly int[] Cutoffs6581 = BuildCutoffTable(Points6581);
    private static readonly int[] Cutoffs8580 = BuildCutoffTable(Points8580);

    private int[] _f0 = Cutoffs6581; // cutoff frequency (Hz) per 11-bit FC

    private uint _clock = 985337;

    private int _fc;         // 0..2047 cutoff index
    private int _res;        // 0..15 resonance
    private int _filt;       // routing: bit0=voice1, bit1=voice2, bit2=voice3, bit3=ext
    private int _mode;       // bit0=LP, bit1=BP, bit2=HP (from MODE/VOL bits 4-6)
    private bool _voice3Off;

    private int _vlp, _vbp, _vhp, _vnf;
    private int _w0Ceil1;
    private int _1024DivQ;

    public SidFilter()
    {
        SetW0();
        SetQ();
    }

    public void SetModel(bool is8580)
    {
        _f0 = is8580 ? Cutoffs8580 : Cutoffs6581;
        SetW0();
    }

    public void SetClock(uint clock)
    {
        _clock = clock == 0 ? 985337 : clock;
        SetW0();
    }

    public void Reset()
    {
        _fc = 0;
        _res = 0;
        _filt = 0;
        _mode = 0;
        _voice3Off = false;
        ResetState();
        SetW0();
        SetQ();
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _fc, 0, TableSize - 1);
        archive.Sync(ref _res);
        archive.Sync(ref _filt);
        archive.Sync(ref _mode);
        archive.Sync(ref _voice3Off);
        archive.Sync(ref _vlp);
        archive.Sync(ref _vbp);
        archive.Sync(ref _vhp);
        archive.Sync(ref _vnf);
        if (archive.IsLoading)
        {
            SetW0();
            SetQ();
        }
    }

    /// <summary>Clears just the running filter state (used when the filter is switched on).</summary>
    public void ResetState() => _vlp = _vbp = _vhp = _vnf = 0;

    public void WriteFcLo(byte value)
    {
        _fc = (_fc & 0x7F8) | (value & 0x07);
        SetW0();
    }

    public void WriteFcHi(byte value)
    {
        _fc = ((value << 3) & 0x7F8) | (_fc & 0x07);
        SetW0();
    }

    public void WriteResFilt(byte value)
    {
        _res = (value >> 4) & 0x0F;
        _filt = value & 0x0F;
        SetQ();
    }

    public void WriteModeVol(byte value)
    {
        _mode = (value >> 4) & 0x07;
        _voice3Off = (value & 0x80) != 0;
    }

    /// <summary>Clocks the filter one SID cycle with the three centred 20-bit voice outputs.</summary>
    public void Clock(int voice1, int voice2, int voice3)
    {
        // Voice 3 is silenced by MODE/VOL bit 7 only when it is NOT routed through the filter.
        if (_voice3Off && (_filt & 0x04) == 0)
        {
            voice3 = 0;
        }

        int vi = 0;
        int vnf = 0;
        if ((_filt & 0x01) != 0) { vi += voice1; } else { vnf += voice1; }
        if ((_filt & 0x02) != 0) { vi += voice2; } else { vnf += voice2; }
        if ((_filt & 0x04) != 0) { vi += voice3; } else { vnf += voice3; }
        _vnf = vnf;

        // State-variable filter step (delta_t = 1 cycle). Products widened to long to keep full
        // 20-bit voice precision (reSID scales down by 7 bits to fit 32-bit ints; the result is
        // identical up to a constant factor since the filter is linear).
        _vbp -= (int)(((long)_w0Ceil1 * _vhp) >> 20);
        _vlp -= (int)(((long)_w0Ceil1 * _vbp) >> 20);
        _vhp = (int)(((long)_vbp * _1024DivQ) >> 10) - _vlp - vi;
    }

    /// <summary>The mixed filtered + non-filtered signal (20-bit scale, before master volume).</summary>
    public int Output()
    {
        int vf = 0;
        if ((_mode & 0x01) != 0) vf += _vlp;
        if ((_mode & 0x02) != 0) vf += _vbp;
        if ((_mode & 0x04) != 0) vf += _vhp;
        return _vnf + vf;
    }

    private void SetW0()
    {
        const double twoPi = 2.0 * Math.PI;
        // reSID uses 1.048576 = 2^20/1e6 for a 1 MHz clock; scale by 2^20/clock for the vSID clock so
        // the per-cycle integration step (>>20) is correct for our exact clock rate.
        double scale = (double)(1 << 20) / _clock;
        double w0 = twoPi * _f0[_fc] * scale;
        double w0Max1 = twoPi * 16000.0 * scale; // clamp to 16 kHz to keep the 1-cycle filter stable
        _w0Ceil1 = (int)(w0 <= w0Max1 ? w0 : w0Max1);
    }

    private void SetQ()
    {
        _1024DivQ = (int)(1024.0 / (0.707 + (1.0 * _res / 0x0F)));
    }

    // --- cutoff tables (reSID cubic spline through the points) ---

    private static int[] BuildCutoffTable(int[,] points)
    {
        var table = new int[TableSize];
        int count = points.GetLength(0);
        // reSID iterates p0..p3 over the points, plotting each p1->p2 segment, stopping when p2 hits
        // the final (repeated) endpoint.
        for (int i = 0; i <= count - 4; i++)
        {
            InterpolateSegment(points, i, table);
        }

        return table;
    }

    private static void InterpolateSegment(int[,] points, int i, int[] table)
    {
        double x0 = points[i, 0], y0 = points[i, 1];
        double x1 = points[i + 1, 0], y1 = points[i + 1, 1];
        double x2 = points[i + 2, 0], y2 = points[i + 2, 1];
        double x3 = points[i + 3, 0], y3 = points[i + 3, 1];

        if (x1 == x2)
        {
            return; // zero-width segment at a discontinuity
        }

        double k1, k2;
        if (x0 == x1 && x2 == x3)
        {
            k1 = k2 = (y2 - y1) / (x2 - x1); // both ends repeated: straight line
        }
        else if (x0 == x1)
        {
            k2 = (y3 - y1) / (x3 - x1); // first point repeated: f''(x1) = 0
            k1 = (3 * (y2 - y1) / (x2 - x1) - k2) / 2;
        }
        else if (x2 == x3)
        {
            k1 = (y2 - y0) / (x2 - x0); // last point repeated: f''(x2) = 0
            k2 = (3 * (y2 - y1) / (x2 - x1) - k1) / 2;
        }
        else
        {
            k1 = (y2 - y0) / (x2 - x0);
            k2 = (y3 - y1) / (x3 - x1);
        }

        PlotCubic(x1, y1, x2, y2, k1, k2, table);
    }

    private static void PlotCubic(double x1, double y1, double x2, double y2, double k1, double k2, int[] table)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double a = ((k1 + k2) - 2 * dy / dx) / (dx * dx);
        double b = ((k2 - k1) / dx - 3 * (x1 + x2) * a) / 2;
        double c = k1 - (3 * x1 * a + 2 * b) * x1;
        double d = y1 - ((x1 * a + b) * x1 + c) * x1;

        for (double x = x1; x <= x2; x += 1.0)
        {
            double y = ((a * x + b) * x + c) * x + d;
            int index = (int)x;
            if ((uint)index < TableSize)
            {
                table[index] = y < 0 ? 0 : (int)y;
            }
        }
    }
}
