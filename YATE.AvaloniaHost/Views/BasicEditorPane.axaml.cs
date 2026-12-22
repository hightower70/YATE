using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using Dock.Avalonia.Controls;
using YATE.AvaloniaHost.Dialogs;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation.Files;

namespace YATE.AvaloniaHost.Views;

public partial class BasicEditorPane : UserControl
{
    // The floating Dock host window this pane currently lives in, if any. When floated, autosync is
    // driven by this window's activation, because the docking FocusedDockableChanged signal (used while
    // docked, handled in MainWindow) does not fire for a separate floating window.
    private HostWindow? _hostWindow;
    private readonly Debugging.BasicEditorDebugMarks _debugMarks;

    public BasicEditorPane()
    {
        InitializeComponent();
        LoadHighlighting();
        Editor.TextChanged += OnEditorTextChanged;
        _debugMarks = new Debugging.BasicEditorDebugMarks(Editor);
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        ViewModel?.NotifyTextEdited(Editor.Text);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (TopLevel.GetTopLevel(this) is HostWindow hostWindow)
        {
            _hostWindow = hostWindow;
            _hostWindow.Activated += OnHostWindowActivated;
            _hostWindow.Deactivated += OnHostWindowDeactivated;
            if (ViewModel is { } viewModel)
            {
                viewModel.IsFloating = true;
            }
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_hostWindow is not null)
        {
            _hostWindow.Activated -= OnHostWindowActivated;
            _hostWindow.Deactivated -= OnHostWindowDeactivated;
            _hostWindow = null;
        }

        if (ViewModel is { } viewModel)
        {
            viewModel.IsFloating = false;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnHostWindowActivated(object? sender, EventArgs e)
    {
        if (ViewModel is { IsAutoSyncEnabled: true, SuppressAutoSync: false } viewModel)
        {
            viewModel.RequestAutoSyncRead();
        }
    }

    private void OnHostWindowDeactivated(object? sender, EventArgs e)
    {
        if (ViewModel is { IsAutoSyncEnabled: true, SuppressAutoSync: false } viewModel)
        {
            viewModel.RequestAutoSyncSend();
        }
    }

    private void ScheduleClearSuppress()
    {
        Dispatcher.UIThread.Post(
            () =>
            {
                if (ViewModel is { } viewModel)
                {
                    viewModel.SuppressAutoSync = false;
                }
            },
            DispatcherPriority.Background);
    }

    private void LoadHighlighting()
    {
        try
        {
            using Stream stream = AssetLoader.Open(new Uri("avares://YATE.AvaloniaHost/Assets/TVCBasic.xshd"));
            using XmlReader reader = XmlReader.Create(stream);
            Editor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        }
        catch
        {
            // The editor is still usable without syntax highlighting.
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _debugMarks.Attach(ViewModel?.Debug);

        if (DataContext is BasicEditorPaneViewModel viewModel)
        {
            viewModel.TextSetter = text =>
            {
                if (!string.Equals(Editor.Text, text, StringComparison.Ordinal))
                {
                    Editor.Text = text ?? string.Empty;
                }
            };

            // Rehydrate the editor from the canonical text (this view instance may be freshly created
            // by the docking system after the pane lost focus).
            if (!string.Equals(Editor.Text, viewModel.Text, StringComparison.Ordinal))
            {
                Editor.Text = viewModel.Text;
            }
        }
    }

    private BasicEditorPaneViewModel? ViewModel => DataContext as BasicEditorPaneViewModel;

    private void OnNewClick(object? sender, RoutedEventArgs e)
    {
        Editor.Text = string.Empty;
        if (ViewModel is { } viewModel)
        {
            viewModel.FileName = "(untitled)";
            viewModel.StatusText = "New program";
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        if (ViewModel is { } suppress)
        {
            suppress.SuppressAutoSync = true;
        }

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open BASIC Program",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("TVC BASIC text files")
                    {
                        Patterns = ["*.bas", "*.BAS", "*.txt", "*.TXT"]
                    },
                    FilePickerFileTypes.All
                ]
            });

            IStorageFile? file = files.FirstOrDefault();
            string? fileName = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }

            string text = await File.ReadAllTextAsync(fileName, Encoding.UTF8);
            Editor.Text = text;
            if (ViewModel is { } viewModel)
            {
                viewModel.FileName = fileName;
                viewModel.StatusText = $"Opened {Path.GetFileName(fileName)}";
            }
        }
        catch (Exception ex)
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.StatusText = $"Open failed: {ex.Message}";
            }
        }
        finally
        {
            ScheduleClearSuppress();
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        if (ViewModel is { } suppress)
        {
            suppress.SuppressAutoSync = true;
        }

        try
        {
            IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save BASIC Program",
                DefaultExtension = "bas",
                SuggestedFileName = "program.bas",
                FileTypeChoices =
                [
                    new FilePickerFileType("TVC BASIC text files")
                    {
                        Patterns = ["*.bas"]
                    },
                    FilePickerFileTypes.All
                ]
            });

            string? fileName = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }

            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(fileName, Editor.Text, encoding);
            if (ViewModel is { } viewModel)
            {
                viewModel.FileName = fileName;
                viewModel.StatusText = $"Saved {Path.GetFileName(fileName)}";
            }
        }
        catch (Exception ex)
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.StatusText = $"Save failed: {ex.Message}";
            }
        }
        finally
        {
            ScheduleClearSuppress();
        }
    }

    private async void OnRenumberClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        if (ViewModel is { } suppress)
        {
            suppress.SuppressAutoSync = true;
        }

        try
        {
            var dialog = new RenumberDialog(10, 10);
            bool confirmed = await dialog.ShowDialog<bool>(owner);
            if (!confirmed)
            {
                return;
            }

            Editor.Text = PortableTvcBasicProgram.Renumber(Editor.Text, dialog.StartValue, dialog.StepValue);
            if (ViewModel is { } viewModel)
            {
                viewModel.StatusText = $"Renumbered from {dialog.StartValue}, step {dialog.StepValue}";
            }
        }
        catch (TvcBasicException ex)
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.StatusText = $"Renumber failed: {ex.Message}";
            }
        }
        catch (Exception ex)
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.StatusText = $"Renumber failed: {ex.Message}";
            }
        }
        finally
        {
            ScheduleClearSuppress();
        }
    }

    private void OnReadFromTvcClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.RequestReadFromTvc();
    }

    private void OnSendToTvcClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.RequestSendToTvc();
    }

    private void OnCompileAndRunClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.RequestCompileAndRun();
    }

    private void OnStepLineClick(object? sender, RoutedEventArgs e) => ViewModel?.Debug.RequestStep(byLine: true);

    private void OnStepStatementClick(object? sender, RoutedEventArgs e) => ViewModel?.Debug.RequestStep(byLine: false);
}
