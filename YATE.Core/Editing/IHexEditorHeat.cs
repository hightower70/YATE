namespace YATE.Core.Editing;

/// <summary>A buffer that knows how the program used its bytes lately.</summary>
public interface IHexEditorHeat
{
    /// <summary>False while there is nothing to show.</summary>
    bool HasHeat { get; }

    /// <summary>What the program last did with the byte, and how strongly to tint it: 1 just now, 0 long ago.</summary>
    (Emulation.Debugging.MemoryAccessKind Kind, float Strength) GetHeat(int offset);
}
