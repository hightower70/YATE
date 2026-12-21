namespace YATE.Expansion.TwoDfx;

/// <summary>Unpacks data of Einar Saukas' ZX1 format.</summary>
internal static class Zx1
{
    private ref struct Reader(ReadOnlySpan<byte> memory, int position)
    {
        private readonly ReadOnlySpan<byte> _memory = memory;
        private int _position = position;
        private int _used;
        private int _bits;
        private int _mask;

        public byte ReadByte()
        {
            if (_used++ >= _memory.Length)
            {
                throw new InvalidDataException("The packed data has no end.");
            }

            byte value = _memory[_position];
            _position = (_position + 1) % _memory.Length;

            return value;
        }

        public bool ReadBit()
        {
            if (_mask == 0)
            {
                _bits = ReadByte();
                _mask = 0x80;
            }

            bool bit = (_bits & _mask) != 0;
            _mask >>= 1;

            return bit;
        }

        /// <summary>Interlaced Elias gamma code.</summary>
        public int ReadLength()
        {
            int value = 1;
            while (ReadBit())
            {
                value = value << 1 | (ReadBit() ? 1 : 0);
                if (value > _memory.Length)
                {
                    throw new InvalidDataException("The packed data has an impossible length.");
                }
            }

            return value;
        }
    }

    /// <summary>The memory is a ring. Returns null if the data is damaged or gets longer than the memory.</summary>
    public static byte[]? Unpack(ReadOnlySpan<byte> memory, int source, Func<byte, byte> convert)
    {
        const int EndMark = 32512;

        var reader = new Reader(memory, source);
        var result = new List<byte>();
        int offset = 1;
        bool isLiteral = true;
        bool hasNewOffset = false;
        try
        {
            while (true)
            {
                if (isLiteral)
                {
                    int count = reader.ReadLength();
                    if (count > memory.Length - result.Count)
                    {
                        return null;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        result.Add(convert(reader.ReadByte()));
                    }

                    hasNewOffset = reader.ReadBit();
                    isLiteral = false;
                    continue;
                }

                int length = 0;
                if (hasNewOffset)
                {
                    int low = reader.ReadByte();
                    if ((low & 1) != 0)
                    {
                        int high = reader.ReadByte();
                        offset = EndMark - (high & 254) * 128 - (low & 254) - (high & 1);
                        if (offset <= 0)
                        {
                            return [.. result];
                        }
                    }
                    else
                    {
                        offset = 128 - (low >> 1);
                    }

                    length = 1;
                }

                length += reader.ReadLength();
                if (offset > result.Count || length > memory.Length - result.Count)
                {
                    return null;
                }

                for (int i = 0; i < length; i++)
                {
                    result.Add(result[^offset]);
                }

                hasNewOffset = reader.ReadBit();
                isLiteral = !hasNewOffset;
            }
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
