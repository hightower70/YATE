using System.Buffers.Binary;
using YATE.Core.Emulation;

namespace YATE.Automation.Capture;

/// <param name="Time">Seconds since the last <see cref="SoundRecorder.Clear"/>.</param>
public readonly record struct SoundRegisterWrite(double Time, byte Port, byte Value);

/// <summary>
/// Keeps the newest sound of a session, mixed to mono, and every write to the TVC's sound ports 04h, 05h and 06h. When
/// it is full it drops the oldest half, so <see cref="StartTime"/> moves on.
/// </summary>
public sealed class SoundRecorder
{
    public const int MaxSeconds = 120;

    private const int SampleRate = PortableTvcSound.DefaultSampleRate;
    private const int MaxWrites = 200_000;

    private readonly PortableTvcCore _core;
    private readonly List<short> _samples = new();
    private readonly List<(ulong TStates, byte Port, byte Value)> _writes = new();
    private ulong _start;

    public SoundRecorder(EmulatorSession session)
    {
        _core = session.Core;
        _start = _core.TotalTStates;
        session.AudioFrameReady += Append;
        foreach (byte port in (byte[])[0x04, 0x05, 0x06])
        {
            _core.Ports.AddPortWriter(port, (_, value) => AddWrite(port, value));
        }
    }

    public IReadOnlyList<short> Samples => _samples;

    /// <summary>Seconds that were dropped since the last <see cref="Clear"/>.</summary>
    public double StartTime { get; private set; }

    public IEnumerable<SoundRegisterWrite> Writes => _writes
        .Where(write => write.TStates >= _start)
        .Select(write => new SoundRegisterWrite(StartTime + (write.TStates - _start) / (double)PortableTvcCore.CpuClock, write.Port, write.Value));

    public void Clear()
    {
        _samples.Clear();
        _writes.Clear();
        _start = _core.TotalTStates;
        StartTime = 0;
    }

    /// <summary>A 16-bit mono WAV file.</summary>
    public static byte[] ToWav(ReadOnlySpan<short> samples)
    {
        const int HeaderLength = 44;
        var wav = new byte[HeaderLength + samples.Length * 2];
        Span<byte> span = wav;
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], wav.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1); // mono
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples.Length * 2);
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(span[(HeaderLength + i * 2)..], samples[i]);
        }

        return wav;
    }

    private void Append(ReadOnlySpan<short> stereo)
    {
        if (_core.TotalTStates < _start)
        {
            Clear(); // somebody has reset the machine, and its time began anew
        }

        if (_samples.Count == 0)
        {
            // The first frame may have begun before the recording.
            ulong length = (ulong)(stereo.Length / 2) * PortableTvcCore.CpuClock / SampleRate;
            _start = _core.TotalTStates - Math.Min(length, _core.TotalTStates);
        }

        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            _samples.Add((short)((stereo[i] + stereo[i + 1]) / 2));
        }

        if (_samples.Count > MaxSeconds * SampleRate)
        {
            const int DroppedSeconds = MaxSeconds / 2;
            _samples.RemoveRange(0, DroppedSeconds * SampleRate);
            _start += DroppedSeconds * (ulong)PortableTvcCore.CpuClock;
            StartTime += DroppedSeconds;
            _writes.RemoveAll(write => write.TStates < _start);
        }
    }

    private void AddWrite(byte port, byte value)
    {
        if (_writes.Count == MaxWrites)
        {
            _writes.RemoveRange(0, MaxWrites / 2);
        }

        _writes.Add((_core.TotalTStates, port, value));
    }
}
