namespace YATE.Core.Emulation.Files;

public sealed class VirtualFolderFloppyDiskImageProvider : IFloppyDiskImageProvider
{
    private readonly string _folderPath;
    private readonly VirtualDiskImageFormat _format;
    private readonly object _syncRoot = new();
    private readonly Timer _rebuildTimer;
    private FileSystemWatcher _watcher;
    private byte[] _image;
    private FloppyDiskGeometry _geometry;

    public VirtualFolderFloppyDiskImageProvider(string folderPath, VirtualDiskImageFormat format)
    {
        _folderPath = folderPath;
        _format = format;
        _geometry = VirtualFolderDiskImageBuilder.GetDefaultGeometry(format);
        _image = VirtualFolderDiskImageBuilder.Build(folderPath, format);
        _rebuildTimer = new Timer(_ => Rebuild(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        StartWatcher();
    }

    public int SectorSize => _geometry.SectorLength;
    public int TotalSectorCount => _geometry.NumberOfTracks * _geometry.NumberOfSides * _geometry.SectorPerTrack;
    public FloppyDiskGeometry Geometry => _geometry;
    public bool IsDiskPresent => _image.Length > 0;
    public bool IsReadOnly => true;
    public bool IsDirty => false;

    public void ReadSector(int linearSectorIndex, byte[] buffer)
    {
        lock (_syncRoot)
        {
            int offset = linearSectorIndex * _geometry.SectorLength;
            if (offset < 0 || offset >= _image.Length)
            {
                Array.Clear(buffer, 0, buffer.Length);
                return;
            }

            int length = Math.Min(buffer.Length, _image.Length - offset);
            Array.Copy(_image, offset, buffer, 0, length);
            if (length < buffer.Length)
            {
                Array.Clear(buffer, length, buffer.Length - length);
            }
        }
    }

    public void WriteSector(int linearSectorIndex, byte[] buffer)
    {
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
        _rebuildTimer.Dispose();
    }

    private void StartWatcher()
    {
        if (string.IsNullOrWhiteSpace(_folderPath) || !Directory.Exists(_folderPath))
        {
            return;
        }

        _watcher = new FileSystemWatcher(_folderPath)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
        };
        _watcher.Created += OnFolderChanged;
        _watcher.Changed += OnFolderChanged;
        _watcher.Deleted += OnFolderChanged;
        _watcher.Renamed += OnFolderRenamed;
        _watcher.EnableRaisingEvents = true;
    }

    private void OnFolderChanged(object sender, FileSystemEventArgs e)
    {
        ScheduleRebuild();
    }

    private void OnFolderRenamed(object sender, RenamedEventArgs e)
    {
        ScheduleRebuild();
    }

    private void ScheduleRebuild()
    {
        _rebuildTimer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
    }

    private void Rebuild()
    {
        byte[] image = VirtualFolderDiskImageBuilder.Build(_folderPath, _format);
        FloppyDiskGeometry geometry = VirtualFolderDiskImageBuilder.GetDefaultGeometry(_format);
        lock (_syncRoot)
        {
            _image = image;
            _geometry = geometry;
        }
    }
}
