using YATE.Core.Emulation.Chips;

namespace YATE.Expansion.TVC256k;

/// <summary>Immutable snapshot of the card state shown in the status pane.</summary>
public sealed record Tvc256kStatusSnapshot(
    string ActiveDrive,
    string MemoryU2,
    string MemoryU3,
    int RomBank,
    SidDebugSnapshot Sid,
    short[] WaveformSamples,
    IReadOnlyList<Tvc256kSpriteSnapshot> Sprites);

/// <summary>
/// One sprite's state for the status pane, including its current phase image rendered to a
/// 24x21 Bgra32 buffer (0 = transparent) so the pane can show a preview.
/// </summary>
public sealed record Tvc256kSpriteSnapshot(
    int Index,
    bool Enabled,
    int X,
    int Y,
    int Phase,
    bool SixteenColor,
    int Color,
    bool Foreground,
    int[] Image);

/// <summary>
/// Bridges the running card to its (separately created) status pane. The running expansion installs
/// a snapshot provider on install and removes it on removal; the pane pulls a fresh snapshot on a
/// timer. The vSID mixed output is pushed here as a waveform ring buffer for the oscilloscope.
/// </summary>
public static class Tvc256kStatusStore
{
    private const int WaveformBufferSize = 2048;

    private static readonly object SyncRoot = new();
    private static readonly short[] WaveformBuffer = new short[WaveformBufferSize];
    private static int _waveformWriteIndex;
    private static bool _waveformWrapped;

    private static Func<Tvc256kStatusSnapshot>? _provider;

    public static void SetProvider(Func<Tvc256kStatusSnapshot> provider) => _provider = provider;

    public static void ClearProvider(Func<Tvc256kStatusSnapshot> provider)
    {
        if (ReferenceEquals(_provider, provider))
        {
            _provider = null;
        }

        Reset();
    }

    public static void AppendWaveformSample(short sample)
    {
        lock (SyncRoot)
        {
            WaveformBuffer[_waveformWriteIndex++] = sample;
            if (_waveformWriteIndex >= WaveformBuffer.Length)
            {
                _waveformWriteIndex = 0;
                _waveformWrapped = true;
            }
        }
    }

    public static Tvc256kStatusSnapshot? CreateSnapshot()
    {
        Tvc256kStatusSnapshot? core;
        try
        {
            core = _provider?.Invoke();
        }
        catch
        {
            core = null;
        }

        return core is null ? null : core with { WaveformSamples = SnapshotWaveform() };
    }

    private static void Reset()
    {
        lock (SyncRoot)
        {
            _waveformWriteIndex = 0;
            _waveformWrapped = false;
            Array.Clear(WaveformBuffer, 0, WaveformBuffer.Length);
        }
    }

    private static short[] SnapshotWaveform()
    {
        lock (SyncRoot)
        {
            int length = _waveformWrapped ? WaveformBuffer.Length : _waveformWriteIndex;
            short[] waveform = new short[length];
            if (length == 0)
            {
                return waveform;
            }

            if (_waveformWrapped)
            {
                int tailLength = WaveformBuffer.Length - _waveformWriteIndex;
                Array.Copy(WaveformBuffer, _waveformWriteIndex, waveform, 0, tailLength);
                Array.Copy(WaveformBuffer, 0, waveform, tailLength, _waveformWriteIndex);
            }
            else
            {
                Array.Copy(WaveformBuffer, waveform, length);
            }

            return waveform;
        }
    }
}
