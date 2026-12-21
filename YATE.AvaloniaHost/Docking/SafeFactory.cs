using System;
using Dock.Model.Core;
using Dock.Model.Mvvm;

namespace YATE.AvaloniaHost.Docking;

/// <summary>
/// Custom Dock factory that fixes the NullReferenceException bug in FactoryBase.CloseDockable
/// (Dock 12.0.0.2) when closing floating tool windows.
/// </summary>
public sealed class SafeFactory : Factory
{
    public event EventHandler<IDockable>? DockableHiddenOrClosed;

    public override void CloseDockable(IDockable? dockable)
    {
        // Add null safety that the base implementation lacks.
        // This prevents the NullReferenceException when closing floating tool windows.
        if (dockable is null)
        {
            return;
        }

        try
        {
            base.CloseDockable(dockable);
            DockableHiddenOrClosed?.Invoke(this, dockable);
        }
        catch (NullReferenceException)
        {
            // If the base implementation throws a NullReferenceException (known bug in Dock 12.0.0.2),
            // fall back to simply hiding the dockable instead of trying to close it.
            // This matches the intended behavior when HideToolsOnClose = true.
            HideDockable(dockable);

            // Log that we hit this workaround (optional - can be removed if too verbose)
            System.Diagnostics.Debug.WriteLine(
                $"SafeFactory: Caught NullReferenceException in CloseDockable for '{dockable.Title}', hiding instead.");
        }
    }

    public override void HideDockable(IDockable dockable)
    {
        base.HideDockable(dockable);
        DockableHiddenOrClosed?.Invoke(this, dockable);
    }
}
