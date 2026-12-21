using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using YATE.AvaloniaHost.Dialogs;
using YATE.AvaloniaHost.Ide.Project;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Views;

/// <summary>
/// Thin, recreatable view over <see cref="ProjectManagerPaneViewModel"/>. The tree, project state and the
/// add/rename/remove/delete commands live in the VM (so the pane docks/floats anywhere); this view supplies
/// the dialogs/pickers the commands need via <see cref="IProjectManagerUi"/>, and selects the node under the
/// cursor before the context menu opens.
/// </summary>
public partial class ProjectManagerPane : UserControl, IProjectManagerUi
{
    public ProjectManagerPane()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ProjectManagerPaneViewModel viewModel)
        {
            viewModel.Ui = this;
        }
    }

    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        // Select the node under the cursor so the context commands act on the right target.
        if (DataContext is ProjectManagerPaneViewModel viewModel &&
            e.Source is Visual visual &&
            visual.FindAncestorOfType<TreeViewItem>(includeSelf: true) is { DataContext: ProjectNode node })
        {
            viewModel.SelectedNode = node;
        }
    }

    private void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        (DataContext as ProjectManagerPaneViewModel)?.ActivateSelected();
    }

    // --- IProjectManagerUi (dialogs/pickers, driven by the view models's commands) -------------------

    public async Task<string?> PromptAsync(string title, string prompt, string initialValue)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return null;
        }

        var dialog = new TextPromptDialog(title, prompt, initialValue);
        return await dialog.ShowDialog<string?>(owner);
    }

    public async Task<IReadOnlyList<string>> PickExistingFilesAsync(string startFolder)
    {
        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return Array.Empty<string>();
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add existing source file",
            AllowMultiple = true,
            SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(startFolder),
            FileTypeFilter =
            [
                new FilePickerFileType("Assembly source") { Patterns = ["*.asm", "*.z80", "*.inc", "*.s", "*.a80"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });

        return files.Select(f => f.TryGetLocalPath() ?? string.Empty).Where(p => p.Length > 0).ToList();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return false;
        }

        var dialog = new ConfirmationDialog(title, message, confirmText);
        return await dialog.ShowDialog<bool>(owner);
    }
}
