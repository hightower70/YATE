#nullable enable

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace YATE.Core.Emulation.States;

/// <summary>A part of the machine that can store its state and take it back.</summary>
public interface IPortableTvcState
{
    /// <summary>Passes every value that changes while the machine runs to the archive, always in the same order.</summary>
    void SyncState(StateArchive archive);
}

/// <summary>
/// Values of a machine one after the other. The same code saves and loads them: when saving, <c>Sync</c> copies the
/// value into the archive, when loading it replaces the value by the stored one.
/// </summary>
public sealed class StateArchive
{
    private const int InitialLength = 192 * 1024; // the RAM and video memory of a TVC and a little more

    /// <summary>
    /// 2 added the <see cref="StepSynthesizer"/>, 4 the output stage of a SID and the time of a SID card's bus, 5 the Z80's
    /// Q, 6 whether the cursor or the sound requested the waiting interrupt.
    /// </summary>
    public const int CurrentFormat = 6;

    private byte[] _data;
    private int _length;
    private int _position;

    private StateArchive(byte[] data, int length, bool isLoading, int format = CurrentFormat)
    {
        Format = format;
        _data = data;
        _length = length;
        IsLoading = isLoading;
    }

    public static StateArchive ForSaving(int format = CurrentFormat) => new(new byte[InitialLength], 0, isLoading: false, format);

    public static StateArchive ForLoading(byte[] data, int format = CurrentFormat) => new(data, data.Length, isLoading: true, format);

    /// <summary>Older ones lack some values.</summary>
    public int Format { get; }

    public bool IsLoading { get; }

    /// <summary>Everything has been loaded.</summary>
    public bool IsAtEnd => _position == _length;

    /// <summary>What has been saved.</summary>
    public byte[] ToArray() => _data.AsSpan(0, _length).ToArray();

    public void Sync<T>(ref T value) where T : unmanaged => Sync(MemoryMarshal.CreateSpan(ref value, 1));

    /// <summary>For properties: <c>Value = archive.Sync(Value)</c>.</summary>
    public T Sync<T>(T value) where T : unmanaged
    {
        Sync(ref value);

        return value;
    }

    public void Sync<T>(T[] values) where T : unmanaged => Sync(values.AsSpan());

    public void Sync<T>(Span<T> values) where T : unmanaged
    {
        Span<byte> bytes = MemoryMarshal.AsBytes(values);
        if (IsLoading)
        {
            if (bytes.Length > _length - _position)
            {
                throw new InvalidDataException("The saved state is incomplete.");
            }

            _data.AsSpan(_position, bytes.Length).CopyTo(bytes);
            _position += bytes.Length;
            return;
        }

        if (bytes.Length > _data.Length - _length)
        {
            Array.Resize(ref _data, Math.Max(_data.Length * 2, _length + bytes.Length));
        }

        bytes.CopyTo(_data.AsSpan(_length));
        _length += bytes.Length;
    }

    public string Sync(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        int length = Sync(bytes.Length);
        if (IsLoading)
        {
            if (length < 0 || length > _length - _position)
            {
                throw new InvalidDataException("The saved state is incomplete.");
            }

            bytes = new byte[length];
        }

        Sync(bytes);

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>For positions and lengths, which must not lead a loaded card outside its buffers.</summary>
    public void Sync(ref int value, int min, int max)
    {
        int found = Sync(value);
        if (IsLoading && (found < min || found > max))
        {
            throw new InvalidDataException($"The saved state is damaged: {found} is not between {min} and {max}.");
        }

        value = found;
    }

    /// <summary>For bytes whose number changes.</summary>
    public byte[] Sync(byte[] values, int maxLength)
    {
        int length = values.Length;
        Sync(ref length, 0, maxLength);
        if (IsLoading)
        {
            values = new byte[length];
        }

        Sync(values);

        return values;
    }

    /// <summary>For something that does not belong to the state but has to be the same when it is loaded.</summary>
    /// <param name="message">What to tell the user otherwise.</param>
    public void Expect<T>(T value, string message) where T : unmanaged, IEquatable<T>
    {
        if (!Sync(value).Equals(value))
        {
            throw new InvalidDataException(message);
        }
    }

    /// <summary>A card's ROM is not in the state, only its checksum, and it has to be the same when it is loaded.</summary>
    public void ExpectRom(ReadOnlySpan<byte> rom, string cardName)
    {
        Expect(BitConverter.ToUInt64(SHA256.HashData(rom)), $"The saved state was made with another ROM on the '{cardName}'.");
    }

    public void ExpectSlot(int slotIndex, string cardName)
    {
        Expect(slotIndex, $"The saved state has the '{cardName}' in another slot.");
    }

    /// <summary>Marks the start of a part. Loading fails here, and not somewhere later, if the parts do not match.</summary>
    public void Section(string name)
    {
        string found = Sync(name);
        if (found != name)
        {
            throw new InvalidDataException($"The saved state does not fit this version of the emulator: '{name}' expected.");
        }
    }

    internal void EnsureComplete()
    {
        if (_position != _length)
        {
            throw new InvalidDataException("The saved state does not fit this version of the emulator: it has unknown data at its end.");
        }
    }
}
