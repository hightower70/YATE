using YATE.Core.Emulation.Debug;

namespace YATE.Expansion.SoundMagic;

public sealed class SoundMagicDebugSnapshot
{
    public static readonly SoundMagicDebugSnapshot Empty = new(
        0xff,
        3,
        0,
        0,
        0,
        0,
        0,
        null,
        null,
        null,
        []);

    public SoundMagicDebugSnapshot(
        byte pageRegister,
        int pageIndex,
        byte lastSnWrite,
        byte lastSaaControl,
        byte lastSaaAddress,
        byte lastYmControl,
        byte lastYmData,
        SN76489DebugSnapshot? sn76489,
        SAA1099DebugSnapshot? saa1099,
        YM3812DebugSnapshot? ym3812,
        short[] waveformSamples)
    {
        PageRegister = pageRegister;
        PageIndex = pageIndex;
        LastSnWrite = lastSnWrite;
        LastSaaControl = lastSaaControl;
        LastSaaAddress = lastSaaAddress;
        LastYmControl = lastYmControl;
        LastYmData = lastYmData;
        Sn76489 = sn76489;
        Saa1099 = saa1099;
        Ym3812 = ym3812;
        WaveformSamples = waveformSamples;
    }

    public byte PageRegister { get; }
    public int PageIndex { get; }
    public byte LastSnWrite { get; }
    public byte LastSaaControl { get; }
    public byte LastSaaAddress { get; }
    public byte LastYmControl { get; }
    public byte LastYmData { get; }
    public SN76489DebugSnapshot? Sn76489 { get; }
    public SAA1099DebugSnapshot? Saa1099 { get; }
    public YM3812DebugSnapshot? Ym3812 { get; }
    public short[] WaveformSamples { get; }
}

internal static class SoundMagicDebugStateStore
{
    private const int WaveformBufferSize = 2048;
    private static readonly object SyncRoot = new();
    private static readonly short[] WaveformBuffer = new short[WaveformBufferSize];

    private static byte _pageRegister = 0xff;
    private static int _pageIndex = 3;
    private static byte _lastSnWrite;
    private static byte _lastSaaControl;
    private static byte _lastSaaAddress;
    private static byte _lastYmControl;
    private static byte _lastYmData;
    private static SN76489DebugSnapshot? _sn76489;
    private static SAA1099DebugSnapshot? _saa1099;
    private static YM3812DebugSnapshot? _ym3812;
    private static int _waveformWriteIndex;
    private static bool _waveformWrapped;

    public static void Reset()
    {
        lock (SyncRoot)
        {
            _pageRegister = 0xff;
            _pageIndex = 3;
            _lastSnWrite = 0;
            _lastSaaControl = 0;
            _lastSaaAddress = 0;
            _lastYmControl = 0;
            _lastYmData = 0;
            _sn76489 = null;
            _saa1099 = null;
            _ym3812 = null;
            _waveformWriteIndex = 0;
            _waveformWrapped = false;
            Array.Clear(WaveformBuffer, 0, WaveformBuffer.Length);
        }
    }

    public static void UpdateState(
        byte pageRegister,
        int pageIndex,
        byte lastSnWrite,
        byte lastSaaControl,
        byte lastSaaAddress,
        byte lastYmControl,
        byte lastYmData,
        SN76489DebugSnapshot sn76489,
        SAA1099DebugSnapshot saa1099,
        YM3812DebugSnapshot ym3812)
    {
        lock (SyncRoot)
        {
            _pageRegister = pageRegister;
            _pageIndex = pageIndex;
            _lastSnWrite = lastSnWrite;
            _lastSaaControl = lastSaaControl;
            _lastSaaAddress = lastSaaAddress;
            _lastYmControl = lastYmControl;
            _lastYmData = lastYmData;
            _sn76489 = sn76489;
            _saa1099 = saa1099;
            _ym3812 = ym3812;
        }
    }

    public static void AppendWaveformSample(short sample)
    {
        lock (SyncRoot)
        {
            WaveformBuffer[_waveformWriteIndex] = sample;
            _waveformWriteIndex++;
            if (_waveformWriteIndex >= WaveformBuffer.Length)
            {
                _waveformWriteIndex = 0;
                _waveformWrapped = true;
            }
        }
    }

    public static SoundMagicDebugSnapshot CreateSnapshot()
    {
        lock (SyncRoot)
        {
            int length = _waveformWrapped ? WaveformBuffer.Length : _waveformWriteIndex;
            short[] waveform = new short[length];
            if (length > 0)
            {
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
            }

            return new SoundMagicDebugSnapshot(
                _pageRegister,
                _pageIndex,
                _lastSnWrite,
                _lastSaaControl,
                _lastSaaAddress,
                _lastYmControl,
                _lastYmData,
                _sn76489,
                _saa1099,
                _ym3812,
                waveform);
        }
    }
}
