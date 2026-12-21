#nullable enable

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace YATE.Core.Emulation.Files;

/// <summary>
/// Turns files into tape signals and recordings into files. CAS and TTP files hold bytes, which get the signal the ROM
/// would have written; a WAV file is a recording. The facts about the signal come from the TVC's system book and ROM, as
/// FreeTVC's documents describe them.
/// </summary>
public static class PortableTvcTapeFile
{
    private const int UpmHeaderLength = 128;
    private const int ProgramHeaderLength = 16;
    private const int MaxNameLength = 16;
    private const int SectorLength = 256;
    private const int MaxSectors = 256;
    private const int BlockHeaderLength = 6;
    private const byte BlockMark = 0x6a;
    private const byte HeaderBlock = 0xff;
    private const byte DataBlock = 0x00;
    private const byte Unbuffered = 0x11;
    private const byte EndOfFile = 0xff;

    // One period of the signal for each bit, high and then low.
    private const double ZeroMicroseconds = 552;
    private const double OneMicroseconds = 388;
    private const double LeaderMicroseconds = 470;
    private const double SyncMicroseconds = 736;
    private const int HeaderLeaderPeriods = 10240;
    private const int DataLeaderPeriods = 5120;
    private const int TrailingPeriods = 5;
    private const uint SilenceBeforeHeader = 2 * (uint)PortableTvcCore.CpuClock;
    private const uint SilenceBeforeData = (uint)PortableTvcCore.CpuClock;

    private const int WavSampleRate = 44_100;
    private const int WavHeaderLength = 44;
    private const double WavAmplitude = 0.5;
    private const double Hysteresis = 0.04;

