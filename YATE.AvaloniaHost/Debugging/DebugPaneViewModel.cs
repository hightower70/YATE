using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>A window of the debugger. It is only kept up to date while a view shows it.</summary>
public abstract class DebugPaneViewModel : ViewModelBase
{
    private int _viewCount;

    protected DebugPaneViewModel(DebuggerController debugger, string id, string title)
    {
        Debugger = debugger;
        Id = id;
        Title = title;
    }

    public DebuggerController Debugger { get; }
    public string Id { get; }
    public string Title { get; }
    public bool IsShown => _viewCount > 0;

    /// <summary>The window is a tool rather than part of the debugger: the Tools menu lists it.</summary>
    public virtual bool IsTool => false;

    /// <summary>What the window shows, for the settings file, or null if there is nothing to remember.</summary>
    public virtual string? State
    {
        get => null;
        set { }
    }

    /// <summary>The docking system can create a new view before it drops the old one, so views are counted.</summary>
    public virtual void AttachView()
    {
        _viewCount++;
        Refresh();
    }

    public void DetachView() => _viewCount--;

    public void RefreshIfShown()
    {
        if (IsShown)
        {
            Refresh();
        }
    }

    protected abstract void Refresh();
}
