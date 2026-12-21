using YATE.Core.Emulation.Debug;

namespace YATE.Expansion.GameCard;

public sealed class GameCardDebugSnapshot
{
    public static readonly GameCardDebugSnapshot Empty = new(
        false,
        0,
        0,
        0,
        0xFF,
        0xFF,
        null,
        []);

    public GameCardDebugSnapshot(
        bool soundChipEnabled,
        int pageIndex,
        byte pageRegister,
        byte lastSoundWrite,
        byte joystick3Register,
        byte joystick4Register,
        SN76489DebugSnapshot? sn76489,
        short[] waveformSamples)
    {
        SoundChipEnabled = soundChipEnabled;
        PageIndex = pageIndex;
        PageRegister = pageRegister;
        LastSoundWrite = lastSoundWrite;
        Joystick3Register = joystick3Register;
        Joystick4Register = joystick4Register;
        Sn76489 = sn76489;
        WaveformSamples = waveformSamples;
    }

    public bool SoundChipEnabled { get; }
    public int PageIndex { get; }
    public byte PageRegister { get; }
    public byte LastSoundWrite { get; }
    public byte Joystick3Register { get; }
    public byte Joystick4Register { get; }
    public SN76489DebugSnapshot? Sn76489 { get; }
    public short[] WaveformSamples { get; }
}

internal static class GameCardDebugStateStore
{
    private const int WaveformBufferSize = 2048;
    private static readonly object SyncRoot = new();
    private static readonly short[] WaveformBuffer = new short[WaveformBufferSize];

    private static bool _soundChipEnabled;
    private static int _pageIndex;
    private static byte _pageRegister;
    private static byte _lastSoundWrite;
    private static byte _joystick3Register = 0xFF;
    private static byte _joystick4Register = 0xFF;
    private static SN76489DebugSnapshot? _sn76489;
    private static int _waveformWriteIndex;
    private static bool _waveformWrapped;

    public static void Reset()
    {
        lock (SyncRoot)
        {
            _soundChipEnabled = false;
            _pageIndex = 0;
            _pageRegister = 0;
            _lastSoundWrite = 0;
            _joystick3Register = 0xFF;
            _joystick4Register = 0xFF;
            _sn76489 = null;
            _waveformWriteIndex = 0;
            _waveformWrapped = false;
            Array.Clear(WaveformBuffer, 0, WaveformBuffer.Length);
        }
    }

    public static void UpdateState(
        bool soundChipEnabled,
        int pageIndex,
        byte pageRegister,
        byte lastSoundWrite,
        byte joystick3Register,
        byte joystick4Register,
        SN76489DebugSnapshot sn76489)
    {
        lock (SyncRoot)
        {
            _soundChipEnabled = soundChipEnabled;
            _pageIndex = pageIndex;
            _pageRegister = pageRegister;
            _lastSoundWrite = lastSoundWrite;
            _joystick3Register = joystick3Register;
            _joystick4Register = joystick4Register;
            _sn76489 = sn76489;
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

    public static GameCardDebugSnapshot CreateSnapshot()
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

            return new GameCardDebugSnapshot(
                _soundChipEnabled,
                _pageIndex,
                _pageRegister,
                _lastSoundWrite,
                _joystick3Register,
                _joystick4Register,
                _sn76489,
                waveform);
        }
    }
}
