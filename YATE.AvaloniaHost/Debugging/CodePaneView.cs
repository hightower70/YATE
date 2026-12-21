using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Commands;

namespace YATE.AvaloniaHost.Debugging;

/// <summary>The common part of the disassembly and the listing.</summary>
public abstract class CodePaneView : DebugPaneView
{
    protected abstract CodeView CodeRows { get; }
    protected abstract TextBox GoToInput { get; }
    protected CodePaneViewModel? ViewModel => DataContext as CodePaneViewModel;

    protected override void Connect(DebugPaneViewModel viewModel) => CodeRows.Rows = (CodePaneViewModel)viewModel;

    protected override void Disconnect(DebugPaneViewModel viewModel) => CodeRows.Rows = null;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Shortcuts.Current.FindCommand(e) == ShortcutMap.GoTo)
        {
            GoToInput.Focus();
            GoToInput.SelectAll();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected void OnGoToKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.GoTo(GoToInput.Text ?? string.Empty);
            CodeRows.FocusRows();
            e.Handled = true;
        }
    }

    protected void OnProgramCounterClick(object? sender, RoutedEventArgs e) => ViewModel?.GoToProgramCounter();
    protected void OnToggleBreakpointClick(object? sender, RoutedEventArgs e) => ViewModel?.ToggleBreakpoint(CodeRows.CaretRow);
    protected void OnRunToClick(object? sender, RoutedEventArgs e) => ViewModel?.RunTo(CodeRows.CaretRow);
    protected void OnSetNextInstructionClick(object? sender, RoutedEventArgs e) => ViewModel?.SetNextInstruction(CodeRows.CaretRow);
    protected void OnActivateClick(object? sender, RoutedEventArgs e) => ViewModel?.Activate(CodeRows.CaretRow);
    protected void OnGoBackClick(object? sender, RoutedEventArgs e) => ViewModel?.GoBack();
    protected void OnCopyClick(object? sender, RoutedEventArgs e) => CodeRows.CopySelection();
}
