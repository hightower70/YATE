using Avalonia.Controls;

namespace YATE.AvaloniaExpansion;

public sealed class AvaloniaSetupPageInfo
{
    private Control? _page;

    public AvaloniaSetupPageInfo(string pageName, Type pageType)
    {
        if (!typeof(Control).IsAssignableFrom(pageType))
        {
            throw new ArgumentException("Setup page type must be an Avalonia control.", nameof(pageType));
        }

        PageName = pageName;
        PageType = pageType;
    }

    public string PageName { get; }
    public Type PageType { get; }

    public Control Page
    {
        get
        {
            _page ??= (Control)Activator.CreateInstance(PageType)!;
            return _page;
        }
    }
}
