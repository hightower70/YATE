using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Setup;
using YATE.AvaloniaHost.ViewModels;
using YATE.AvaloniaExpansion;

namespace YATE.AvaloniaHost.Dialogs;

public partial class SetupDialog : Window
{
    private readonly AvaloniaWindowPlacementSettings _settings;
    private readonly IExpansionHostServices? _hostServices;
    private IReadOnlyList<AvaloniaExpansionPluginDescriptor> _plugins = Array.Empty<AvaloniaExpansionPluginDescriptor>();
    private AvaloniaExpansionSettings _expansionSettings = AvaloniaExpansionSettings.Default;
    private AvaloniaSetupCatalog _catalog;
    private readonly List<AvaloniaSetupTreeItem> _openedItems = new();
    private AvaloniaSetupTreeItem? _activeItem;
    private WindowPlacement _normalWindowPlacement = WindowPlacement.SetupDialogDefault;

    public bool RestartRequired { get; private set; }

    public SetupDialog()
        : this(null, null)
    {
    }

    public SetupDialog(AvaloniaSetupCatalog? catalog, IExpansionHostServices? hostServices = null)
    {
        _settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
        _hostServices = hostServices;
        InitializeComponent();
        LoadWindowPlacement();
        LoadSplitterPlacement();
        _plugins = new AvaloniaExpansionPluginCatalog(AvaloniaExpansionPluginCatalog.DefaultExpansionDirectory).Discover();
        _expansionSettings = _settings.LoadExpansionSettings();
        _catalog = catalog ?? AvaloniaSetupCatalogFactory.Create(_plugins, _expansionSettings);
        DataContext = new SetupDialogViewModel(_catalog);
        Opened += OnOpened;
        Closing += OnClosing;
        PositionChanged += OnWindowPositionChanged;
        SizeChanged += OnWindowSizeChanged;
    }

