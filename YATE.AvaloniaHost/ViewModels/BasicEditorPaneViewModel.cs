using System;

namespace YATE.AvaloniaHost.ViewModels;

/// <summary>
/// View model for the BASIC editor pane. Holds only status/metadata; the editor text itself lives in
/// the AvaloniaEdit control and is accessed through the <see cref="TextProvider"/> / <see cref="TextSetter"/>
/// delegates the view wires up. Emulator memory access is delegated to the host through events, because
/// the host owns the emulator core and its lock.
/// </summary>
public sealed class BasicEditorPaneViewModel : ViewModelBase
{
    private string _fileName = "(untitled)";
    private string _statusText = "Ready";
    private string _text = string.Empty;
    private bool _isAutoSyncEnabled;

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>
    /// Canonical editor text. Kept here (not just in the AvaloniaEdit control) so the content survives
    /// the view being recreated by the docking system when the pane loses/regains focus.
    /// </summary>
    public string Text
    {
        get => _text;
        private set => _text = value ?? string.Empty;
    }

    /// <summary>
    /// When enabled, the editor commits its content to TVC memory when it loses focus and refreshes
    /// its content from TVC memory when it regains focus (both best-effort — see the host handlers).
    /// </summary>
    public bool IsAutoSyncEnabled
    {
        get => _isAutoSyncEnabled;
        set => SetProperty(ref _isAutoSyncEnabled, value);
    }

    /// <summary>
    /// True while the pane is hosted in a floating Dock window. In that mode autosync is driven by the
    /// floating window's activation (the docking FocusedDockableChanged signal does not fire for it).
    /// </summary>
    public bool IsFloating { get; set; }

    /// <summary>Temporarily disables autosync while the pane runs its own dialogs (Open/Save/Renumber).</summary>
    public bool SuppressAutoSync { get; set; }

    /// <summary>Set by the view to push text into the live editor control (when one is attached).</summary>
    public Action<string>? TextSetter { get; set; }

    /// <summary>Raised when the user asks to read the program currently in TVC memory into the editor.</summary>
    public event EventHandler? ReadFromTvcRequested;

    /// <summary>Raised when the user asks to tokenize the editor text and load it into TVC memory.</summary>
    public event EventHandler<string>? SendToTvcRequested;

    /// <summary>Raised when the user asks to compile the editor text and run the machine code.</summary>
    public event EventHandler<string>? CompileAndRunRequested;

    /// <summary>Autosync (floating window): refresh the editor from TVC memory.</summary>
    public event EventHandler? AutoSyncReadRequested;

    /// <summary>Autosync (floating window): commit the editor text to TVC memory.</summary>
    public event EventHandler<string>? AutoSyncSendRequested;

    public void RequestAutoSyncRead() => AutoSyncReadRequested?.Invoke(this, EventArgs.Empty);

    public void RequestAutoSyncSend() => AutoSyncSendRequested?.Invoke(this, GetText());

    /// <summary>Called by the view whenever the editor text changes, keeping the canonical copy current.</summary>
    public void NotifyTextEdited(string text) => _text = text ?? string.Empty;

    public string GetText() => _text;

    /// <summary>Replaces the text both in the canonical store and (if attached) the live editor control.</summary>
    public void SetText(string text)
    {
        _text = text ?? string.Empty;
        TextSetter?.Invoke(_text);
    }

    public void RequestReadFromTvc() => ReadFromTvcRequested?.Invoke(this, EventArgs.Empty);

    public void RequestSendToTvc() => SendToTvcRequested?.Invoke(this, GetText());

    public void RequestCompileAndRun() => CompileAndRunRequested?.Invoke(this, GetText());

    /// <summary>Breakpoints and the line the interpreter runs, by BASIC line number.</summary>
    public Debugging.BasicEditorDebugState Debug { get; } = new();
}
