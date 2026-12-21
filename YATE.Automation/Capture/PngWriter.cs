using System.Buffers.Binary;
using System.IO.Compression;

namespace YATE.Automation.Capture;

/// <summary>Writes a true-colour PNG. It avoids a dependency on an imaging library for this one purpose.</summary>
public static class PngWriter
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];

    /// <param name="pixels">Rows from the top, each pixel as 0xRRGGBB; higher bits are ignored.</param>
    public static byte[] Write(ReadOnlySpan<int> pixels, int width, int height)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bits per channel
        header[9] = 2; // RGB

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + width * 3]; // the first byte selects no filter
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int color = pixels[y * width + x];
                    row[1 + x * 3] = (byte)(color >> 16);
                    row[2 + x * 3] = (byte)(color >> 8);
                    row[3 + x * 3] = (byte)color;
                }

                zlib.Write(row);
            }
        }

        using var png = new MemoryStream();
        png.Write(Signature);
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);

        return png.ToArray();
    }

    /// <summary>Repeats every pixel in both directions.</summary>
    public static int[] Enlarge(int[] pixels, int width, int scale)
    {
        if (scale == 1)
        {
            return pixels;
        }

        int newWidth = width * scale;
        var enlarged = new int[pixels.Length * scale * scale];
        for (int i = 0; i < enlarged.Length; i++)
        {
            enlarged[i] = pixels[i / newWidth / scale * width + i % newWidth / scale];
        }

        return enlarged;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~UpdateCrc(UpdateCrc(uint.MaxValue, type), data));
        stream.Write(number);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
            }
        }

        return crc;
    }
}
