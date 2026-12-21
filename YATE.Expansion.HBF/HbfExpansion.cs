using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.HBF;

public sealed class HbfExpansion : IPortableTvcExpansion, IPortableTvcConfigurableExpansion, IPortableTvcState
{
    public const string ExpansionId = "HBF";
    public const string SlotIndexSettingName = "SlotIndex";

    internal static readonly string[] DiskImagePatterns = ["*.img", "*.dsk", "*.bin", "*.IMG", "*.DSK", "*.BIN"];

    private readonly int _slotIndex;
    private readonly HbfCard _card;

    public HbfExpansion(int slotIndex, HbfCardSettings settings, IExpansionHostServices hostServices)
    {
        _slotIndex = slotIndex;
        _card = new HbfCard(settings, hostServices);
    }

    public string Id => ExpansionId;
    public string DisplayName => "Floppy Interface Card";

    public void Install(PortableTvcCore core)
    {
        _card.AttachCore(core);
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        _card.Dispose();
    }

    public event EventHandler? ConfigurationChanged;

    public IReadOnlyList<PortableTvcExpansionMenuItem> GetMenuItems() =>
        [.. _card.Drives.Select((drive, index) => new PortableTvcExpansionMenuItem
        {
            Text = $"Drive {index + 1}: {Describe(index)}",
            Items = GetDriveItems(index)
        })];

    public IReadOnlyDictionary<string, string> GetPersistentSettings()
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _card.Drives.Length; i++)
        {
            HbfDriveSettings drive = _card.Drives[i];
            settings[$"Drive{i + 1}.EmulationMode"] = drive.EmulationMode.ToString();
            settings[$"Drive{i + 1}.DiskImageFile"] = drive.DiskImageFile;
            settings[$"Drive{i + 1}.WriteProtected"] = drive.WriteProtected.ToString();
        }

        return settings;
    }

    private string Describe(int index)
    {
        HbfDriveSettings drive = _card.Drives[index];
        string name = (HbfDriveMode)drive.EmulationMode switch
        {
            HbfDriveMode.NoDrive => "empty",
            HbfDriveMode.DiskImageFile or HbfDriveMode.UpmVirtualFolder or HbfDriveMode.VtDosVirtualFolder
                when drive.DiskImageFile.Length > 0 => Path.GetFileName(Path.TrimEndingDirectorySeparator(drive.DiskImageFile)),
            _ => HbfDriveSettings.DiskEmulationModes[drive.EmulationMode]
        };

        return drive.EmulationMode != (int)HbfDriveMode.NoDrive && _card.GetDisk(index) is not { IsAvailable: true } ? $"{name} (cannot be read)" : name;
    }

    private IReadOnlyList<PortableTvcExpansionMenuItem> GetDriveItems(int index)
    {
        RecordedFloppyDisk? disk = _card.GetDisk(index);
        bool isWritable = disk is { IsAvailable: true, IsWritable: true };
        bool isProtected = disk is { IsAvailable: true } && (disk.IsProtected || !isWritable);

        return
        [
            new PortableTvcExpansionMenuItem
            {
                Text = "Insert Disk Image...", FilePatterns = DiskImagePatterns,
                InvokeWithPath = path => ChangeDisk(index, HbfDriveMode.DiskImageFile, path)
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Insert Folder as VT-DOS Disk...",
                InvokeWithPath = path => ChangeDisk(index, HbfDriveMode.VtDosVirtualFolder, path)
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Insert Folder as UPM Disk...",
                InvokeWithPath = path => ChangeDisk(index, HbfDriveMode.UpmVirtualFolder, path)
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Write-Protected",
                IsChecked = isProtected,
                IsEnabled = isWritable,
                Invoke = () =>
                {
                    _card.SetWriteProtected(index, !isProtected);
                    ConfigurationChanged?.Invoke(this, EventArgs.Empty);
                }
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Eject",
                IsEnabled = _card.Drives[index].EmulationMode != (int)HbfDriveMode.NoDrive,
                Invoke = () => ChangeDisk(index, HbfDriveMode.NoDrive, string.Empty)
            }
        ];
    }

    private void ChangeDisk(int index, HbfDriveMode mode, string path)
    {
        _card.ChangeDisk(index, mode, path);
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        _card.SyncState(archive);
    }
}