    private void OnOpened(object? sender, System.EventArgs e)
    {
        if (DataContext is SetupDialogViewModel viewModel && viewModel.RootItems.Count > 0)
        {
            ChangeSetupPage(viewModel.RootItems[0]);
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        ChangeSetupPage(null);
        SaveWindowPlacement();
        SaveSplitterPlacement();
    }

    private void LoadWindowPlacement()
    {
        WindowPlacement placement = _settings.LoadSetupDialogPlacement();
        _normalWindowPlacement = placement.State == WindowState.Normal
            ? placement
            : new WindowPlacement(WindowState.Normal, placement.Width, placement.Height, placement.X, placement.Y);

        Width = Math.Max(MinWidth, placement.Width);
        Height = Math.Max(MinHeight, placement.Height);
        Position = new PixelPoint(placement.X, placement.Y);

        if (placement.State != WindowState.Minimized)
        {
            WindowState = placement.State;
        }
    }

    private void SaveWindowPlacement()
    {
        WindowState state = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        _settings.SaveSetupDialogPlacement(new WindowPlacement(
            state,
            _normalWindowPlacement.Width,
            _normalWindowPlacement.Height,
            _normalWindowPlacement.X,
            _normalWindowPlacement.Y));
    }

    private void LoadSplitterPlacement()
    {
        double treeWidth = Math.Clamp(_settings.LoadSetupDialogTreeWidth(), 160, Math.Max(160, Width - 240));
        SetupContentGrid.ColumnDefinitions[0].Width = new GridLength(treeWidth, GridUnitType.Pixel);
    }

    private void SaveSplitterPlacement()
    {
        double treeWidth = SetupContentGrid.ColumnDefinitions[0].ActualWidth;
        if (treeWidth <= 0)
        {
            treeWidth = SetupContentGrid.ColumnDefinitions[0].Width.Value;
        }

        _settings.SaveSetupDialogTreeWidth(treeWidth);
    }

    private void CaptureNormalWindowPlacement()
    {
        if (WindowState == WindowState.Normal)
        {
            _normalWindowPlacement = new WindowPlacement(WindowState.Normal, Width, Height, Position.X, Position.Y);
        }
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        CaptureNormalWindowPlacement();
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        CaptureNormalWindowPlacement();
    }

    private void OnSetupTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SetupTree.SelectedItem is AvaloniaSetupTreeItem item)
        {
            ChangeSetupPage(item);
        }
    }

    private void ChangeSetupPage(AvaloniaSetupTreeItem? newItem)
    {
        if (newItem is not null && newItem.Page == _activeItem?.Page)
        {
            return;
        }

        AvaloniaSetupTreeItem? oldItem = _activeItem;
        SetupPageHost.Content = null;
        _activeItem = null;
        if (oldItem is not null)
        {
            NotifyPage(oldItem, oldItem, newItem, isActivating: false);
        }

        if (newItem is null)
        {
            return;
        }

        _activeItem = newItem;
        if (_openedItems.All(item => item.Page != newItem.Page))
        {
            _openedItems.Add(newItem);
        }

        NotifyPage(newItem, oldItem, newItem, isActivating: true);
        SetupPageHost.Content = newItem.Page.Page;
    }

    /// <summary>Every page gets the settings of its own module.</summary>
    private void NotifyPage(AvaloniaSetupTreeItem item, AvaloniaSetupTreeItem? oldItem, AvaloniaSetupTreeItem? newItem, bool isActivating, bool commitChanges = false)
    {
        if (item.Page.Page is not IAvaloniaSetupPage page)
        {
            return;
        }

        AvaloniaSetupPageContext context = new(this, oldItem?.Page.Page, newItem?.Page.Page, item.Module.Module, commitChanges, RestartRequired, item.Module.Settings, _hostServices);
        if (isActivating)
        {
            page.OnSetupPageActivating(context);
        }
        else
        {
            page.OnSetupPageDeactivating(context);
        }

        RestartRequired = RestartRequired || context.RestartRequired;
    }

    /// <summary>The open page gives its changes to its module.</summary>
    private void StoreOpenPage()
    {
        AvaloniaSetupTreeItem? item = _activeItem;
        ChangeSetupPage(null);
        ChangeSetupPage(item);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        ChangeSetupPage(null);
        foreach (AvaloniaSetupTreeItem item in _openedItems)
        {
            NotifyPage(item, item, null, isActivating: false, commitChanges: true);
        }

        _expansionSettings = CaptureExpansionSettings();
        _settings.SaveExpansionSettings(_expansionSettings);
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        ChangeSetupPage(null);
        Close(false);
    }

    private async void OnAddExpansionClick(object? sender, RoutedEventArgs e)
    {
        StoreOpenPage();
        _expansionSettings = CaptureExpansionSettings();
        var dialog = new AddExpansionDialog(_plugins, _expansionSettings);
        if (await dialog.ShowDialog<bool?>(this) != true || dialog.SelectedExpansion is null)
        {
            return;
        }
        RestartRequired = true;

        List<AvaloniaActiveExpansionSettings> activeExpansions = _expansionSettings.ActiveExpansions.ToList();
        if (activeExpansions.Any(expansion => string.Equals(expansion.Id, dialog.SelectedExpansion.Id, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        // Recall the previously saved configuration for this expansion if it was removed earlier.
        AvaloniaActiveExpansionSettings? remembered = _expansionSettings.GetRememberedExpansion(dialog.SelectedExpansion.Id);
        activeExpansions.Add(remembered is { } saved
            ? new AvaloniaActiveExpansionSettings(saved.Id, dialog.SelectedSlotIndex, saved.Properties)
            : new AvaloniaActiveExpansionSettings(dialog.SelectedExpansion.Id, dialog.SelectedSlotIndex));

        List<AvaloniaActiveExpansionSettings> rememberedExpansions = _expansionSettings.RememberedExpansions
            .Where(expansion => !string.Equals(expansion.Id, dialog.SelectedExpansion.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        _expansionSettings = new AvaloniaExpansionSettings(activeExpansions, rememberedExpansions);
        RebuildSetupTree();
    }

    private void OnRemoveExpansionClick(object? sender, RoutedEventArgs e)
    {
        StoreOpenPage();
        _expansionSettings = CaptureExpansionSettings();
        if (SetupTree.SelectedItem is not AvaloniaSetupTreeItem selectedItem ||
            selectedItem.Module.Module is not AvaloniaExpansionPluginDescriptor selectedExpansion)
        {
            return;
        }

        List<AvaloniaActiveExpansionSettings> activeExpansions = _expansionSettings.ActiveExpansions
            .Where(expansion => !string.Equals(expansion.Id, selectedExpansion.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (activeExpansions.Count == _expansionSettings.ActiveExpansions.Count)
        {
            return;
        }

        // Keep the removed expansion's configuration so it can be recalled when it is added again.
        List<AvaloniaActiveExpansionSettings> rememberedExpansions = _expansionSettings.RememberedExpansions
            .Where(expansion => !string.Equals(expansion.Id, selectedExpansion.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        AvaloniaActiveExpansionSettings? removed = _expansionSettings.GetActiveExpansion(selectedExpansion.Id);
        if (removed is { } removedExpansion)
        {
            rememberedExpansions.Add(removedExpansion);
        }

        ChangeSetupPage(null);
        _expansionSettings = new AvaloniaExpansionSettings(activeExpansions, rememberedExpansions);
        RestartRequired = true;
        RebuildSetupTree();
    }

    private void RebuildSetupTree()
    {
        if (DataContext is not SetupDialogViewModel viewModel)
        {
            return;
        }

        // The pages of the emulator stay, with their changes. The cards get theirs from the captured settings.
        AvaloniaSetupModuleInfo emulator = _catalog.Modules[0];
        _openedItems.RemoveAll(item => item.Module != emulator);
        _catalog = AvaloniaSetupCatalogFactory.Create(_plugins, _expansionSettings, emulator);
        viewModel.ReplaceCatalog(_catalog);
        if (viewModel.RootItems.Count > 0)
        {
            ChangeSetupPage(viewModel.RootItems[0]);
        }
    }

    private AvaloniaExpansionSettings CaptureExpansionSettings()
    {
        AvaloniaActiveExpansionSettings[] activeExpansions = _catalog.Modules
            .Where(module => module.Module is AvaloniaExpansionPluginDescriptor)
            .Select(module =>
            {
                var descriptor = (AvaloniaExpansionPluginDescriptor)module.Module!;
                return new AvaloniaActiveExpansionSettings(
                    descriptor.Id,
                    module.SlotIndex,
                    new Dictionary<string, string>(module.Settings, StringComparer.OrdinalIgnoreCase));
            })
            .ToArray();

        // Preserve any remembered (previously removed) expansions that are not currently active.
        var activeIds = new HashSet<string>(activeExpansions.Select(expansion => expansion.Id), StringComparer.OrdinalIgnoreCase);
        List<AvaloniaActiveExpansionSettings> rememberedExpansions = _expansionSettings.RememberedExpansions
            .Where(expansion => !activeIds.Contains(expansion.Id))
            .ToList();

        return new AvaloniaExpansionSettings(activeExpansions, rememberedExpansions);
    }
}
