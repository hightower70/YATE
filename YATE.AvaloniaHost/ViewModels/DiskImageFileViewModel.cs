using YATE.Core.Emulation.Files;

namespace YATE.AvaloniaHost.ViewModels;

public sealed class DiskImageFileViewModel : ViewModelBase
{
    private string _fileName;
    private string _editFileName;
    private int _userArea;
    private string _attributes;
    private bool _isEditing;

    public DiskImageFileViewModel(DiskImageFileEntry entry)
    {
        Entry = entry;
        _fileName = entry.FileName;
        _editFileName = entry.FileName;
        _userArea = entry.UserArea;
        Size = entry.Size;
        _attributes = entry.Attributes;
    }

    public DiskImageFileEntry Entry { get; private set; }

    public string FileName
    {
        get => _fileName;
        private set => SetProperty(ref _fileName, value);
    }

    public string EditFileName
    {
        get => _editFileName;
        set => SetProperty(ref _editFileName, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        private set => SetProperty(ref _isEditing, value);
    }

    public int UserArea
    {
        get => _userArea;
        private set => SetProperty(ref _userArea, value);
    }

    public int Size { get; }

    public string Attributes
    {
        get => _attributes;
        private set => SetProperty(ref _attributes, value);
    }

    public void BeginRename()
    {
        EditFileName = FileName;
        IsEditing = true;
    }

    public void CancelRename()
    {
        EditFileName = FileName;
        IsEditing = false;
    }

    public void ApplyRenamedEntry(DiskImageFileEntry entry)
    {
        Entry = entry;
        FileName = entry.FileName;
        EditFileName = entry.FileName;
        UserArea = entry.UserArea;
        Attributes = entry.Attributes;
        IsEditing = false;
    }

    public void ApplyEntry(DiskImageFileEntry entry)
    {
        Entry = entry;
        FileName = entry.FileName;
        EditFileName = entry.FileName;
        UserArea = entry.UserArea;
        Attributes = entry.Attributes;
        IsEditing = false;
    }

    public void EndRename()
    {
        IsEditing = false;
    }
}