    /// <summary>Reads a .cas, .ttp or .wav file.</summary>
    /// <exception cref="InvalidDataException">The file does not hold a tape.</exception>
    public static TapeSignal Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        string name = Path.GetFileNameWithoutExtension(path);

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".wav" => FromWav(name, data),
            ".ttp" => FromTtp(name, data),
            _ => FromCas(name, data)
        };
    }

    public static TapeSignal FromCas(string name, byte[] file)
    {
        const int start = UpmHeaderLength + ProgramHeaderLength;
        if (file.Length < start || file[0] != Unbuffered)
        {
            throw new InvalidDataException("This is not a CAS file of a program.");
        }

        byte[] programHeader = file[UpmHeaderLength..start];
        int length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(programHeader.AsSpan(2)), file.Length - start);
        BinaryPrimitives.WriteUInt16LittleEndian(programHeader.AsSpan(2), (ushort)length);
        byte[] tapeName = GetTapeName(name);
        var writer = new SignalWriter();
        writer.WriteBlock(CreateBlock(HeaderBlock, [(byte)tapeName.Length, .. tapeName, .. programHeader], isLast: length == 0));
        if (length > 0)
        {
            writer.WriteBlock(CreateBlock(DataBlock, file.AsSpan(start, length), isLast: true));
        }

        return writer.ToSignal(name);
    }

    /// <summary>A TTP file holds the bytes of the blocks one after the other.</summary>
    public static TapeSignal FromTtp(string name, byte[] file)
    {
        ReadOnlySpan<byte> rest = file;
        if (!rest.StartsWith("TTP0"u8))
        {
            throw new InvalidDataException("This is not a TTP file.");
        }

        rest = rest[4..];
        var writer = new SignalWriter();
        while (rest.Length >= BlockHeaderLength && rest[1] == BlockMark)
        {
            writer.WriteBlock(ReadTtpBlock(ref rest));
        }

        return writer.IsEmpty ? throw new InvalidDataException("The TTP file has no blocks.") : writer.ToSignal(name);
    }

    /// <summary>
    /// Finds where the sound passes its middle. The moment is taken from between two samples, because a whole sample is
    /// already too coarse for the ROM.
    /// </summary>
    public static TapeSignal FromWav(string name, byte[] file)
    {
        (float[] samples, int rate) = ReadWav(file);
        if (samples.Length == 0)
        {
            throw new InvalidDataException("The WAV file has no sound.");
        }

        double middle = samples.Average(sample => (double)sample);
        double tStatesPerSample = (double)PortableTvcCore.CpuClock / rate;
        var runs = new List<uint>();
        bool isHigh = false;
        double crossing = 0;
        ulong end = 0;
        for (int i = 1; i < samples.Length; i++)
        {
            double before = samples[i - 1] - middle;
            double now = samples[i] - middle;
            if (before < 0 != now < 0)
            {
                crossing = i - 1 + before / (before - now);
            }

            if (isHigh ? now < -Hysteresis : now > Hysteresis)
            {
                isHigh = !isHigh;
                ulong time = Math.Max(end, (ulong)(crossing * tStatesPerSample));
                runs.Add((uint)(time - end));
                end = time;
            }
        }

        runs.Add((uint)((ulong)(samples.Length * tStatesPerSample) - end));

        return new TapeSignal(name, runs);
    }

    /// <summary>A mono recording. A sample in which the signal changes gets the value in between, so no time is lost.</summary>
    public static byte[] ToWav(TapeSignal signal)
    {
        const double tStatesPerSample = (double)PortableTvcCore.CpuClock / WavSampleRate;
        int count = (int)Math.Ceiling(signal.Length / tStatesPerSample);
        byte[] file = new byte[WavHeaderLength + count * 2];
        using var writer = new BinaryWriter(new MemoryStream(file));
        writer.Write("RIFF"u8);
        writer.Write(file.Length - 8);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(WavSampleRate);
        writer.Write(WavSampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(count * 2);
        int run = 0;
        double runEnd = signal.RunCount > 0 ? signal[0] : 0;
        double position = 0;
        for (int i = 0; i < count; i++)
        {
            double sampleEnd = (i + 1) * tStatesPerSample;
            double high = 0;
            while (position < sampleEnd)
            {
                bool isOver = run >= signal.RunCount;
                double end = isOver ? sampleEnd : Math.Min(runEnd, sampleEnd);
                high += !isOver && (run & 1) != 0 ? end - position : 0;
                position = end;
                while (run < signal.RunCount && position >= runEnd)
                {
                    run++;
                    runEnd += run < signal.RunCount ? signal[run] : 0;
                }
            }

            writer.Write((short)((high / tStatesPerSample * 2 - 1) * WavAmplitude * short.MaxValue));
        }

        return file;
    }

    private static byte[] GetTapeName(string name)
    {
        string text = new(name.ToUpperInvariant().Where(c => c is >= ' ' and < (char)0x7f).Take(MaxNameLength).ToArray());

        return Encoding.ASCII.GetBytes(text.Trim());
    }

    private static byte[] CreateBlock(byte type, ReadOnlySpan<byte> data, bool isLast)
    {
        int sectors = (data.Length + SectorLength - 1) / SectorLength;
        var block = new List<byte> { 0x00, BlockMark, type, Unbuffered, 0x00, (byte)sectors };
        for (int i = 0; i < sectors; i++)
        {
            int start = i * SectorLength;
            ReadOnlySpan<byte> sector = data.Slice(start, Math.Min(SectorLength, data.Length - start));
            AddSector(block, (byte)(type == HeaderBlock ? 0 : i + 1), sector, isLast && i == sectors - 1 ? EndOfFile : (byte)0x00);
        }

        return block.ToArray();
    }

    /// <summary>Adds a sector with its checksum, which in the first sector includes the block's header.</summary>
    private static void AddSector(List<byte> block, byte number, ReadOnlySpan<byte> data, byte mark)
    {
        int checkedFrom = block.Count == BlockHeaderLength ? 1 : block.Count;
        block.Add(number);
        block.Add((byte)data.Length);
        block.AddRange(data);
        block.Add(mark);
        ushort checksum = GetChecksum(CollectionsMarshal.AsSpan(block)[checkedFrom..]);
        block.Add((byte)checksum);
        block.Add((byte)(checksum >> 8));
    }

    private static byte[] ReadTtpBlock(ref ReadOnlySpan<byte> rest)
    {
        int sectors = rest[5] == 0 ? MaxSectors : rest[5];
        int position = BlockHeaderLength;
        int checkedFrom = 1;
        var block = new List<byte>(rest[..BlockHeaderLength].ToArray());
        for (int i = 0; i < sectors; i++)
        {
            int length = rest.Length > position + 1 ? rest[position + 1] : 0;
            length = length == 0 ? SectorLength : length;
            int stored = length;
            if (!IsSectorValid(rest, checkedFrom, position, stored))
            {
                // The known converter writes one byte too many into a full sector, and counts it in the checksum.
                stored++;
                if (length != SectorLength || !IsSectorValid(rest, checkedFrom, position, stored))
                {
                    throw new InvalidDataException($"Sector {i + 1} of a block in the TTP file is damaged.");
                }
            }

            AddSector(block, rest[position], rest.Slice(position + 2, length), rest[position + 2 + stored]);
            position += 2 + stored + 3;
            checkedFrom = position;
        }

        rest = rest[position..];

        return block.ToArray();
    }

    private static bool IsSectorValid(ReadOnlySpan<byte> data, int checkedFrom, int position, int length)
    {
        int end = position + 2 + length + 1;

        return end + 2 <= data.Length && GetChecksum(data[checkedFrom..end]) == BinaryPrimitives.ReadUInt16LittleEndian(data[end..]);
    }

    private static ushort GetChecksum(ReadOnlySpan<byte> data)
    {
        int checksum = 0;
        foreach (byte value in data)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                bool carry = (((value >> bit) & 1) << 7 ^ (checksum >> 8) & 0x80) != 0;
                checksum = (carry ? (checksum ^ 0x0810) << 1 | 1 : checksum << 1) & 0xffff;
            }
        }

        return (ushort)checksum;
    }

    /// <returns>The first channel, from -1 to 1.</returns>
    private static (float[] Samples, int Rate) ReadWav(byte[] file)
    {
        const short pcm = 1;
        const short extensible = unchecked((short)0xfffe);
        ReadOnlySpan<byte> data = file;
        if (data.Length < 12 || !data.StartsWith("RIFF"u8) || !data[8..].StartsWith("WAVE"u8))
        {
            throw new InvalidDataException("This is not a WAV file.");
        }

        int channels = 0, rate = 0, bits = 0;
        long position = 12;
        while (position + 8 <= data.Length)
        {
            ReadOnlySpan<byte> id = data.Slice((int)position, 4);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(data[((int)position + 4)..]);
            position += 8;
            ReadOnlySpan<byte> chunk = data.Slice((int)position, (int)Math.Min(length, data.Length - position));
            if (id.SequenceEqual("fmt "u8) && chunk.Length >= 16)
            {
                short format = BinaryPrimitives.ReadInt16LittleEndian(chunk);
                channels = BinaryPrimitives.ReadInt16LittleEndian(chunk[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                bits = BinaryPrimitives.ReadInt16LittleEndian(chunk[14..]);
                if (format is not (pcm or extensible) || bits is not (8 or 16) || channels < 1 || rate < 4000)
                {
                    throw new InvalidDataException("Only WAV files with 8 or 16 bits and without compression can be read.");
                }
            }
            else if (id.SequenceEqual("data"u8) && channels > 0)
            {
                int frame = channels * bits / 8;
                var samples = new float[chunk.Length / frame];
                for (int i = 0; i < samples.Length; i++)
                {
                    samples[i] = bits == 8
                        ? (chunk[i * frame] - 128) / 128f
                        : BinaryPrimitives.ReadInt16LittleEndian(chunk[(i * frame)..]) / 32768f;
                }

                return (samples, rate);
            }

            position += length + (length & 1);
        }

        throw new InvalidDataException("The WAV file has no sound.");
    }

    private sealed class SignalWriter
    {
        private readonly List<uint> _runs = new();
        private double _error;

        public bool IsEmpty => _runs.Count == 0;

        public void WriteBlock(byte[] bytes)
        {
            bool isHeader = bytes[2] == HeaderBlock;
            uint silence = isHeader ? SilenceBeforeHeader : SilenceBeforeData;
            if (IsEmpty)
            {
                _runs.Add(silence);
            }
            else
            {
                _runs[^1] += silence; // the last period ended low
            }

            WritePeriods(LeaderMicroseconds, isHeader ? HeaderLeaderPeriods : DataLeaderPeriods);
            WritePeriods(SyncMicroseconds, 1);
            foreach (byte value in bytes)
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    WritePeriods(((value >> bit) & 1) != 0 ? OneMicroseconds : ZeroMicroseconds, 1);
                }
            }

            WritePeriods(LeaderMicroseconds, TrailingPeriods);
        }

        public TapeSignal ToSignal(string name) => new(name, _runs);

        private void WritePeriods(double microseconds, int count)
        {
            double half = microseconds * PortableTvcCore.CpuClock / 1_000_000 / 2;
            for (int i = 0; i < 2 * count; i++)
            {
                double exact = half + _error;
                uint length = (uint)Math.Round(exact);
                _error = exact - length;
                _runs.Add(length);
            }
        }
    }
}
