using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using YATE.Core.Emulation.Files;

namespace YATE.AvaloniaHost.Dialogs;

public partial class CpmDiskImageFormatDialog : Window, INotifyPropertyChanged
{
    private CpmDiskImageProfile _selectedProfile;
    private string _logicalSectorSizeText = string.Empty;
    private string _totalSectorCountText = string.Empty;
    private string _reservedSectorCountText = string.Empty;
    private string _directoryEntryCountText = string.Empty;
    private string _blockSizeText = string.Empty;
    private string _validationText = string.Empty;
    private string _imageSizeText = string.Empty;
    private readonly byte[]? _imageForAutoDetect;

    public CpmDiskImageFormatDialog()
        : this("New CP/M Disk Image", "Create", null, null)
    {
    }

    public CpmDiskImageFormatDialog(string dialogTitle, string acceptButtonText, PortableCpmDiskFormat? initialFormat, byte[]? imageForAutoDetect)
    {
        Profiles =
        [
            new("720K disk image (80 tracks, 2 sides, 9 sectors/track)", PortableCpmDiskFormat.Cpm720K, false),
            new("360K disk image (40 tracks, 2 sides, 9 sectors/track)", PortableCpmDiskFormat.Cpm360K, false),
            new("Custom", initialFormat ?? PortableCpmDiskFormat.Cpm720K, true)
        ];
        DialogTitle = dialogTitle;
        AcceptButtonText = acceptButtonText;
        _imageForAutoDetect = imageForAutoDetect;
        _selectedProfile = FindProfile(initialFormat) ?? Profiles[0];
        ApplyFormat(_selectedProfile.Format);
        InitializeComponent();
        DataContext = this;
    }

    public new event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<CpmDiskImageProfile> Profiles { get; }
    public PortableCpmDiskFormat? SelectedFormat { get; private set; }
    public string DialogTitle { get; }
    public string AcceptButtonText { get; }
    public bool IsAutoDetectAvailable => _imageForAutoDetect is { Length: > 0 };

    public CpmDiskImageProfile SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (_selectedProfile == value)
            {
                return;
            }

