using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using YATE.AvaloniaHost.ViewModels;

namespace YATE.AvaloniaHost.Dialogs;

public partial class CpmFilePropertiesDialog : Window, INotifyPropertyChanged
{
    private int _userArea;
    private bool _isReadOnly;
    private bool _isHidden;
    private bool _isArchive;
    private string _validationText = string.Empty;

    public CpmFilePropertiesDialog()
    {
        InitializeComponent();
        DataContext = this;
    }

    public CpmFilePropertiesDialog(DiskImageFileViewModel file)
        : this()
    {
        FileName = file.FileName;
        UserArea = file.UserArea;
        IsReadOnly = file.Entry.IsReadOnly;
        IsHidden = file.Entry.IsHidden;
        IsArchive = file.Entry.IsArchive;
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    public string FileName { get; private set; } = string.Empty;

    public int UserArea
    {
        get => _userArea;
        set => SetProperty(ref _userArea, value);
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        set => SetProperty(ref _isReadOnly, value);
    }

    public bool IsHidden
    {
        get => _isHidden;
        set => SetProperty(ref _isHidden, value);
    }

    public bool IsArchive
    {
        get => _isArchive;
        set => SetProperty(ref _isArchive, value);
    }

    public string ValidationText
    {
        get => _validationText;
        private set => SetProperty(ref _validationText, value);
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (UserArea is < 0 or > 15)
        {
            ValidationText = "User area must be between 0 and 15.";
            return;
        }

        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}
