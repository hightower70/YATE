using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YATE.AvaloniaHost.Configuration;
using YATE.AvaloniaHost.Dialogs;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Views;

public partial class CpmDiskImageEditorPane : UserControl
{
    private const double DragStartDistance = 5;
    private PointerPressedEventArgs? _dragStartEvent;
    private Avalonia.Point _dragStartPoint;
    private DiskImageFileViewModel? _dragStartFile;
    private bool _dragStartedFromFileName;
    private bool _didStartDrag;
    private bool _isDragStarting;
    private bool _updatingHexEditorScrollBar;
    private byte[]? _lastSearchPattern;

    public CpmDiskImageEditorPane()
    {
        InitializeComponent();
        BinaryHexEditor.PasteCompleted += ReportPasteResult;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private CpmDiskImageEditorViewModel? ViewModel => DataContext as CpmDiskImageEditorViewModel;

    private async void OnNewClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not Window owner || ViewModel is null)
        {
            return;
        }

        var dialog = new CpmDiskImageFormatDialog();
        if (await dialog.ShowDialog<bool>(owner) && dialog.SelectedFormat is not null)
        {
            ViewModel.CreateImage(dialog.SelectedFormat);
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open CP/M disk image",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Disk images")
                {
                    Patterns = ["*.dsk", "*.img", "*.bin", "*.upm", "*.DSK", "*.IMG", "*.BIN", "*.UPM"]
                },
                FilePickerFileTypes.All
            ]
        });

        string? fileName = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        try
        {
            ViewModel.LoadImage(fileName, File.ReadAllBytes(fileName));
            var settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
            settings.SaveCpmDiskImageEditorSettings(new CpmDiskImageEditorSettings(fileName, ViewModel.CurrentFormat));
        }
        catch (Exception ex)
        {
            ViewModel.StatusText = $"Load failed: {ex.Message}";
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is null)
        {
            return;
        }

        string suggestedFileName = string.IsNullOrWhiteSpace(ViewModel.FileName)
            ? "disk.dsk"
            : Path.GetFileName(ViewModel.FileName);

        IStorageFile? file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save CP/M disk image",
            SuggestedFileName = suggestedFileName,
            FileTypeChoices =
            [
                new FilePickerFileType("Disk images")
                {
                    Patterns = ["*.dsk", "*.img", "*.bin", "*.upm"]
                },
                FilePickerFileTypes.All
            ]
        });

        string? fileName = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        if (ViewModel.SaveImage(fileName))
        {
            var settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
            settings.SaveCpmDiskImageEditorSettings(new CpmDiskImageEditorSettings(fileName, ViewModel.CurrentFormat));
        }
    }

    private async void OnFormatClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not Window owner || ViewModel is null)
        {
            return;
        }

        if (ViewModel.CurrentImage is null)
        {
            ViewModel.StatusText = "No disk image loaded.";
            return;
        }

        var dialog = new CpmDiskImageFormatDialog(
            "CP/M Disk Image Format",
            "Apply",
            ViewModel.CurrentFormat,
            ViewModel.CurrentImage);
        if (await dialog.ShowDialog<bool>(owner) && dialog.SelectedFormat is not null)
        {
            if (ViewModel.ChangeImageFormat(dialog.SelectedFormat) && ViewModel.HasImageFilePath)
            {
                var settings = new AvaloniaWindowPlacementSettings(AvaloniaSettingsPathProvider.GetConfigFileName());
                settings.SaveCpmDiskImageEditorSettings(new CpmDiskImageEditorSettings(ViewModel.FileName, ViewModel.CurrentFormat));
            }
        }
    }

    private void OnUnavailableToolClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.StatusText = "This disk editor action is not implemented yet.";
        }
    }

    private void OnEditClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.BeginEditSelectedFile();
    }

    private async void OnEditorBackClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (ViewModel.IsEditorDirty && !await ConfirmDiscardEditorChangesAsync())
        {
            return;
        }

        ViewModel.CancelFileEditor();
    }

    private void OnEditorApplyClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ApplyFileEditor();
    }

    private void OnEditorModeClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        ViewModel.SwitchEditorMode(ViewModel.IsBinaryEditorMode
            ? DiskFileEditorMode.Text
            : DiskFileEditorMode.Binary);
    }

    private async void OnEditorCancelClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (ViewModel.IsEditorDirty && !await ConfirmDiscardEditorChangesAsync())
        {
            return;
        }

        ViewModel.CancelFileEditor();
    }

    private async Task<bool> ConfirmDiscardEditorChangesAsync()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not Window owner)
        {
            return false;
        }

        var dialog = new ConfirmationDialog("Discard changes", "Discard the edited file changes?", "Discard");
        return await dialog.ShowDialog<bool>(owner);
    }

    private void OnHexEditorByteChanged(object? sender, EventArgs e)
    {
        ViewModel?.NotifyEditorBufferChanged();
    }

    private void OnHexEditorScrollChanged(object? sender, EventArgs e)
    {
        UpdateHexEditorScrollBar();
    }

    private void OnHexEditorCaretChanged(object? sender, EventArgs e)
    {
        ViewModel?.UpdateEditorCaretStatus(
            BinaryHexEditor.CaretOffset,
            BinaryHexEditor.CaretValue,
            BinaryHexEditor.PendingHighNibble,
            BinaryHexEditor.IsAsciiEditing,
            BinaryHexEditor.SelectionStart,
            BinaryHexEditor.SelectionEnd,
            BinaryHexEditor.SelectionLength);
    }

    private void OnHexEditorUndoClick(object? sender, RoutedEventArgs e)
    {
        BinaryHexEditor.UndoEdit();
    }

    private void OnHexEditorRedoClick(object? sender, RoutedEventArgs e)
    {
        BinaryHexEditor.RedoEdit();
    }

    private async void OnHexEditorCopyClick(object? sender, RoutedEventArgs e)
    {
        await BinaryHexEditor.CopySelectionToClipboardAsync();
    }

    private async void OnHexEditorCopyHexClick(object? sender, RoutedEventArgs e)
    {
        await BinaryHexEditor.CopySelectionToClipboardAsync(HexEditorCopyFormat.Hex);
    }

    private async void OnHexEditorCopyAsciiClick(object? sender, RoutedEventArgs e)
    {
        await BinaryHexEditor.CopySelectionToClipboardAsync(HexEditorCopyFormat.Ascii);
    }

    private async void OnHexEditorPasteClick(object? sender, RoutedEventArgs e)
    {
        await BinaryHexEditor.PasteFromClipboardAsync();
    }

    private void OnHexEditorSelectAllClick(object? sender, RoutedEventArgs e)
    {
        BinaryHexEditor.SelectAllBytes();
    }

    private void OnHexEditorSwitchModeClick(object? sender, RoutedEventArgs e)
    {
        BinaryHexEditor.ToggleActiveColumn();
    }

    private void OnFindHexClick(object? sender, RoutedEventArgs e)
    {
        if (!TryParseHexSearch(HexSearchTextBox.Text, out byte[] pattern, out string message))
        {
            if (ViewModel is not null)
            {
                ViewModel.StatusText = message;
            }

            return;
        }

        FindPattern(pattern, forward: true);
    }

    private void OnFindTextClick(object? sender, RoutedEventArgs e)
    {
        string text = AsciiSearchTextBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            if (ViewModel is not null)
            {
                ViewModel.StatusText = "Enter ASCII text to search.";
            }

            return;
        }

        if (text.Any(character => character > byte.MaxValue))
        {
            if (ViewModel is not null)
            {
                ViewModel.StatusText = "Search text contains character(s) outside the single-byte range.";
            }

            return;
        }

        FindPattern(Encoding.Latin1.GetBytes(text), forward: true);
    }

    private void OnFindPreviousClick(object? sender, RoutedEventArgs e)
    {
        if (_lastSearchPattern is null)
        {
            if (ViewModel is not null)
            {
                ViewModel.StatusText = "No previous search pattern.";
            }

            return;
        }

        FindPattern(_lastSearchPattern, forward: false);
    }

    private void OnGoToOffsetClick(object? sender, RoutedEventArgs e)
    {
        GoToOffset();
    }

    private void OnHexSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnFindHexClick(sender, e);
            e.Handled = true;
        }
    }

    private void OnAsciiSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnFindTextClick(sender, e);
            e.Handled = true;
        }
    }

    private void OnGoToOffsetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            GoToOffset();
            e.Handled = true;
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null || !ViewModel.IsBinaryEditorMode)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.F)
        {
            HexSearchTextBox.Focus();
            HexSearchTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.G)
        {
            GoToOffsetTextBox.Focus();
            GoToOffsetTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F3)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                OnFindPreviousClick(sender, e);
            }
            else if (_lastSearchPattern is not null)
            {
                FindPattern(_lastSearchPattern, forward: true);
            }

            e.Handled = true;
        }
    }

    private void ReportPasteResult(HexEditorPasteResult result)
    {
        if (ViewModel is null || !result.HasData)
        {
            return;
        }

        ViewModel.StatusText = result.WasTruncated
            ? $"Pasted {result.AppliedLength:N0} of {result.RequestedLength:N0} byte(s); clipped at end of file."
            : $"Pasted {result.AppliedLength:N0} byte(s).";
    }

    private void FindPattern(byte[] pattern, bool forward)
    {
        int foundOffset = BinaryHexEditor.FindBytes(pattern, forward);
        if (foundOffset >= 0)
        {
            _lastSearchPattern = pattern;
            if (ViewModel is not null)
            {
                ViewModel.StatusText = $"Found {pattern.Length:N0} byte(s) at {foundOffset:X6}.";
            }
        }
        else if (ViewModel is not null)
        {
            ViewModel.StatusText = "Search pattern not found.";
        }
    }

    private void GoToOffset()
    {
        if (!TryParseOffset(GoToOffsetTextBox.Text, out int offset))
        {
            if (ViewModel is not null)
            {
                ViewModel.StatusText = "Enter a valid offset, for example 0120 or 0x120.";
            }

            return;
        }

        if (!BinaryHexEditor.TryGoToOffset(offset))
        {
            if (ViewModel is not null)
            {
                ViewModel.StatusText = "Offset is outside the edited file.";
            }

            return;
        }

        if (ViewModel is not null)
        {
            ViewModel.StatusText = $"Moved to offset {offset:X6}.";
        }
    }

    private static bool TryParseHexSearch(string? text, out byte[] pattern, out string message)
    {
        pattern = [];
        message = string.Empty;
        string hexText = new((text ?? string.Empty).Where(Uri.IsHexDigit).ToArray());
        if (hexText.Length == 0)
        {
            message = "Enter HEX bytes to search.";
            return false;
        }

        if (hexText.Length % 2 != 0)
        {
            message = "HEX search must contain complete byte pairs.";
            return false;
        }

        pattern = new byte[hexText.Length / 2];
        for (int index = 0; index < pattern.Length; index++)
        {
            pattern[index] = byte.Parse(hexText.Substring(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return true;
    }

    private static bool TryParseOffset(string? text, out int offset)
    {
        string value = (text ?? string.Empty).Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
        }

        bool hexHint = value.Any(character => character is >= 'A' and <= 'F' or >= 'a' and <= 'f');
        return int.TryParse(
            value,
            hexHint ? NumberStyles.HexNumber : NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out offset);
    }

    private void OnHexEditorScrollBarValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingHexEditorScrollBar)
        {
            return;
        }

        BinaryHexEditor.SetFirstVisibleLine((int)Math.Round(e.NewValue));
    }

    private void UpdateHexEditorScrollBar()
    {
        _updatingHexEditorScrollBar = true;
        try
        {
            int maximum = Math.Max(0, BinaryHexEditor.TotalLineCount - BinaryHexEditor.VisibleLineCount);
            BinaryHexEditorScrollBar.Maximum = maximum;
            BinaryHexEditorScrollBar.ViewportSize = Math.Max(1, BinaryHexEditor.VisibleLineCount);
            BinaryHexEditorScrollBar.LargeChange = Math.Max(1, BinaryHexEditor.VisibleLineCount - 1);
            BinaryHexEditorScrollBar.Value = Math.Clamp(BinaryHexEditor.FirstVisibleLine, 0, maximum);
            BinaryHexEditorScrollBar.IsVisible = maximum > 0;
        }
        finally
        {
            _updatingHexEditorScrollBar = false;
        }
    }

    private async void OnExtractClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is null)
        {
            return;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Extract CP/M file(s) to folder",
            AllowMultiple = false
        });

        string? folderName = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return;
        }

        ViewModel.ExtractFiles(GetSelectedFiles(), folderName);
    }

    private async void OnAddClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add file(s) to CP/M disk image",
            AllowMultiple = true,
            FileTypeFilter = [FilePickerFileTypes.All]
        });

        string[] fileNames = files
            .Select(file => file.TryGetLocalPath())
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
            .Select(fileName => fileName!)
            .ToArray();

        await ImportFilesAsync(fileNames);
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not Window owner || ViewModel is null)
        {
            return;
        }

        DiskImageFileViewModel[] selectedFiles = GetSelectedFiles();
        if (selectedFiles.Length == 0)
        {
            ViewModel.StatusText = "Select file(s) to delete.";
            return;
        }

        string message = selectedFiles.Length == 1
            ? $"Delete {selectedFiles[0].FileName} from the disk image?"
            : $"Delete {selectedFiles.Length} files from the disk image?";
        var dialog = new ConfirmationDialog("Delete file", message, "Delete");
        if (await dialog.ShowDialog<bool>(owner))
        {
            ViewModel.DeleteFiles(selectedFiles);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = ViewModel?.CurrentImage is not null &&
            ViewModel.IsFileListVisible &&
            e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true; // before the first await, or the main window would start the file
        if (ViewModel is null)
        {
            return;
        }

        string[] fileNames = e.DataTransfer.TryGetFiles()?
            .Select(file => file.TryGetLocalPath())
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName) && File.Exists(fileName))
            .Select(fileName => fileName!)
            .ToArray() ?? [];

        await ImportFilesAsync(fileNames);
    }

    private async Task ImportFilesAsync(string[] fileNames)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not Window owner || ViewModel is null)
        {
            return;
        }

        if (fileNames.Length == 0)
        {
            ViewModel.StatusText = "No file was selected.";
            return;
        }

        int addedCount = 0;
        int skippedCount = 0;
        foreach (string fileName in fileNames)
        {
            DiskImageFileImportCheck importCheck = ViewModel.CheckFileImport(fileName);
            if (!importCheck.CanImport)
            {
                skippedCount++;
                ViewModel.StatusText = string.IsNullOrWhiteSpace(importCheck.Message)
                    ? $"Skipped {Path.GetFileName(fileName)}."
                    : importCheck.Message;
                continue;
            }

            bool replaceExisting = false;
            if (importCheck.ExistingFile is not null)
            {
                var dialog = new FileImportConflictDialog(importCheck.ImageFileName);
                FileImportConflictResult result = await dialog.ShowDialog<FileImportConflictResult>(owner);
                if (result == FileImportConflictResult.Cancel)
                {
                    ViewModel.StatusText = $"Imported {addedCount} file(s), skipped {skippedCount}.";
                    return;
                }

                if (result == FileImportConflictResult.Skip)
                {
                    skippedCount++;
                    continue;
                }

                replaceExisting = true;
            }

            if (ViewModel.AddFile(fileName, replaceExisting))
            {
                addedCount++;
            }
            else
            {
                skippedCount++;
            }
        }

        ViewModel.StatusText = skippedCount == 0
            ? $"Imported {addedCount} file(s)."
            : $"Imported {addedCount} file(s), skipped {skippedCount}.";
    }

    private void OnFileRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: DiskImageFileViewModel file } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragStartEvent = e;
        _dragStartPoint = e.GetPosition(this);
        _dragStartFile = file;
        _dragStartedFromFileName = false;
        _didStartDrag = false;
        _isDragStarting = false;
    }

    private async void OnFileRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStartEvent is null || _dragStartFile is null || _isDragStarting || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Avalonia.Point currentPoint = e.GetPosition(this);
        if (Math.Abs(currentPoint.X - _dragStartPoint.X) < DragStartDistance &&
            Math.Abs(currentPoint.Y - _dragStartPoint.Y) < DragStartDistance)
        {
            return;
        }

        _isDragStarting = true;
        _didStartDrag = true;
        try
        {
            await StartFileDragAsync(_dragStartEvent, _dragStartFile);
        }
        finally
        {
            ClearDragState();
        }
    }

    private void OnFileRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        ClearDragState();
    }

    private async Task StartFileDragAsync(PointerPressedEventArgs dragStartEvent, DiskImageFileViewModel dragStartFile)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ViewModel is null)
        {
            return;
        }

        DiskImageFileViewModel[] files = GetSelectedFiles();
        if (!files.Contains(dragStartFile))
        {
            files = [dragStartFile];
        }

        string[] exportedFileNames = ViewModel.ExportFilesToTemporaryFolder(files);
        if (exportedFileNames.Length == 0)
        {
            return;
        }

        DataTransfer dataTransfer = new();
        foreach (string exportedFileName in exportedFileNames)
        {
            IStorageFile? storageFile = await topLevel.StorageProvider.TryGetFileFromPathAsync(exportedFileName);
            if (storageFile is not null)
            {
                dataTransfer.Add(DataTransferItem.CreateFile(storageFile));
            }
        }

        if (dataTransfer.Items.Count == 0)
        {
            ViewModel.StatusText = "Drag export failed: exported files could not be attached.";
            return;
        }

        await DragDrop.DoDragDropAsync(dragStartEvent, dataTransfer, DragDropEffects.Copy);
    }

    private void ClearDragState()
    {
        _dragStartEvent = null;
        _dragStartFile = null;
        _dragStartedFromFileName = false;
        _didStartDrag = false;
        _isDragStarting = false;
    }

    private void OnRenameClick(object? sender, RoutedEventArgs e)
    {
        BeginRename(GetSelectedFileForRename());
    }

    private async void OnPropertiesClick(object? sender, RoutedEventArgs e)
    {
        await ShowFilePropertiesAsync(GetSelectedFileForRename());
    }

    private async void OnFileMetadataDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: DiskImageFileViewModel file })
        {
            return;
        }

        await ShowFilePropertiesAsync(file);
        e.Handled = true;
    }

    private async Task ShowFilePropertiesAsync(DiskImageFileViewModel? file)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is not Window owner || ViewModel is null)
        {
            return;
        }

        if (file is null)
        {
            ViewModel.StatusText = "Select a file.";
            return;
        }

        var dialog = new CpmFilePropertiesDialog(file);
        if (await dialog.ShowDialog<bool>(owner))
        {
            ViewModel.SetFileProperties(file, dialog.UserArea, dialog.IsReadOnly, dialog.IsHidden, dialog.IsArchive);
        }
    }

    private void OnFileNamePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: DiskImageFileViewModel file })
        {
            return;
        }

        if (FilesListBox.SelectedItems?.Contains(file) == true)
        {
            _dragStartEvent = e;
            _dragStartPoint = e.GetPosition(this);
            _dragStartFile = file;
            _dragStartedFromFileName = true;
            _didStartDrag = false;
            _isDragStarting = false;
            e.Handled = true;
        }
    }

    private void OnFileNamePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStartedFromFileName && !_didStartDrag && _dragStartFile is not null)
        {
            BeginRename(_dragStartFile);
            e.Handled = true;
        }

        ClearDragState();
    }

    private void OnFileNameEditLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DiskImageFileViewModel file })
        {
            ViewModel?.CommitRename(file);
        }
    }

    private void OnFileNameEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: DiskImageFileViewModel file } || ViewModel is null)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            ViewModel.CommitRename(file);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CancelRename(file);
            e.Handled = true;
        }
    }

    private void OnTextFileEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null || sender is not TextBox textBox)
        {
            return;
        }

        if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ViewModel.SetCpmTextEndAt(textBox.CaretIndex);
            e.Handled = true;
        }
    }

    private DiskImageFileViewModel? GetSelectedFileForRename()
    {
        return FilesListBox.SelectedItems?.OfType<DiskImageFileViewModel>().FirstOrDefault()
            ?? ViewModel?.SelectedFile;
    }

    private DiskImageFileViewModel[] GetSelectedFiles()
    {
        return FilesListBox.SelectedItems?.OfType<DiskImageFileViewModel>().ToArray()
            ?? (ViewModel?.SelectedFile is null ? [] : [ViewModel.SelectedFile]);
    }

    private void BeginRename(DiskImageFileViewModel? file)
    {
        if (ViewModel is null)
        {
            return;
        }

        ViewModel.BeginRename(file);
        if (file is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            TextBox? textBox = FilesListBox
                .GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(control => ReferenceEquals(control.DataContext, file) && control.IsVisible);
            if (textBox is null)
            {
                return;
            }

            textBox.Focus();
            textBox.SelectAll();
        });
    }
}
