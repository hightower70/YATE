using Avalonia.Controls;
using Avalonia.Interactivity;

namespace YATE.AvaloniaHost.Dialogs;

public partial class FileImportConflictDialog : Window
{
    public FileImportConflictDialog()
    {
        Message = string.Empty;
        InitializeComponent();
        DataContext = this;
    }

    public FileImportConflictDialog(string fileName)
    {
        Message = $"{fileName} already exists in user area 0. Replace it?";
        InitializeComponent();
        DataContext = this;
    }

    public string Message { get; }

    private void OnReplaceClick(object? sender, RoutedEventArgs e)
    {
        Close(FileImportConflictResult.Replace);
    }

    private void OnSkipClick(object? sender, RoutedEventArgs e)
    {
        Close(FileImportConflictResult.Skip);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(FileImportConflictResult.Cancel);
    }
}

public enum FileImportConflictResult
{
    Cancel,
    Skip,
    Replace
}
