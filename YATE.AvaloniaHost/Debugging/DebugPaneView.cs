using System;
using Avalonia;
using Avalonia.Controls;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>Tells a <see cref="DebugPaneViewModel"/> while its view is on the screen.</summary>
public abstract class DebugPaneView : UserControl
{
    private DebugPaneViewModel? _attached;
    private bool _isInTree;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isInTree = true;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isInTree = false;
        Update();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Update();
    }

    /// <summary>Connects the controls that are not bound. Called before the view model refreshes.</summary>
    protected virtual void Connect(DebugPaneViewModel viewModel)
    {
    }

    protected virtual void Disconnect(DebugPaneViewModel viewModel)
    {
    }

    private void Update()
    {
        DebugPaneViewModel? wanted = _isInTree ? DataContext as DebugPaneViewModel : null;
        if (ReferenceEquals(wanted, _attached))
        {
            return;
        }

        if (_attached is not null)
        {
            Disconnect(_attached);
            _attached.DetachView();
        }

        _attached = wanted;
        if (wanted is not null)
        {
            Connect(wanted);
            wanted.AttachView();
        }
    }
}
