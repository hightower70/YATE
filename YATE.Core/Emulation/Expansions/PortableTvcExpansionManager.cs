using System.Collections.Generic;
using System.Linq;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Expansions;

public sealed class PortableTvcExpansionManager : IPortableTvcState
{
    private readonly PortableTvcCore _core;
    private readonly List<IPortableTvcExpansion> _installedExpansions = new();

    public PortableTvcExpansionManager(PortableTvcCore core)
    {
        _core = core;
    }

    public IReadOnlyList<IPortableTvcExpansion> InstalledExpansions => _installedExpansions;

    internal int ConfigurationChanges { get; private set; }

    /// <summary>The first expansion that cannot save its state yet, or null if they all can.</summary>
    internal IPortableTvcExpansion FindWithoutState() =>
        _installedExpansions.Find(expansion => expansion is not IPortableTvcState);

    public void SyncState(StateArchive archive)
    {
        foreach (IPortableTvcExpansion expansion in _installedExpansions)
        {
            archive.Section(expansion.Id);
            ((IPortableTvcState)expansion).SyncState(archive);
        }
    }

    public bool IsInstalled(string expansionId)
    {
        return _installedExpansions.Any(expansion => expansion.Id == expansionId);
    }

    public void SetHbm32kMemoryExpansionEnabled(bool enabled)
    {
        if (enabled == IsInstalled(Hbm32kMemoryExpansion.ExpansionId))
        {
            return;
        }

        if (enabled)
        {
            Install(new Hbm32kMemoryExpansion());
        }
        else
        {
            Remove(Hbm32kMemoryExpansion.ExpansionId);
        }
    }

    public void SetInstalledExpansions(IEnumerable<IPortableTvcExpansion> expansions)
    {
        foreach (IPortableTvcExpansion expansion in _installedExpansions.ToArray())
        {
            expansion.Remove(_core);
        }

        _installedExpansions.Clear();
        ConfigurationChanges++;

        foreach (IPortableTvcExpansion expansion in expansions)
        {
            Install(expansion);
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        foreach (IPortableTvcExpansion expansion in _installedExpansions)
        {
            if (expansion is IPortableTvcPeriodicExpansion periodicExpansion)
            {
                periodicExpansion.PeriodicCallback(cpuTStates);
            }
        }
    }

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input)
    {
        foreach (IPortableTvcExpansion expansion in _installedExpansions)
        {
            if (expansion is IPortableTvcDisplayMouseInputReceiver mouseInputReceiver)
            {
                mouseInputReceiver.OnDisplayMouseInput(input);
            }
        }
    }

    public bool HasDisplayMouseInputSubscribers()
    {
        foreach (IPortableTvcExpansion expansion in _installedExpansions)
        {
            if (expansion is not IPortableTvcDisplayMouseInputReceiver)
            {
                continue;
            }

            if (expansion is IPortableTvcDisplayMouseInputSubscriptionProvider subscriptionProvider)
            {
                if (subscriptionProvider.IsDisplayMouseInputSubscribed)
                {
                    return true;
                }

                continue;
            }

            // Legacy behavior: receivers without explicit subscription provider are considered always subscribed.
            return true;
        }

        return false;
    }

    public bool IsDisplayMouseCaptureEnabled()
    {
        // Backward-compatible alias kept while callers migrate to subscriber terminology.
        return HasDisplayMouseInputSubscribers();
    }

    private void Install(IPortableTvcExpansion expansion)
    {
        expansion.Install(_core);
        _installedExpansions.Add(expansion);
        ConfigurationChanges++;
    }

    private void Remove(string expansionId)
    {
        IPortableTvcExpansion expansion = _installedExpansions.First(expansion => expansion.Id == expansionId);
        expansion.Remove(_core);
        _installedExpansions.Remove(expansion);
        ConfigurationChanges++;
    }
}
