using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace YATE.AvaloniaHost.ViewModels;

/// <summary>
/// View model for the assembly editor pane. The canonical text lives here (not just in the AvaloniaEdit
/// control) so it survives the view being recreated by the docking system when the pane is moved, floated
/// or re-docked. The live control is reached through the delegates the view wires up on data-context change.
/// </summary>
public sealed class AsmEditorPaneViewModel : ViewModelBase
{
    private string _text = string.Empty;
    private string? _currentFile;
    private string _statusText = "Ready";
    private string _extension = ".asm";

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>The file currently open, or <c>null</c>.</summary>
    public string? CurrentFile => _currentFile;

    /// <summary>The extension driving syntax highlighting (the view applies it).</summary>
    public string Extension => _extension;

    /// <summary>Set by the view: pushes text into the live editor control.</summary>
    public Action<string>? TextSetter { get; set; }

    /// <summary>Set by the view: reads the current text from the live editor control.</summary>
    public Func<string>? TextProvider { get; set; }

    /// <summary>Set by the view: applies syntax highlighting for a file extension.</summary>
    public Action<string>? HighlightingApplier { get; set; }

    /// <summary>Set by the view: moves the caret to a 1-based line/column.</summary>
    public Action<int, int>? CaretMover { get; set; }

    /// <summary>Called by the view whenever the editor text changes, keeping the canonical copy current.</summary>
    public void NotifyTextEdited(string text) => _text = text ?? string.Empty;

    /// <summary>The current text — from the live control when attached, else the canonical copy.</summary>
    public string GetText() => TextProvider?.Invoke() ?? _text;

    /// <summary>Rehydrates a freshly-created view from the canonical state (text + highlighting).</summary>
    public void RehydrateView()
    {
        TextSetter?.Invoke(_text);
        HighlightingApplier?.Invoke(_extension);
    }

    public async Task LoadFileAsync(string path)
    {
        string text = await File.ReadAllTextAsync(path, Encoding.UTF8);
        _text = text;
        _currentFile = path;
        _extension = Path.GetExtension(path);
        TextSetter?.Invoke(text);
        HighlightingApplier?.Invoke(_extension);
        StatusText = $"Opened {Path.GetFileName(path)}";
    }

    public async Task SaveCurrentAsync()
    {
        if (string.IsNullOrEmpty(_currentFile))
        {
            return;
        }

        _text = GetText();
        await File.WriteAllTextAsync(_currentFile, _text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        StatusText = $"Saved {Path.GetFileName(_currentFile)}";
    }

    /// <summary>Clears the editor to a new, unsaved buffer.</summary>
    public void NewBuffer()
    {
        _text = string.Empty;
        _currentFile = null;
        _extension = ".asm";
        TextSetter?.Invoke(string.Empty);
        HighlightingApplier?.Invoke(_extension);
        StatusText = "New file";
    }

    /// <summary>Adopts an externally-provided path/text (e.g. the view's Open/Save toolbar buttons).</summary>
    public void SetOpenedFile(string path, string text)
    {
        _text = text;
        _currentFile = path;
        _extension = Path.GetExtension(path);
        HighlightingApplier?.Invoke(_extension);
        StatusText = $"Opened {Path.GetFileName(path)}";
    }

    public void SetSavedFile(string path)
    {
        _currentFile = path;
        StatusText = $"Saved {Path.GetFileName(path)}";
    }

    /// <summary>Retargets the open file after it was moved/renamed on disk (content unchanged).</summary>
    public void NotifyFileMoved(string oldPath, string newPath)
    {
        if (string.Equals(_currentFile, oldPath, StringComparison.OrdinalIgnoreCase))
        {
            _currentFile = newPath;
            StatusText = $"Renamed to {Path.GetFileName(newPath)}";
        }
    }

    /// <summary>Clears the editor if it is showing <paramref name="path"/> (after it was deleted).</summary>
    public void CloseIfOpen(string path)
    {
        if (string.Equals(_currentFile, path, StringComparison.OrdinalIgnoreCase))
        {
            _text = string.Empty;
            _currentFile = null;
            TextSetter?.Invoke(string.Empty);
            StatusText = "File deleted";
        }
    }

    public void GoToLine(int line, int column = 1) => CaretMover?.Invoke(line, Math.Max(1, column));
}
