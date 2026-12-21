namespace YATE.AvaloniaHost.ViewModels;

public sealed class ExpansionSlotViewModel
{
    public ExpansionSlotViewModel(int slotIndex, string? moduleName, string? description)
    {
        SlotIndex = slotIndex;
        ModuleName = moduleName ?? string.Empty;
        Description = description ?? string.Empty;
    }

    public int SlotIndex { get; }
    public string ModuleName { get; }
    public string Description { get; }
    public bool IsEmpty => string.IsNullOrEmpty(ModuleName);
    public bool IsOccupied => !IsEmpty;
    public string DisplayName => IsEmpty ? "- empty -" : Description;
    public string SlotText => $"Slot #{SlotIndex}";
}
