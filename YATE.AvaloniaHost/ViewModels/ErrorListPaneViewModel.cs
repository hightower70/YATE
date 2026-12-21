using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using YATE.AvaloniaHost.Ide;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.ViewModels;

/// <summary>
/// View model for the IDE error/output list. Holds the diagnostics so they survive the view being
/// recreated by the docking system (the pane must be dockable/floatable anywhere), and raises an event
/// when a diagnostic is activated so the host can navigate the editor to it. Also serves as the host
/// <see cref="IErrorSink"/>/<see cref="IOutputSink"/> given to plug-ins (Output is split into its own pane
/// in a later phase).
/// </summary>
public sealed class ErrorListPaneViewModel : ViewModelBase, IErrorSink, IOutputSink
{
    public ObservableCollection<DiagnosticListItem> Items { get; } = new();

    /// <summary>Raised when a diagnostic with a source location is activated (double-clicked).</summary>
    public event Action<Diagnostic>? DiagnosticActivated;

    public void Clear() => Items.Clear();

    public void Add(Diagnostic diagnostic) => Items.Add(new DiagnosticListItem(diagnostic));

    public void Add(string message, DiagnosticSeverity severity = DiagnosticSeverity.Info) =>
        Items.Add(new DiagnosticListItem(new Diagnostic(severity, message)));

    public void Activate(DiagnosticListItem? item)
    {
        if (item is not null)
        {
            DiagnosticActivated?.Invoke(item.Diagnostic);
        }
    }

    // --- IErrorSink / IOutputSink (host services handed to plug-ins) ---------------------------------

    void IErrorSink.Report(IReadOnlyList<Diagnostic> diagnostics)
    {
        Clear();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            Add(diagnostic);
        }
    }

    void IErrorSink.Clear() => Clear();

    void IOutputSink.AppendLine(string text) => Add(text, DiagnosticSeverity.Info);

    void IOutputSink.Clear() => Clear();
}
