using YATE.Core.Editing;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;

namespace YATE.Automation.Debugging;

/// <summary>
/// A <see cref="MemoryView"/> for the hex editor. It shows a copy that <see cref="Refresh"/> takes, and marks the bytes the
/// program has changed since the refresh before. An edit changes the RAM of the machine at once.
/// </summary>
public sealed class MemoryViewBuffer : IHexEditorBuffer, IHexEditorHeat
{
    private sealed record Edit(int Offset, byte[] OldBytes, byte[] NewBytes);

    private readonly EmulatorSession _session;
    private readonly Stack<Edit> _undo = new();
    private readonly Stack<Edit> _redo = new();
    private byte[] _bytes;
    private byte[] _before;
    private ulong _time;
    private MemoryAccessKind[]? _heatKinds;
    private float[]? _heatStrengths;

    public MemoryViewBuffer(EmulatorSession session, MemoryView view)
    {
        _session = session;
        View = view;
        lock (session.SyncRoot)
        {
            _bytes = Read();
            _time = session.Core.TotalTStates;
            ReadHeat();
        }

        _before = _bytes;
    }

    public MemoryView View { get; }
    public int Length => _bytes.Length;
    public bool IsDirty => false;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool TracksChangedBytes => true;
    public int ChangedByteCount => _bytes.Where((value, offset) => value != _before[offset]).Count();

    /// <summary>Takes a new copy. The marks stay as they are if the machine has not run since the last one.</summary>
    public void Refresh()
    {
        lock (_session.SyncRoot)
        {
            byte[] bytes = Read();
            if (_session.Core.TotalTStates != _time)
            {
                _before = _bytes;
                _time = _session.Core.TotalTStates;
            }

            _bytes = bytes;
            ReadHeat();
        }
    }

    public bool HasHeat => _heatKinds is not null;

    public (MemoryAccessKind Kind, float Strength) GetHeat(int offset) =>
        _heatKinds is { } kinds && _heatStrengths is { } strengths && offset >= 0 && offset < kinds.Length
            ? (kinds[offset], strengths[offset])
            : (MemoryAccessKind.None, 0);

    public byte ReadByte(int offset) => offset >= 0 && offset < _bytes.Length ? _bytes[offset] : (byte)0;

    public bool IsByteChanged(int offset) => offset >= 0 && offset < _bytes.Length && _bytes[offset] != _before[offset];

    public bool WriteByte(int offset, byte value) => WriteBytes(offset, [value]);

    /// <summary>Returns false and changes nothing if a byte is not in RAM.</summary>
    public bool WriteBytes(int offset, ReadOnlySpan<byte> values)
    {
        if (offset < 0 || offset >= _bytes.Length || values.Length == 0)
        {
            return false;
        }

        byte[] newBytes = values[..Math.Min(values.Length, _bytes.Length - offset)].ToArray();
        byte[]? oldBytes = Apply(offset, newBytes);
        if (oldBytes is null)
        {
            return false;
        }

        _undo.Push(new Edit(offset, oldBytes, newBytes));
        _redo.Clear();

        return true;
    }

    public bool Undo()
    {
        if (!_undo.TryPop(out Edit? edit) || Apply(edit.Offset, edit.OldBytes) is null)
        {
            return false;
        }

        _redo.Push(edit);

        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out Edit? edit) || Apply(edit.Offset, edit.NewBytes) is null)
        {
            return false;
        }

        _undo.Push(edit);

        return true;
    }

    private byte[]? Apply(int offset, byte[] values)
    {
        lock (_session.SyncRoot)
        {
            PortableTvcMemory memory = _session.Core.Memory;
            var old = new byte[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                TvcAddress place = GetPlace(offset + i);
                old[i] = memory.Peek(place);
                if (!memory.Poke(place, values[i]))
                {
                    for (int j = 0; j < i; j++)
                    {
                        memory.Poke(GetPlace(offset + j), old[j]);
                    }

                    return null;
                }
            }

            _bytes = Read();

            return old;
        }

        TvcAddress GetPlace(int position) => View.GetPlace((ushort)(View.BaseAddress + position));
    }

    /// <summary>Takes the heat of the bytes, while the debugger keeps it.</summary>
    private void ReadHeat()
    {
        if (_session.Debugger.Heat is not { } heat)
        {
            (_heatKinds, _heatStrengths) = (null, null);
            return;
        }

        int length = _bytes.Length;
        MemoryAccessKind[] kinds = _heatKinds?.Length == length ? _heatKinds : new MemoryAccessKind[length];
        float[] strengths = _heatStrengths?.Length == length ? _heatStrengths : new float[length];
        uint frame = _session.Core.Video.FrameCounter;
        for (int offset = 0; offset < length; offset++)
        {
            (MemoryAccessKind kind, uint age) = heat.Get(View.Locate((ushort)(View.BaseAddress + offset)), frame);
            bool warm = kind != MemoryAccessKind.None && age < MemoryHeat.FadeFrames;
            kinds[offset] = warm ? kind : MemoryAccessKind.None;
            strengths[offset] = warm ? 1f - (float)age / MemoryHeat.FadeFrames : 0;
        }

        (_heatKinds, _heatStrengths) = (kinds, strengths);
    }

    private byte[] Read()
    {
        var bytes = new byte[View.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = View.Peek((ushort)(View.BaseAddress + i));
        }

        return bytes;
    }
}
