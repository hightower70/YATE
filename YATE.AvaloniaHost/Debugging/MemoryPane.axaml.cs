using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.Commands;
using YATE.AvaloniaHost.Views;

namespace YATE.AvaloniaHost.Debugging;

public partial class MemoryPane : DebugPaneView
{
    public MemoryPane()
    {
        InitializeComponent();
    }

    private MemoryPaneViewModel? ViewModel => DataContext as MemoryPaneViewModel;

    protected override void Connect(DebugPaneViewModel viewModel)
    {
        ((MemoryPaneViewModel)viewModel).BufferChanged += OnBufferChanged;
        ((MemoryPaneViewModel)viewModel).OffsetRequested += OnOffsetRequested;
    }

    protected override void Disconnect(DebugPaneViewModel viewModel)
    {
        ((MemoryPaneViewModel)viewModel).BufferChanged -= OnBufferChanged;
        ((MemoryPaneViewModel)viewModel).OffsetRequested -= OnOffsetRequested;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        TextBox? box = Shortcuts.Current.FindCommand(e) switch
        {
            ShortcutMap.GoTo => GoToBox,
            ShortcutMap.Find => FindBox,
            _ => null
        };
        if (box is not null)
        {
            box.Focus();
            box.SelectAll();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private void OnBufferChanged() => HexEditor.InvalidateVisual();

    private void OnOffsetRequested(int offset)
    {
        int line = offset / HexEditorControl.BytesPerLine;
        if (line < HexEditor.FirstVisibleLine || line > HexEditor.FirstVisibleLine + HexEditor.VisibleLineCount - 2)
        {
            HexEditor.SetFirstVisibleLine(line); // what follows is of more interest than what is before
        }

        HexEditor.TryGoToOffset(offset);
    }

    private void OnGoToKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.GoTo(GoToBox.Text ?? string.Empty);
            HexEditor.Focus();
            e.Handled = true;
        }
    }

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ViewModel is not { } viewModel)
        {
            return;
        }

        e.Handled = true;
        if (viewModel.ParsePattern(FindBox.Text ?? string.Empty) is { } pattern &&
            HexEditor.FindBytes(pattern, forward: !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) < 0)
        {
            viewModel.ReportNotFound();
        }
    }

    private void OnByteChanged(object? sender, EventArgs e) => ViewModel?.OnEdited();

    private void OnWriteRefused(object? sender, EventArgs e) => ViewModel?.ReportReadOnly();

    private void OnCaretChanged(object? sender, EventArgs e) => ViewModel?.CaretChanged(HexEditor.CaretOffset, HexEditor.SelectionLength);

    private void OnScrollChanged(object? sender, EventArgs e)
    {
        int first = HexEditor.FirstVisibleLine; // changing the maximum can change the value
        VerticalBar.ViewportSize = HexEditor.VisibleLineCount;
        VerticalBar.LargeChange = HexEditor.VisibleLineCount;
        VerticalBar.Maximum = Math.Max(0, HexEditor.TotalLineCount - HexEditor.VisibleLineCount);
        VerticalBar.Value = first;
    }

    private void OnScrollBarChanged(object? sender, RangeBaseValueChangedEventArgs e) =>
        HexEditor.SetFirstVisibleLine((int)Math.Round(e.NewValue));

    private void OnUndoClick(object? sender, RoutedEventArgs e) => HexEditor.UndoEdit();
    private void OnRedoClick(object? sender, RoutedEventArgs e) => HexEditor.RedoEdit();
    private void OnCopyClick(object? sender, RoutedEventArgs e) => _ = HexEditor.CopySelectionToClipboardAsync();
    private void OnPasteClick(object? sender, RoutedEventArgs e) => _ = HexEditor.PasteFromClipboardAsync();
    private void OnSwitchColumnClick(object? sender, RoutedEventArgs e) => HexEditor.ToggleActiveColumn();
}
