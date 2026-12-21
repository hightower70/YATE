using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Views;

namespace YATE.AvaloniaHost;

/// <summary>The part of the main window with the toolbars.</summary>
public partial class MainWindow
{
    private ToolbarManager _toolbars = null!;
    private Dictionary<string, (Toolbar Toolbar, MenuItem MenuItem)> _toolbarItems = null!;

    private void InitializeToolbars()
    {
        _toolbars = new ToolbarManager(this, ToolbarArea, new Dictionary<ToolbarSide, ToolbarTray>
        {
            [ToolbarSide.Top] = TopToolbarTray,
            [ToolbarSide.Bottom] = BottomToolbarTray,
            [ToolbarSide.Left] = LeftToolbarTray,
            [ToolbarSide.Right] = RightToolbarTray
        });
        _toolbarItems = new Dictionary<string, (Toolbar, MenuItem)>
        {
            ["Emulation"] = (EmulationToolbar, EmulationToolbarMenuItem),
            ["Debug"] = (DebugToolbar, DebugToolbarMenuItem),
            ["Everyday"] = (EverydayToolbar, EverydayToolbarMenuItem)
        };
        ToolbarStore.Children.Clear(); // they were only declared there
        foreach ((string name, (Toolbar toolbar, MenuItem menuItem)) in _toolbarItems)
        {
            _toolbars.Add(toolbar, _windowPlacementSettings.LoadToolbarPlacement(name));
            menuItem.Click += (_, _) =>
            {
                _toolbars.SetVisible(toolbar, !_toolbars.GetPlacement(toolbar).IsVisible);
                ShowToolbarMarks();
            };
        }

        ShowToolbarMarks();
    }

    private void ShowToolbarMarks()
    {
        foreach ((Toolbar toolbar, MenuItem menuItem) in _toolbarItems.Values)
        {
            menuItem.Icon = _toolbars.GetPlacement(toolbar).IsVisible ? "●" : null;
        }
    }

    private void SaveToolbars()
    {
        foreach ((string name, (Toolbar toolbar, _)) in _toolbarItems)
        {
            _windowPlacementSettings.SaveToolbarPlacement(name, _toolbars.GetPlacement(toolbar));
        }
    }
}
