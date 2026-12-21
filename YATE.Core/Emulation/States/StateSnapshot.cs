#nullable enable

namespace YATE.Core.Emulation.States;

/// <summary>A state that shares the parts that have not changed with the snapshot before it.</summary>
internal sealed class StateSnapshot
{
    private const int ChunkLength = 4096;

    private readonly byte[][] _chunks;
    private readonly int _length;

    public StateSnapshot(byte[] state, StateSnapshot? previous)
    {
        _length = state.Length;
        _chunks = new byte[(state.Length + ChunkLength - 1) / ChunkLength][];
        for (int i = 0; i < _chunks.Length; i++)
        {
            int start = i * ChunkLength;
            ReadOnlySpan<byte> chunk = state.AsSpan(start, Math.Min(ChunkLength, state.Length - start));
            if (i < previous?._chunks.Length && chunk.SequenceEqual(previous._chunks[i]))
            {
                _chunks[i] = previous._chunks[i];
                continue;
            }

            _chunks[i] = chunk.ToArray();
            OwnLength += chunk.Length;
        }
    }

    /// <summary>The bytes that are not shared with the previous snapshot.</summary>
    public int OwnLength { get; }

    public byte[] ToArray()
    {
        byte[] state = new byte[_length];
        for (int i = 0; i < _chunks.Length; i++)
        {
            _chunks[i].CopyTo(state, i * ChunkLength);
        }

        return state;
    }
}
