using System.Reflection;

namespace YATE.Core.Emulation;

public enum PortableTvcRomVersion
{
    Basic12,
    Basic12Ru,
    Basic21,
    Basic22
}

public sealed class PortableRomSet
{
    public PortableRomSet(byte[] systemRom, byte[] extensionRom)
    {
        if (systemRom.Length != PortableTvcMemory.SystemRomLength)
        {
            throw new ArgumentException($"System ROM must be {PortableTvcMemory.SystemRomLength} bytes.", nameof(systemRom));
        }

        if (extensionRom.Length != PortableTvcMemory.ExtensionRomLength)
        {
            throw new ArgumentException($"Extension ROM must be {PortableTvcMemory.ExtensionRomLength} bytes.", nameof(extensionRom));
        }

        SystemRom = systemRom;
        ExtensionRom = extensionRom;
    }

    public byte[] SystemRom { get; }
    public byte[] ExtensionRom { get; }

    public static PortableRomSet Load(PortableTvcRomVersion version = PortableTvcRomVersion.Basic22)
    {
        (string systemRomName, string extensionRomName) = version switch
        {
            PortableTvcRomVersion.Basic12 => ("rom_1_2.bin", "ext_1_2.bin"),
            PortableTvcRomVersion.Basic12Ru => ("rom_1_2_ru.bin", "ext_1_2_ru.bin"),
            PortableTvcRomVersion.Basic21 => ("rom_2_1.bin", "ext_2_1.bin"),
            _ => ("rom_2_2.bin", "ext_2_2.bin")
        };

        return new PortableRomSet(
            LoadEmbeddedResource(systemRomName, 0x4000),
            LoadEmbeddedResource(extensionRomName, 0x2000));
    }

    private static byte[] LoadEmbeddedResource(string resourceFileName, int expectedLength)
    {
        Assembly assembly = typeof(PortableRomSet).Assembly;
        string resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("." + resourceFileName, StringComparison.OrdinalIgnoreCase));

        if (resourceName == null)
        {
            throw new InvalidOperationException($"ROM resource '{resourceFileName}' was not found.");
        }

        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"ROM resource '{resourceFileName}' could not be opened.");

        byte[] data = new byte[expectedLength];
        int totalRead = 0;

        while (totalRead < data.Length)
        {
            int read = stream.Read(data, totalRead, data.Length - totalRead);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        if (totalRead != expectedLength)
        {
            throw new InvalidOperationException($"ROM resource '{resourceFileName}' has {totalRead} bytes, expected {expectedLength}.");
        }

        return data;
    }
}
