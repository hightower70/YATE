namespace YATE.Core.Editing;

public sealed class HexByteBuffer : IHexEditorBuffer
{
    private readonly byte[] _originalBytes;
    private readonly byte[] _bytes;
    private readonly Stack<HexByteEditCommand> _undoStack = new();
    private readonly Stack<HexByteEditCommand> _redoStack = new();
    private int _changedByteCount;

    public HexByteBuffer(byte[] bytes)
    {
        _originalBytes = (byte[])bytes.Clone();
        _bytes = (byte[])bytes.Clone();
    }

    public int Length => _bytes.Length;
    public bool IsDirty { get; private set; }
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool TracksChangedBytes => true;
    public int ChangedByteCount => _changedByteCount;
    public byte[] Bytes => (byte[])_bytes.Clone();

    public byte ReadByte(int offset)
    {
        return offset >= 0 && offset < _bytes.Length ? _bytes[offset] : (byte)0;
    }

    public bool WriteByte(int offset, byte value)
    {
        return WriteBytes(offset, stackalloc byte[] { value });
    }

    public bool WriteBytes(int offset, ReadOnlySpan<byte> values)
    {
        if (offset < 0 || offset >= _bytes.Length || values.Length == 0)
        {
            return false;
        }

        int count = Math.Min(values.Length, _bytes.Length - offset);
        byte[] oldBytes = new byte[count];
        byte[] newBytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            oldBytes[i] = _bytes[offset + i];
            newBytes[i] = values[i];
        }

        if (oldBytes.AsSpan().SequenceEqual(newBytes))
        {
            return false;
        }

        ApplyBytes(offset, newBytes);
        _undoStack.Push(new HexByteEditCommand(offset, oldBytes, newBytes));
        _redoStack.Clear();
        return true;
    }

    public bool IsByteChanged(int offset)
    {
        return offset >= 0 && offset < _bytes.Length && _bytes[offset] != _originalBytes[offset];
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0)
        {
            return false;
        }

        HexByteEditCommand command = _undoStack.Pop();
        ApplyBytes(command.Offset, command.OldBytes);
        _redoStack.Push(command);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
        {
            return false;
        }

        HexByteEditCommand command = _redoStack.Pop();
        ApplyBytes(command.Offset, command.NewBytes);
        _undoStack.Push(command);
        return true;
    }

    public void Revert()
    {
        Array.Copy(_originalBytes, _bytes, _bytes.Length);
        _undoStack.Clear();
        _redoStack.Clear();
        UpdateDirtyState();
    }

    private void ApplyBytes(int offset, ReadOnlySpan<byte> values)
    {
        int count = Math.Min(values.Length, _bytes.Length - offset);
        for (int i = 0; i < count; i++)
        {
            _bytes[offset + i] = values[i];
        }

        UpdateDirtyState();
    }

    private void UpdateDirtyState()
    {
        int changedCount = 0;
        for (int i = 0; i < _bytes.Length; i++)
        {
            if (_bytes[i] != _originalBytes[i])
            {
                changedCount++;
            }
        }

        _changedByteCount = changedCount;
        IsDirty = changedCount > 0;
    }

    private sealed record HexByteEditCommand(int Offset, byte[] OldBytes, byte[] NewBytes);
}
