namespace YATE.Core.Emulation.Expansions;

/// <summary>
/// Optional expansion capability that declares whether it currently subscribes to display mouse input.
/// The host can use subscriber presence to decide whether native cursor capture/hiding should be active.
/// </summary>
public interface IPortableTvcDisplayMouseInputSubscriptionProvider
{
    bool IsDisplayMouseInputSubscribed { get; }
}