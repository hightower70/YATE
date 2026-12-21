namespace YATE.Core.Emulation.Expansions;

public interface IPortableTvcExpansion
{
    string Id { get; }
    string DisplayName { get; }
    void Install(PortableTvcCore core);
    void Remove(PortableTvcCore core);
}
