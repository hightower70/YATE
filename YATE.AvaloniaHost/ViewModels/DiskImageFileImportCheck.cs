namespace YATE.AvaloniaHost.ViewModels;

public sealed record DiskImageFileImportCheck(
    string HostFileName,
    string ImageFileName,
    DiskImageFileViewModel? ExistingFile,
    string Message,
    bool CanImport);
