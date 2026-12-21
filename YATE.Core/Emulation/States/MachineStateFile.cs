#nullable enable

using System.IO.Compression;
using System.Security.Cryptography;
using YATE.Core.Emulation.Expansions;

namespace YATE.Core.Emulation.States;

/// <summary>
/// A machine saved in a file: a signature, the version of the format, a description of the machine that has to match,
/// a checksum and the compressed values. The ROMs and the contents of the cards are not in it.
/// </summary>
public static class MachineStateFile
{
    public const string Extension = ".tvcstate";

    private const int MaxStateLength = 64 * 1024 * 1024; // the TVC256k alone can fill 8 MB
    private const int ChecksumLength = 8;
    private static readonly byte[] s_signature = "YATESTAT"u8.ToArray();

    /// <exception cref="NotSupportedException">A card cannot save its state; the message names it.</exception>
    public static void EnsureSupported(PortableTvcCore core)
    {
        if (core.Expansions.FindWithoutState() is { } expansion)
        {
            throw new NotSupportedException($"The state of the '{expansion.DisplayName}' cannot be saved yet. Remove this card to save states.");
        }
    }

    /// <exception cref="NotSupportedException">A card cannot save its state.</exception>
    public static byte[] Save(PortableTvcCore core)
    {
        EnsureSupported(core);
        byte[] state = SaveValues(core);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(s_signature);
            writer.Write(StateArchive.CurrentFormat);
            writer.Write(DescribeConfiguration(core));
            writer.Write(Checksum(state));
            writer.Write(state.Length);
        }

        using (var compressed = new BrotliStream(stream, CompressionLevel.Fastest))
        {
            compressed.Write(state);
        }

        return stream.ToArray();
    }

    /// <summary>Puts the machine into a saved state, or leaves it as it is and throws.</summary>
    /// <exception cref="InvalidDataException">The file is damaged or not a saved state, or belongs to another machine.</exception>
    /// <exception cref="NotSupportedException">A card cannot load a state.</exception>
    public static void Load(PortableTvcCore core, byte[] file)
    {
        EnsureSupported(core);
        byte[] state;
        int format;
        try
        {
            state = ReadValues(core, file, out format);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("The saved state is damaged.", ex);
        }

        byte[] before = SaveValues(core);
        try
        {
            LoadValues(core, state, format);
        }
        catch
        {
            LoadValues(core, before);
            throw;
        }
    }

    internal static byte[] SaveValues(PortableTvcCore core)
    {
        StateArchive archive = StateArchive.ForSaving();
        core.SyncState(archive);

        return archive.ToArray();
    }

    internal static void LoadValues(PortableTvcCore core, byte[] state, int format = StateArchive.CurrentFormat)
    {
        StateArchive archive = StateArchive.ForLoading(state, format);
        core.SyncState(archive);
        archive.EnsureComplete();
    }

    private static byte[] ReadValues(PortableTvcCore core, byte[] file, out int format)
    {
        using var stream = new MemoryStream(file);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(s_signature.Length).AsSpan().SequenceEqual(s_signature))
        {
            throw new InvalidDataException("This is not a saved state of YATE.");
        }

        format = reader.ReadInt32();
        if (format is < 1 or > StateArchive.CurrentFormat)
        {
            throw new InvalidDataException($"The saved state has format {format}; this version of the emulator reads the formats up to {StateArchive.CurrentFormat}.");
        }

        string saved = reader.ReadString();
        string present = DescribeConfiguration(core);
        if (saved != present)
        {
            throw new InvalidDataException($"The saved state belongs to another machine: {saved}. This machine is: {present}.");
        }

        byte[] checksum = reader.ReadBytes(ChecksumLength);
        int length = reader.ReadInt32();
        if (length is < 0 or > MaxStateLength)
        {
            throw new InvalidDataException("The saved state is damaged.");
        }

        byte[] state = new byte[length];
        using var compressed = new BrotliStream(stream, CompressionMode.Decompress);
        compressed.ReadExactly(state);
        if (!Checksum(state).AsSpan().SequenceEqual(checksum))
        {
            throw new InvalidDataException("The saved state is damaged.");
        }

        return state;
    }

    private static byte[] Checksum(byte[] state) => SHA256.HashData(state)[..ChecksumLength];

    private static string DescribeConfiguration(PortableTvcCore core)
    {
        string machine = core.Memory.DescribeConfiguration();
        foreach (IPortableTvcExpansion expansion in core.Expansions.InstalledExpansions)
        {
            machine += $", {expansion.Id}";
        }

        return machine;
    }
}
