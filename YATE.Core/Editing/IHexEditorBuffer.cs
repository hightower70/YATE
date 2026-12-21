namespace YATE.Core.Editing;

public interface IHexEditorBuffer
{
    int Length { get; }
    bool IsDirty { get; }
    bool CanUndo { get; }
    bool CanRedo { get; }
    bool TracksChangedBytes { get; }
    int ChangedByteCount { get; }

    byte ReadByte(int offset);
    bool WriteByte(int offset, byte value);
    bool WriteBytes(int offset, ReadOnlySpan<byte> values);
    bool IsByteChanged(int offset);
    bool Undo();
    bool Redo();
}
