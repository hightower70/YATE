using System;
using System.Collections.Generic;

namespace YATE.AvaloniaHost.Debugging;

public enum CodeMark
{
    None,
    Breakpoint,
    DisabledBreakpoint
}

public enum CodeTextKind
{
    Plain,
    Address,
    Label,
    Instruction,
    Muted
}

/// <param name="Column">The first character position.</param>
public readonly record struct CodeText(int Column, string Text, CodeTextKind Kind);

public sealed record CodeRow(CodeMark Mark, bool IsCurrent, IReadOnlyList<CodeText> Texts);

/// <summary>The lines of a <see cref="CodeView"/>.</summary>
public interface ICodeRows
{
    /// <summary>The lines are others now, or look different.</summary>
    event Action? RowsChanged;

    /// <summary>Asks the view to show and select a line.</summary>
    event Action<int>? RowRequested;

    int RowCount { get; }

    CodeRow GetRow(int row);

    /// <summary>Something that stays with a line when the lines change, so that the view does not jump.</summary>
    int GetRowKey(int row);

    int FindRow(int key);

    void SelectionChanged(int firstRow, int lastRow);
    void ToggleBreakpoint(int row);

    /// <summary>Double click or Enter.</summary>
    void Activate(int row);

    void RunTo(int row);
    void GoBack();
}
