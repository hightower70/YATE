#nullable enable

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using YATE.Core.Emulation.Files.TapeDecoding;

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

    // --- Programs of the tape container ---

    /// <summary>The programs one after the other, as the ROM would save them.</summary>
    public static TapeSignal FromPrograms(string name, IEnumerable<TapeProgram> programs)
    {
        var writer = new SignalWriter();
        foreach (TapeProgram program in programs)
        {
            foreach (byte[] block in CreateBlocks(program))
            {
                writer.WriteBlock(block);
            }
        }

        return writer.IsEmpty ? throw new ArgumentException("There are no programs.", nameof(programs)) : writer.ToSignal(name);
    }

    /// <summary>A TTP file: TTP0, then the blocks of each program as on the tape, without the signal.</summary>
    public static byte[] ToTtp(IEnumerable<TapeProgram> programs) =>
        [.. "TTP0"u8, .. programs.SelectMany(CreateBlocks).SelectMany(block => block)];

    /// <summary>The programs of a TTP file. A header block without a data block is a program without data.</summary>
    /// <exception cref="InvalidDataException">The file is not a TTP file, or a block is damaged.</exception>
    public static IReadOnlyList<TapeProgram> ProgramsFromTtp(byte[] file)
    {
        ReadOnlySpan<byte> rest = file;
        if (!rest.StartsWith("TTP0"u8))
        {
            throw new InvalidDataException("This is not a TTP file.");
        }

        rest = rest[4..];
        var programs = new List<TapeProgram>();
        (string Name, byte[] Header)? header = null;
        while (rest.Length >= BlockHeaderLength && rest[1] == BlockMark)
        {
            byte[] block = ReadTtpBlock(ref rest);
            List<byte> payload = ReadPayload(block);
            if (block[2] == HeaderBlock)
            {
                AddHeaderOnly();
                int nameLength = Math.Min((int)payload[0], payload.Count - 1);
                byte[] programHeader = [.. payload.Skip(1 + nameLength).Take(ProgramHeaderLength)];
                Array.Resize(ref programHeader, ProgramHeaderLength);
                header = (TvcText.ToUnicode([.. payload.Skip(1).Take(nameLength)]), programHeader);
            }
            else
            {
                (string name, byte[] programHeader) = header ?? (string.Empty, new byte[ProgramHeaderLength]);
                int length = programHeader[2] | programHeader[3] << 8;
                byte[] data = [.. payload.Take(length == 0 ? payload.Count : length)];
                programs.Add(TapeProgram.Create(name, programHeader, data, block[4] != 0));
                header = null;
            }
        }

        AddHeaderOnly();

        return programs.Count == 0 ? throw new InvalidDataException("The TTP file has no programs.") : programs;

        void AddHeaderOnly()
        {
            if (header is { } only)
            {
                programs.Add(TapeProgram.Create(only.Name, only.Header, [], isCopyProtected: false));
            }
        }
    }

    /// <summary>A WAV file's sound for the decoder: its channels mixed, at 44.1 kHz, 16-bit.</summary>
    /// <exception cref="InvalidDataException">The file is not a WAV file that can be read.</exception>
    public static short[] ReadSamplesForDecoding(byte[] file)
    {
        (float[] samples, int rate) = ReadWav(file, mixChannels: true);
        int count = (int)((long)samples.Length * TapeDecoding.TapeDecoder.SampleRate / rate);
        var result = new short[count];
        double step = (double)rate / TapeDecoding.TapeDecoder.SampleRate;
        for (int i = 0; i < count; i++)
        {
            double position = i * step;
            int index = (int)position;
            double next = index + 1 < samples.Length ? samples[index + 1] : samples[index];
            double value = samples[index] + (next - samples[index]) * (position - index);
            result[i] = (short)Math.Clamp(value * 32768, short.MinValue, short.MaxValue);
        }

        return result;
    }

    /// <summary>A 16-bit mono WAV file at 44.1 kHz.</summary>
    public static byte[] SamplesToWav(ReadOnlySpan<short> samples)
    {
        byte[] file = new byte[WavHeaderLength + samples.Length * 2];
        using var writer = new BinaryWriter(new MemoryStream(file));
        WriteWavHeader(writer, file.Length, samples.Length * 2);
        foreach (short sample in samples)
        {
            writer.Write(sample);
        }

        return file;
    }

    private static IEnumerable<byte[]> CreateBlocks(TapeProgram program)
    {
        byte[] name = TvcText.ToTvc(program.Name.Length > MaxNameLength ? program.Name[..MaxNameLength] : program.Name);
        yield return CreateBlock(HeaderBlock, [(byte)name.Length, .. name, .. program.ProgramHeader], program.Data.Length == 0);
        if (program.Data.Length > 0)
        {
            yield return CreateBlock(DataBlock, program.Data, isLast: true, program.IsCopyProtected);
        }
    }

    // The sectors' bytes, without their headers, marks and checksums
    private static List<byte> ReadPayload(byte[] block)
    {
        var payload = new List<byte>();
        int position = BlockHeaderLength;
        while (position + 2 <= block.Length)
        {
            int length = block[position + 1] == 0 ? SectorLength : block[position + 1];
            payload.AddRange(block.AsSpan(position + 2, Math.Min(length, block.Length - position - 2)).ToArray());
            position += 2 + length + 3;
        }

        return payload;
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
        WriteWavHeader(writer, file.Length, count * 2);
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

    private static void WriteWavHeader(BinaryWriter writer, int fileLength, int dataLength)
    {
        writer.Write("RIFF"u8);
        writer.Write(fileLength - 8);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(WavSampleRate);
        writer.Write(WavSampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataLength);
    }

    internal static byte[] GetTapeName(string name)
    {
        string text = new(name.ToUpperInvariant().Where(c => c is >= ' ' and < (char)0x7f).Take(MaxNameLength).ToArray());

        return Encoding.ASCII.GetBytes(text.Trim());
    }

    private static byte[] CreateBlock(byte type, ReadOnlySpan<byte> data, bool isLast, bool isCopyProtected = false)
    {
        int sectors = (data.Length + SectorLength - 1) / SectorLength;
        var block = new List<byte> { 0x00, BlockMark, type, Unbuffered, isCopyProtected ? (byte)0xff : (byte)0x00, (byte)sectors };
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
                // TVCTape writes no checksums, only zeroes.
                if (length == SectorLength && IsSectorValid(rest, checkedFrom, position, stored + 1))
                {
                    stored++;
                }
                else if (!HasNoChecksum(rest, position, stored))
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

    private static bool HasNoChecksum(ReadOnlySpan<byte> data, int position, int length)
    {
        int end = position + 2 + length + 1;

        return end + 2 <= data.Length && BinaryPrimitives.ReadUInt16LittleEndian(data[end..]) == 0;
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

    /// <summary>Reads 1 (TVCTape's), 8, 16, 24 and 32-bit WAV files, also ones of floating point samples.</summary>
    /// <returns>The first channel, or all of them mixed, from -1 to 1.</returns>
    private static (float[] Samples, int Rate) ReadWav(byte[] file, bool mixChannels = false)
    {
        const short pcm = 1;
        const short floatingPoint = 3;
        const short extensible = unchecked((short)0xfffe);
        ReadOnlySpan<byte> data = file;
        if (data.Length < 12 || !data.StartsWith("RIFF"u8) || !data[8..].StartsWith("WAVE"u8))
        {
            throw new InvalidDataException("This is not a WAV file.");
        }

        int channels = 0, rate = 0, bits = 0;
        bool isFloat = false;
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
                if (format == extensible && chunk.Length >= 26)
                {
                    format = BinaryPrimitives.ReadInt16LittleEndian(chunk[24..]); // the sub-format's first two bytes
                }

                isFloat = format == floatingPoint;
                bool isPcm = format == pcm && bits is 1 or 8 or 16 or 24 or 32 && (bits != 1 || channels == 1);
                if (!(isPcm || isFloat && bits == 32) || channels < 1 || rate < 4000)
                {
                    throw new InvalidDataException("Only WAV files of 1 to 32 bits, or of floating point samples, without compression can be read.");
                }
            }
            else if (id.SequenceEqual("data"u8) && channels > 0)
            {
                if (bits == 1)
                {
                    var bitSamples = new float[chunk.Length * 8];
                    for (int i = 0; i < bitSamples.Length; i++)
                    {
                        bitSamples[i] = ((chunk[i / 8] >> (7 - i % 8)) & 1) != 0 ? 1f : -1f;
                    }

                    return (bitSamples, rate);
                }

                int size = bits / 8;
                int frame = channels * size;
                int channelCount = mixChannels ? channels : 1;
                var samples = new float[chunk.Length / frame];
                for (int i = 0; i < samples.Length; i++)
                {
                    float sum = 0;
                    for (int channel = 0; channel < channelCount; channel++)
                    {
                        ReadOnlySpan<byte> sample = chunk[(i * frame + channel * size)..];
                        sum += size switch
                        {
                            1 => (sample[0] - 128) / 128f,
                            2 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
                            3 => (sample[0] << 8 | sample[1] << 16 | sample[2] << 24) / 2147483648f,
                            _ when isFloat => BinaryPrimitives.ReadSingleLittleEndian(sample),
                            _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f
                        };
                    }

                    samples[i] = sum / channelCount;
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
