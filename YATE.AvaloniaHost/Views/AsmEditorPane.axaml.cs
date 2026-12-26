using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using YATE.AvaloniaHost.Commands;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.Ide;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Views;

/// <summary>
/// Thin, recreatable AvaloniaEdit view over <see cref="AsmEditorPaneViewModel"/>. The canonical text and
/// open-file state live in the VM so the pane can be docked/floated anywhere; this view rehydrates itself
/// from the VM whenever the docking system recreates it, and exposes the live control back to the VM through
/// delegates (text push/pull, highlighting, caret).
/// </summary>
public partial class AsmEditorPane : UserControl
{
    private const string DefaultExtension = ".asm";

    private readonly EditorDebugMarks _debugMarks;
    private readonly ProfileMargin _profileMargin;
    private bool _isLoading;

    public AsmEditorPane()
    {
        InitializeComponent();
        ApplyHighlighting(DefaultExtension);
        Editor.TextChanged += OnEditorTextChanged;
        Editor.Document.Changed += (_, change) =>
        {
            if (!_isLoading && EditorDebugMarks.GetMovedLines(Editor.Document, change) is { Count: not 0 } moved)
            {
                ViewModel?.NotifyLinesMoved(moved.Line, moved.Count);
            }
        };
        _debugMarks = new EditorDebugMarks(Editor, () => ViewModel);
        _profileMargin = new ProfileMargin(Editor, () => ViewModel);
        Editor.TextArea.KeyDown += OnEditorKeyDown;
    }

    private AsmEditorPaneViewModel? ViewModel => DataContext as AsmEditorPaneViewModel;

    private void OnEditorTextChanged(object? sender, EventArgs e) => ViewModel?.NotifyTextEdited(Editor.Text);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        viewModel.TextSetter = text =>
        {
            if (!string.Equals(Editor.Text, text, StringComparison.Ordinal))
            {
                SetText(text);
            }
        };
        viewModel.TextProvider = () => Editor.Text;
        viewModel.HighlightingApplier = ApplyHighlighting;
        viewModel.CaretMover = GoToLine;
        viewModel.MarksRefresher = () =>
        {
            _debugMarks.Refresh();
            _profileMargin.Refresh();
        };
        _profileMargin.Refresh();

        // This view instance may be freshly created by the docking system — restore text + highlighting.
        viewModel.RehydrateView();
    }

    /// <summary>Shows another text. Breakpoints must not move with it, as they do with an edit.</summary>
    private void SetText(string? text)
    {
        _isLoading = true;
        try
        {
            Editor.Text = text ?? string.Empty;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        int line = Editor.TextArea.Caret.Line;
        string? command = Shortcuts.Current.FindCommand(e);
        if (command == ShortcutMap.ToggleBreakpoint)
        {
            ViewModel?.ToggleBreakpoint(line);
            e.Handled = true;
        }
        else if (command == ShortcutMap.RunToCaret)
        {
            ViewModel?.RunToLine(line);
            e.Handled = true;
        }
    }

    private void ApplyHighlighting(string extension)
    {
        try
        {
            string? xshd = IdePlugins.Instance.FindLanguageForExtension(extension)?.GetHighlightingXshd();
            if (string.IsNullOrWhiteSpace(xshd))
            {
                Editor.SyntaxHighlighting = null;
                return;
            }

            using var textReader = new StringReader(xshd);
            using XmlReader reader = XmlReader.Create(textReader);
            Editor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        }
        catch
        {
            Editor.SyntaxHighlighting = null;
        }
    }

    private void GoToLine(int line, int column)
    {
        if (line < 1)
        {
            return;
        }

        AvaloniaEdit.Editing.Caret caret = Editor.TextArea.Caret;
        caret.Line = line;
        caret.Column = Math.Max(1, column);
        caret.BringCaretToView();
        Editor.ScrollToLine(line);
        Editor.Focus();
    }

    private void OnNewClick(object? sender, RoutedEventArgs e) => ViewModel?.NewBuffer();

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open assembly source",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Assembly source") { Patterns = ["*.asm", "*.z80", "*.inc", "*.s", "*.a80"] },
                    FilePickerFileTypes.All,
                ],
            });

            string? fileName = files.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }

            string text = await File.ReadAllTextAsync(fileName, Encoding.UTF8);
            SetText(text);
            viewModel.SetOpenedFile(fileName, text);
        }
        catch (Exception ex)
        {
            viewModel.StatusText = $"Open failed: {ex.Message}";
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is not { } viewModel)
        {
            return;
        }

        try
        {
            string? fileName = viewModel.CurrentFile;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save assembly source",
                    DefaultExtension = "asm",
                    SuggestedFileName = "main.asm",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("Assembly source") { Patterns = ["*.asm"] },
                        FilePickerFileTypes.All,
                    ],
                });

                fileName = file?.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    return;
                }
            }

            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(fileName, Editor.Text, encoding);
            viewModel.SetSavedFile(fileName);
        }
        catch (Exception ex)
        {
            viewModel.StatusText = $"Save failed: {ex.Message}";
        }
    }
}