            _selectedProfile = value;
            ApplyFormat(value.Format);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustom));
        }
    }

    public bool IsCustom => SelectedProfile.IsCustom;

    public string LogicalSectorSizeText
    {
        get => _logicalSectorSizeText;
        set
        {
            if (SetProperty(ref _logicalSectorSizeText, value))
            {
                UpdateImageSizeText();
            }
        }
    }

    public string TotalSectorCountText
    {
        get => _totalSectorCountText;
        set
        {
            if (SetProperty(ref _totalSectorCountText, value))
            {
                UpdateImageSizeText();
            }
        }
    }

    public string ReservedSectorCountText
    {
        get => _reservedSectorCountText;
        set => SetProperty(ref _reservedSectorCountText, value);
    }

    public string DirectoryEntryCountText
    {
        get => _directoryEntryCountText;
        set => SetProperty(ref _directoryEntryCountText, value);
    }

    public string BlockSizeText
    {
        get => _blockSizeText;
        set => SetProperty(ref _blockSizeText, value);
    }

    public string ValidationText
    {
        get => _validationText;
        private set => SetProperty(ref _validationText, value);
    }

    public string ImageSizeText
    {
        get => _imageSizeText;
        private set => SetProperty(ref _imageSizeText, value);
    }

    private void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (!TryCreateFormat(out PortableCpmDiskFormat format, out string message))
        {
            ValidationText = message;
            return;
        }

        SelectedFormat = format;
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private void OnAutoDetectClick(object? sender, RoutedEventArgs e)
    {
        if (_imageForAutoDetect is null || !PortableCpmDiskFormat.TryAutoDetect(_imageForAutoDetect, out CpmDiskFormatDetectionResult result))
        {
            ValidationText = "Auto detect did not find a plausible CP/M directory layout.";
            return;
        }

        PortableCpmDiskFormat format = result.Format;
        CpmDiskImageProfile profile = FindProfile(format) ?? Profiles[^1];
        if (profile.IsCustom)
        {
            Profiles[^1] = profile with { Format = format };
            profile = Profiles[^1];
        }

        _selectedProfile = profile;
        ApplyFormat(format);
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(IsCustom));
        ValidationText = $"Detected image format from {result.ActiveDirectoryEntryCount} directory entrie(s).";
    }

    private void ApplyFormat(PortableCpmDiskFormat format)
    {
        LogicalSectorSizeText = format.LogicalSectorSize.ToString();
        TotalSectorCountText = format.TotalSectorCount.ToString();
        ReservedSectorCountText = format.ReservedSectorCount.ToString();
        DirectoryEntryCountText = format.DirectoryEntryCount.ToString();
        BlockSizeText = format.BlockSize.ToString();
        ValidationText = string.Empty;
        UpdateImageSizeText();
    }

    private CpmDiskImageProfile? FindProfile(PortableCpmDiskFormat? format)
    {
        if (format is null)
        {
            return null;
        }

        foreach (CpmDiskImageProfile profile in Profiles)
        {
            if (profile.Format.LogicalSectorSize == format.LogicalSectorSize &&
                profile.Format.TotalSectorCount == format.TotalSectorCount &&
                profile.Format.ReservedSectorCount == format.ReservedSectorCount &&
                profile.Format.DirectoryEntryCount == format.DirectoryEntryCount &&
                profile.Format.BlockSize == format.BlockSize)
            {
                return profile;
            }
        }

        Profiles[^1] = Profiles[^1] with { Format = format };
        return Profiles[^1];
    }

    private bool TryCreateFormat(out PortableCpmDiskFormat format, out string message)
    {
        format = PortableCpmDiskFormat.Cpm720K;
        if (!TryReadPositiveInteger(LogicalSectorSizeText, "Logical sector size", out int logicalSectorSize, out message) ||
            !TryReadPositiveInteger(TotalSectorCountText, "Total sectors", out int totalSectorCount, out message) ||
            !TryReadNonNegativeInteger(ReservedSectorCountText, "Reserved sectors", out int reservedSectorCount, out message) ||
            !TryReadPositiveInteger(DirectoryEntryCountText, "Directory entries", out int directoryEntryCount, out message) ||
            !TryReadPositiveInteger(BlockSizeText, "Block size", out int blockSize, out message))
        {
            return false;
        }

        format = new PortableCpmDiskFormat
        {
            LogicalSectorSize = logicalSectorSize,
            TotalSectorCount = totalSectorCount,
            ReservedSectorCount = reservedSectorCount,
            DirectoryEntryCount = directoryEntryCount,
            BlockSize = blockSize
        };

        if (format.DirectoryOffset + format.DirectorySize >= format.DiskSize)
        {
            message = "Directory area does not fit into the image.";
            return false;
        }

        if (format.DirectorySize % format.BlockSize != 0)
        {
            message = "Directory size must be an exact multiple of block size.";
            return false;
        }

        if ((format.DiskSize - format.DirectoryOffset) % format.BlockSize != 0)
        {
            message = "Data area must be an exact multiple of block size.";
            return false;
        }

        message = string.Empty;
        return true;
    }

    private void UpdateImageSizeText()
    {
        if (int.TryParse(LogicalSectorSizeText, out int logicalSectorSize) &&
            int.TryParse(TotalSectorCountText, out int totalSectorCount) &&
            logicalSectorSize > 0 &&
            totalSectorCount > 0)
        {
            int bytes = logicalSectorSize * totalSectorCount;
            ImageSizeText = $"Image size: {bytes:N0} bytes";
            return;
        }

        ImageSizeText = string.Empty;
    }

    private static bool TryReadPositiveInteger(string text, string fieldName, out int value, out string message)
    {
        if (int.TryParse(text, out value) && value > 0)
        {
            message = string.Empty;
            return true;
        }

        message = $"{fieldName} must be a positive integer.";
        return false;
    }

    private static bool TryReadNonNegativeInteger(string text, string fieldName, out int value, out string message)
    {
        if (int.TryParse(text, out value) && value >= 0)
        {
            message = string.Empty;
            return true;
        }

        message = $"{fieldName} must be zero or a positive integer.";
        return false;
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed record CpmDiskImageProfile(string Name, PortableCpmDiskFormat Format, bool IsCustom)
{
    public override string ToString()
    {
        return Name;
    }
}
