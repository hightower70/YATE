using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using YATE.Core.Editing;
using YATE.Core.Emulation.Files;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class Fat12DiskImageEditorViewModel : ViewModelBase
{
    private string _fileName = string.Empty;
    private string _statusText = "No disk image loaded";
    private string _geometryText = string.Empty;
    private string _freeSpaceText = string.Empty;
    private MemoryBackedFloppyDiskImageProvider? _provider;
    private IDiskImageFileSystem? _fileSystem;
    private byte[]? _image;
    private DiskImageFileViewModel? _selectedFile;
    private DiskImageFileViewModel? _editedFile;
    private HexByteBuffer? _editorBuffer;
    private string _editorTitle = string.Empty;
    private string _editorCaretText = string.Empty;
    private string _textEditorContent = string.Empty;
    private bool _isTextEditorDirty;
    private DiskFileEditorMode _editorMode = DiskFileEditorMode.Binary;
    private bool _isAutoSaveEnabled = true;
    private bool _hasImageFilePath;

    public ObservableCollection<DiskImageFileViewModel> Files { get; } = new();

    public string FileName
    {
        get => _fileName;
        private set => SetProperty(ref _fileName, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string GeometryText
    {
        get => _geometryText;
        private set => SetProperty(ref _geometryText, value);
    }

    public string FreeSpaceText
    {
        get => _freeSpaceText;
        private set => SetProperty(ref _freeSpaceText, value);
    }

    public MemoryBackedFloppyDiskImageProvider? Provider => _provider;
    public byte[]? CurrentImage => _image;
    public HexByteBuffer? EditorBuffer => _editorBuffer;
    public bool HasImageFilePath => _hasImageFilePath;
    public bool IsEditingFile => _editorBuffer is not null;
    public bool IsFileListVisible => !IsEditingFile;
    public bool IsEditorDirty => _editorBuffer?.IsDirty == true || _isTextEditorDirty;
    public string EditorDirtyText => IsEditorDirty
        ? $"Modified ({_editorBuffer?.ChangedByteCount ?? 0:N0} byte(s))"
        : "Unchanged";
    public bool IsBinaryEditorMode => _editorMode == DiskFileEditorMode.Binary;
    public bool IsTextEditorMode => _editorMode == DiskFileEditorMode.Text;

    public string EditorTitle
    {
        get => _editorTitle;
        private set => SetProperty(ref _editorTitle, value);
    }

    public string EditorCaretText
    {
        get => _editorCaretText;
        private set => SetProperty(ref _editorCaretText, value);
    }

    public string TextEditorContent
    {
        get => _textEditorContent;
        set
        {
            if (SetProperty(ref _textEditorContent, value))
            {
                _isTextEditorDirty = _editorMode == DiskFileEditorMode.Text;
                NotifyEditorDirtyChanged();
            }
        }
    }

    public bool IsAutoSaveEnabled
    {
        get => _isAutoSaveEnabled;
        set => SetProperty(ref _isAutoSaveEnabled, value);
    }

    public DiskImageFileViewModel? SelectedFile
    {
        get => _selectedFile;
        set => SetProperty(ref _selectedFile, value);
    }

    public void LoadImage(string fileName, byte[] image)
    {
        _provider?.Dispose();
        var geometry = FloppyDiskGeometryDetector.Detect(image);
        _provider = new MemoryBackedFloppyDiskImageProvider(image, geometry);
        _image = image;
        _fileSystem = PortableFat12DiskFileSystem.Read(image);
        _hasImageFilePath = true;

        FileName = fileName;
        GeometryText = _fileSystem.FormatDescription;
        RefreshFileList();
        StatusText = $"{Files.Count} file(s)";
    }

    public void CreateImage()
    {
        byte[] image = PortableFat12DiskFormat.Fat720K.CreateEmptyImage();
        LoadImage("Untitled FAT12 image", image);
        _hasImageFilePath = false;
        _provider?.MarkDirty();
        StatusText = "New 720K FAT12 disk image created.";
        OnPropertyChanged(nameof(HasImageFilePath));
    }

    public bool SaveImage(string fileName)
    {
        if (_image is null)
        {
            StatusText = "No disk image loaded.";
            return false;
        }

        try
        {
            File.WriteAllBytes(fileName, _image);
            FileName = fileName;
            _hasImageFilePath = true;
            _provider?.MarkClean();
            StatusText = $"Saved {Path.GetFileName(fileName)}.";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Save failed: {ex.Message}";
            return false;
        }
    }

    public bool TryLoadImage(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(fileName))
        {
            return false;
        }

        try
        {
            LoadImage(fileName, File.ReadAllBytes(fileName));
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Load failed: {ex.Message}";
            return false;
        }
    }

    public bool ExtractFiles(IEnumerable<DiskImageFileViewModel> files, string targetFolder)
    {
        if (_image is null || _fileSystem is null)
        {
            StatusText = "No disk image loaded.";
            return false;
        }

        DiskImageFileViewModel[] selectedFiles = files.ToArray();
        if (selectedFiles.Length == 0)
        {
            StatusText = "Select file(s) to extract.";
            return false;
        }

        try
        {
            foreach (DiskImageFileViewModel file in selectedFiles)
            {
                byte[] content = _fileSystem.ReadFile(_image, file.Entry);
                File.WriteAllBytes(Path.Combine(targetFolder, file.FileName), content);
            }

            StatusText = $"Extracted {selectedFiles.Length} file(s).";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Extract failed: {ex.Message}";
            return false;
        }
    }

    public DiskImageFileImportCheck CheckFileImport(string fileName)
    {
        if (_image is null || _fileSystem is null)
        {
            return new DiskImageFileImportCheck(fileName, string.Empty, null, "No disk image loaded.", false);
        }

        string imageFileName = _fileSystem.NormalizeFileName(Path.GetFileName(fileName));
        if (!_fileSystem.IsValidFileName(imageFileName, out string message))
        {
            return new DiskImageFileImportCheck(fileName, imageFileName, null, message, false);
        }

        DiskImageFileViewModel? existingFile = Files.FirstOrDefault(file =>
            string.Equals(file.FileName, imageFileName, StringComparison.OrdinalIgnoreCase));

        return new DiskImageFileImportCheck(fileName, imageFileName, existingFile, string.Empty, true);
    }

    public bool AddFile(string fileName, bool replaceExisting)
    {
        if (_image is null || _fileSystem is null)
        {
            StatusText = "No disk image loaded.";
            return false;
        }

        DiskImageFileImportCheck importCheck = CheckFileImport(fileName);
        if (!importCheck.CanImport)
        {
            StatusText = string.IsNullOrWhiteSpace(importCheck.Message)
                ? $"Cannot import {Path.GetFileName(fileName)}."
                : importCheck.Message;
            return false;
        }

        if (importCheck.ExistingFile is not null && !replaceExisting)
        {
            StatusText = $"{importCheck.ImageFileName} already exists.";
            return false;
        }

        if (importCheck.ExistingFile is not null)
        {
            StatusText = "Replacing FAT12 files is not implemented yet.";
            return false;
        }

        try
        {
            bool added = _fileSystem.AddFile(_image, fileName, File.ReadAllBytes(fileName), out string addMessage);
            RefreshFileList();
            if (!added)
            {
                StatusText = addMessage;
                return false;
            }

            _provider?.MarkDirty();
            if (AutoSaveIfNeeded())
            {
                return true;
            }

            StatusText = addMessage;
            return true;
        }
        catch (Exception ex)
        {
            RefreshFileList();
            StatusText = $"Add failed: {ex.Message}";
            return false;
        }
    }

    public string[] ExportFilesToTemporaryFolder(IEnumerable<DiskImageFileViewModel> files)
    {
        if (_image is null || _fileSystem is null)
        {
            StatusText = "No disk image loaded.";
            return [];
        }

        DiskImageFileViewModel[] selectedFiles = files.ToArray();
        if (selectedFiles.Length == 0)
        {
            StatusText = "Select file(s) to extract.";
            return [];
        }

        string exportFolder = CreateTemporaryExportFolder();
        try
        {
            List<string> exportedFiles = new();
            foreach (DiskImageFileViewModel file in selectedFiles)
            {
                byte[] content = _fileSystem.ReadFile(_image, file.Entry);
                string targetFileName = Path.Combine(exportFolder, file.FileName);
                File.WriteAllBytes(targetFileName, content);
                exportedFiles.Add(targetFileName);
            }

            StatusText = $"Prepared {exportedFiles.Count} file(s) for drag export.";
            return exportedFiles.ToArray();
        }
        catch (Exception ex)
        {
            StatusText = $"Drag export failed: {ex.Message}";
            return [];
        }
    }

    public bool BeginEditSelectedFile()
    {
        return BeginEditFile(SelectedFile);
    }

    public bool BeginEditFile(DiskImageFileViewModel? file)
    {
        if (_image is null || _fileSystem is null)
        {
            StatusText = "No disk image loaded.";
            return false;
        }

        if (file is null)
        {
            StatusText = "Select a file to edit.";
            return false;
        }

        byte[] content = _fileSystem.ReadFile(_image, file.Entry);
        _editedFile = file;
        _editorBuffer = new HexByteBuffer(content);
        _editorMode = DiskFileEditorMode.Binary;
        _isTextEditorDirty = false;
        _textEditorContent = string.Empty;
        EditorTitle = $"{file.FileName} - {content.Length:N0} byte(s)";
        NotifyEditorModeChanged();
        StatusText = $"Editing {file.FileName}.";
        UpdateEditorCaretStatus(0, content.Length > 0 ? content[0] : (byte)0, -1, false, 0, 0, 0);
        return true;
    }

    public bool SwitchEditorMode(DiskFileEditorMode mode)
    {
        if (_editorBuffer is null || _editorMode == mode)
        {
            return true;
        }

        if (_editorMode == DiskFileEditorMode.Text && !TryCommitTextEditorContent())
        {
            return false;
        }

        _editorMode = mode;
        if (_editorMode == DiskFileEditorMode.Text)
        {
            _textEditorContent = Encoding.Latin1.GetString(_editorBuffer.Bytes).TrimEnd('\0');
            _isTextEditorDirty = false;
            OnPropertyChanged(nameof(TextEditorContent));
        }

        NotifyEditorModeChanged();
        return true;
    }

    public bool ApplyFileEditor()
    {
        if (_image is null || _fileSystem is null || _editedFile is null || _editorBuffer is null)
        {
            StatusText = "No file is being edited.";
            return false;
        }

        if (_editorMode == DiskFileEditorMode.Text && !TryCommitTextEditorContent())
        {
            return false;
        }

        if (!_fileSystem.WriteFile(_image, _editedFile.Entry, _editorBuffer.Bytes, out string message))
        {
            StatusText = message;
            return false;
        }

        RefreshFileList();
        _provider?.MarkDirty();
        CloseFileEditor();
        if (AutoSaveIfNeeded())
        {
            return true;
        }

        StatusText = message;
        return true;
    }

    public void CancelFileEditor()
    {
        if (_editedFile is not null)
        {
            StatusText = $"Canceled editing {_editedFile.FileName}.";
        }

        CloseFileEditor();
    }

    public void NotifyEditorBufferChanged()
    {
        NotifyEditorDirtyChanged();
    }

    public void UpdateEditorCaretStatus(
        int offset,
        byte value,
        int pendingHighNibble,
        bool isAsciiEditing,
        int selectionStart,
        int selectionEnd,
        int selectionLength)
    {
        string mode = isAsciiEditing ? "ASCII" : "HEX";
        string caretText = pendingHighNibble >= 0
            ? $"{mode}  Offset {offset:X6}  Editing {pendingHighNibble:X}_"
            : $"{mode}  Offset {offset:X6}  Byte {value:X2}";
        EditorCaretText = selectionLength > 0
            ? $"{caretText}  Sel {selectionStart:X6}-{selectionEnd:X6} ({selectionLength:N0})"
            : caretText;
    }

    public void AddNotImplemented()
    {
        StatusText = "Adding files to FAT12 images is not available.";
    }

    public void RenameNotImplemented()
    {
        StatusText = "Renaming files in FAT12 images is not implemented yet.";
    }

    public void BeginRename(DiskImageFileViewModel? file)
    {
        if (file is null)
        {
            StatusText = "Select a file to rename.";
            return;
        }

        foreach (DiskImageFileViewModel row in Files)
        {
            if (!ReferenceEquals(row, file) && row.IsEditing)
            {
                row.CancelRename();
            }
        }

        SelectedFile = file;
        file.BeginRename();
    }

    public void CancelRename(DiskImageFileViewModel? file)
    {
        file?.CancelRename();
    }

    public bool CommitRename(DiskImageFileViewModel? file)
    {
        if (file is null || !file.IsEditing)
        {
            return false;
        }

        string newFileName = file.EditFileName.Trim();
        string normalizedFileName = ShortFilenameHelper.ToShortName(newFileName);
        string validationMessage = string.Empty;
        if (_fileSystem is null || !_fileSystem.IsValidFileName(normalizedFileName, out validationMessage))
        {
            StatusText = validationMessage;
            file.EditFileName = file.FileName;
            return false;
        }

        if (string.Equals(file.FileName, normalizedFileName, StringComparison.OrdinalIgnoreCase))
        {
            file.CancelRename();
            return true;
        }

        if (Files.Any(row =>
            !ReferenceEquals(row, file) &&
            string.Equals(row.FileName, normalizedFileName, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText = $"{normalizedFileName} already exists.";
            file.EditFileName = file.FileName;
            return false;
        }

        string renameMessage = string.Empty;
        if (_image is null || _fileSystem is null || !_fileSystem.RenameFile(_image, file.Entry, normalizedFileName, out renameMessage))
        {
            StatusText = renameMessage;
            file.EditFileName = file.FileName;
            return false;
        }

        DiskImageFileEntry renamedEntry = _fileSystem.Files.First(entry =>
            string.Equals(entry.FileName, normalizedFileName, StringComparison.OrdinalIgnoreCase));
        file.ApplyRenamedEntry(renamedEntry);
        UpdateFreeSpaceText();
        _provider?.MarkDirty();
        if (AutoSaveIfNeeded())
        {
            return true;
        }

        StatusText = renameMessage;
        return true;
    }

    public void DeleteNotImplemented()
    {
        StatusText = "Deleting files from FAT12 images is not implemented yet.";
    }

    public bool DeleteFiles(IEnumerable<DiskImageFileViewModel> files)
    {
        if (_image is null || _fileSystem is null)
        {
            StatusText = "No disk image loaded.";
            return false;
        }

        DiskImageFileViewModel[] selectedFiles = files.ToArray();
        if (selectedFiles.Length == 0)
        {
            StatusText = "Select file(s) to delete.";
            return false;
        }

        int deletedCount = 0;
        foreach (DiskImageFileViewModel file in selectedFiles)
        {
            if (!_fileSystem.DeleteFile(_image, file.Entry, out string message))
            {
                RefreshFileList();
                StatusText = deletedCount == 0 ? message : $"{message} Deleted {deletedCount} file(s) before stopping.";
                return deletedCount > 0;
            }

            deletedCount++;
        }

        RefreshFileList();
        _provider?.MarkDirty();
        if (AutoSaveIfNeeded())
        {
            return true;
        }

        StatusText = $"Deleted {deletedCount} file(s).";
        return true;
    }

    public void PropertiesNotImplemented()
    {
        StatusText = "Changing FAT12 file properties is not implemented yet.";
    }

    private void RefreshFileList()
    {
        Files.Clear();
        if (_fileSystem is not null)
        {
            foreach (DiskImageFileEntry file in _fileSystem.Files)
            {
                Files.Add(new DiskImageFileViewModel(file));
            }
        }

        UpdateFreeSpaceText();
    }

    private void CloseFileEditor()
    {
        _editedFile = null;
        _editorBuffer = null;
        EditorTitle = string.Empty;
        EditorCaretText = string.Empty;
        _textEditorContent = string.Empty;
        _isTextEditorDirty = false;
        _editorMode = DiskFileEditorMode.Binary;
        NotifyEditorModeChanged();
    }

    private void NotifyEditorModeChanged()
    {
        OnPropertyChanged(nameof(EditorBuffer));
        OnPropertyChanged(nameof(TextEditorContent));
        OnPropertyChanged(nameof(IsEditingFile));
        OnPropertyChanged(nameof(IsFileListVisible));
        OnPropertyChanged(nameof(IsBinaryEditorMode));
        OnPropertyChanged(nameof(IsTextEditorMode));
        NotifyEditorDirtyChanged();
    }

    private void NotifyEditorDirtyChanged()
    {
        OnPropertyChanged(nameof(IsEditorDirty));
        OnPropertyChanged(nameof(EditorDirtyText));
    }

    private bool TryCommitTextEditorContent()
    {
        if (_editorBuffer is null)
        {
            return false;
        }

        if (TextEditorContent.Any(character => character > byte.MaxValue))
        {
            StatusText = "Text contains character(s) that cannot be stored as single-byte file data.";
            return false;
        }

        byte[] textContent = Encoding.Latin1.GetBytes(TextEditorContent);
        if (textContent.Length > _editorBuffer.Length)
        {
            StatusText = $"Text mode cannot grow the FAT12 file ({_editorBuffer.Length:N0} byte buffer).";
            return false;
        }

        byte[] content = new byte[_editorBuffer.Length];
        textContent.CopyTo(content, 0);

        if (_editorBuffer.WriteBytes(0, content))
        {
            OnPropertyChanged(nameof(EditorBuffer));
        }

        _isTextEditorDirty = false;
        NotifyEditorDirtyChanged();
        return true;
    }

    private bool AutoSaveIfNeeded()
    {
        if (IsAutoSaveEnabled && _hasImageFilePath && !string.IsNullOrWhiteSpace(FileName))
        {
            SaveImage(FileName);
            return true;
        }

        return false;
    }

    private static string CreateTemporaryExportFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "YATE", "Fat12DiskDragOut");
        Directory.CreateDirectory(root);
        CleanupOldTemporaryExports(root);

        string exportFolder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportFolder);
        return exportFolder;
    }

    private static void CleanupOldTemporaryExports(string root)
    {
        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Directory.GetCreationTimeUtc(directory) < DateTime.UtcNow.AddDays(-1))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch
            {
            }
        }
    }

    private void UpdateFreeSpaceText()
    {
        if (_fileSystem is null)
        {
            FreeSpaceText = string.Empty;
            return;
        }

        DiskImageFreeSpace freeSpace = _fileSystem.FreeSpace;
        FreeSpaceText = $"Free: {freeSpace.Blocks} cluster(s), {freeSpace.Bytes:N0} bytes";
    }
}
