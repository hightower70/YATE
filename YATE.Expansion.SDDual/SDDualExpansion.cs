using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SDDual;

/// <summary>
/// The SD Dual cartridge: 64 KB of flash memory in pages of 8 KB, 8 KB of RAM, and two sockets for memory cards on an SPI
/// bus. The registers are in the last KB. How it works was taken from FreeTVC (GPL-3).
/// </summary>
public sealed class SDDualExpansion : IPortableTvcExpansion, IPortableTvcPeriodicExpansion, IPortableTvcPagedMemory,
    IPortableTvcConfigurableExpansion, IPortableTvcState
{
    public const string ExpansionId = "SDDual";
    public const int SocketCount = 2;

    internal const string RomResourceName = "YATE.Expansion.SDDual.Resources.vtdos_cr.bin";

    internal static readonly string[] NewImagePatterns = ["*.img"];
    internal static readonly string[] ImagePatterns = ["*.img", "*.ima", "*.dsk", "*.bin", "*.IMG", "*.IMA", "*.DSK", "*.BIN"];
    internal static readonly string[] SocketNames = ["microSD card", "SD card"];

    private const int FlashSize = 64 * 1024;
    private const int PageSize = 8 * 1024;
    private const int RamStart = 0x2000;
    private const int RegisterStart = 0x3c00;
    private const ulong PollPeriod = 780_000; // a quarter of a second

    // The status register
    private const byte StatusProtected = 0x80;
    private const byte StatusNoCard = 0x40;
    private const byte StatusChanged = 0x20;

    // The control register
    private const byte SelectFirst = 0x80;
    private const byte SelectSecond = 0x40;
    private const byte ClearChanged = 0x20;

    private const byte FastMode = 0x80;

    private readonly IExpansionFileSystem _files;
    private readonly byte[] _flash = new byte[FlashSize];
    private readonly byte[] _ram = new byte[PageSize];
    private readonly SdCard[] _cards = [new(), new()];
    private readonly SdSocketSettings[] _sockets;
    private readonly RecordedSdMedia?[] _media = new RecordedSdMedia?[SocketCount];
    private PortableTvcCore? _core;
    private string _fileProblem = string.Empty; // of the last image written
    private byte _page;
    private byte _control;
    private bool _isFast;
    private bool _isChanged = true;
    private byte _received = 0xff;
    private ulong _nextPoll;

    /// <param name="sockets">The microSD socket and the SD socket.</param>
    public SDDualExpansion(string romFileName, IReadOnlyList<SdSocketSettings> sockets, IExpansionFileSystem files)
    {
        _files = files;
        _sockets = [.. sockets];
        Array.Fill(_flash, (byte)0xff);
        LoadRom(romFileName);
        for (int i = 0; i < SocketCount; i++)
        {
            Insert(i);
        }
    }

    public string Id => ExpansionId;
    public string DisplayName => "SD Dual";

    public event EventHandler? ConfigurationChanged;

    public void Install(PortableTvcCore core)
    {
        _core = core;
        _nextPoll = core.TotalTStates + PollPeriod;
        foreach (RecordedSdMedia? media in _media)
        {
            Connect(media);
        }

        core.Memory.SetCartridgeMemoryHandler(Read, Write, Peek, this);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Memory.SetCartridgeMemoryHandler(null);
        _core = null;
        foreach (RecordedSdMedia? media in _media)
        {
            media?.Dispose();
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        if (cpuTStates < _nextPoll)
        {
            return;
        }

        _nextPoll = cpuTStates + PollPeriod;
        for (int i = 0; i < SocketCount; i++)
        {
            if (_media[i]?.Poll() == true)
            {
                PowerCard(i);
            }
        }
    }

    // --- The memory window ---

    private byte Read(ushort address)
    {
        if (address < RegisterStart)
        {
            return Peek(address);
        }

        if (_isFast) // any register gives the byte that came in and fetches the next one
        {
            byte received = _received;
            Transfer(0xff);

            return received;
        }

        return (address & 3) switch
        {
            0 => _received,
            1 => GetStatus(),
            _ => 0x00
        };
    }

    private byte Peek(ushort address) =>
        address < RamStart ? _flash[PageIndex * PageSize + address] :
        address < RegisterStart ? _ram[address - RamStart] :
        (address & 3) switch
        {
            0 => _received,
            1 when !_isFast => GetStatus(),
            _ => _isFast ? _received : (byte)0x00
        };

    private void Write(ushort address, byte data)
    {
        if (address < RamStart)
        {
            return; // the flash memory is protected by a jumper
        }

        if (address < RegisterStart)
        {
            _ram[address - RamStart] = data;
            return;
        }

        switch (address & 3)
        {
            case 0:
                Transfer(data);
                break;

            case 1:
                for (int i = 0; i < SocketCount; i++)
                {
                    if ((data & ~_control & GetSelectBit(i)) != 0)
                    {
                        _cards[i].Select();
                    }
                }

                _control = data;
                _isChanged &= (data & ClearChanged) == 0;
                break;

            case 2:
                _page = data;
                break;

            case 3:
                _isFast = (data & FastMode) != 0;
                break;
        }
    }

    private static byte GetSelectBit(int socket) => socket == 0 ? SelectFirst : SelectSecond;

    // Only the SD socket has a switch for the write protection.
    private byte GetStatus() => (byte)(
        (_media[1] is not { IsReadOnly: false } ? StatusProtected : 0) |
        (_media[0] is null && _media[1] is null ? StatusNoCard : 0) |
        (_isChanged ? StatusChanged : 0));

    private void Transfer(byte data)
    {
        _received = 0xff;
        for (int i = 0; i < SocketCount; i++)
        {
            if ((_control & GetSelectBit(i)) != 0 && _media[i] is { } media)
            {
                _received &= _cards[i].Transfer(data, media);
            }
        }
    }

    // --- For the debugger ---

    public int PageCount => FlashSize / PageSize;
    public int PageIndex => _page >> 5;
    public string GetPageName(int page) => $"Flash {page}";
    public byte PeekPage(int page, ushort pageAddress) =>
        pageAddress < RamStart ? _flash[page * PageSize + pageAddress] : Peek(pageAddress);

    // --- States ---

    /// <summary>What is on the memory cards is not part of the state.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.ExpectRom(_flash, DisplayName);
        archive.Sync(_ram);
        archive.Sync(ref _page);
        archive.Sync(ref _control);
        archive.Sync(ref _isFast);
        archive.Sync(ref _isChanged);
        archive.Sync(ref _received);
        archive.Sync(ref _nextPoll);
        for (int i = 0; i < SocketCount; i++)
        {
            _cards[i].SyncState(archive);
            long size = _media[i]?.Size ?? 0;
            if (archive.Sync(size) != size)
            {
                PowerCard(i); // the program must notice that this is another card
            }
        }
    }

    // --- Exchanging the memory cards ---

    public IReadOnlyList<PortableTvcExpansionMenuItem> GetMenuItems()
    {
        List<PortableTvcExpansionMenuItem> items = [.. _sockets.Select((_, index) => new PortableTvcExpansionMenuItem
        {
            Text = $"{SocketNames[index]}: {Describe(index)}",
            Items = GetSocketItems(index)
        })];
        if (_fileProblem.Length > 0)
        {
            items.Add(new PortableTvcExpansionMenuItem { Text = _fileProblem, IsEnabled = false });
        }

        return items;
    }

    public IReadOnlyDictionary<string, string> GetPersistentSettings()
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < SocketCount; i++)
        {
            SDDualSetupViewModel.SaveSocket(settings, i, _sockets[i]);
        }

        return settings;
    }

    private string Describe(int index)
    {
        SdSocketSettings socket = _sockets[index];
        if (socket.Mode == SdCardMode.Empty || socket.Path.Length == 0)
        {
            return "empty";
        }

        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(socket.Path));
        string problem = _media[index] is { } media ? media.Problem : "cannot be read";

        return problem.Length > 0 ? $"{name} ({problem})" : name;
    }

    private IReadOnlyList<PortableTvcExpansionMenuItem> GetSocketItems(int index)
    {
        RecordedSdMedia? media = _media[index];

        return
        [
            new PortableTvcExpansionMenuItem
            {
                Text = "Insert Card Image...", FilePatterns = ImagePatterns,
                InvokeWithPath = path => ChangeCard(index, new SdSocketSettings(SdCardMode.ImageFile, path, false))
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Insert Folder as Card...",
                InvokeWithPath = path => ChangeCard(index, new SdSocketSettings(SdCardMode.Folder, path, false))
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "New Empty Card Image...", FilePatterns = NewImagePatterns, SavesFile = true,
                InvokeWithPath = path => WriteImage(path, SdCardImage.CreateEmpty, () => ChangeCard(index, new SdSocketSettings(SdCardMode.ImageFile, path, false)))
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Save Card as Image...", FilePatterns = NewImagePatterns, SavesFile = true,
                IsEnabled = media is not null,
                InvokeWithPath = path => WriteImage(path, target => media?.SaveImage(target), () => { })
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Write-Protected",
                IsChecked = media is { IsReadOnly: true },
                IsEnabled = media is { IsWritable: true },
                Invoke = () => SetProtected(index, media is { IsProtected: false })
            },
            new PortableTvcExpansionMenuItem
            {
                Text = "Eject",
                IsEnabled = _sockets[index].Mode != SdCardMode.Empty,
                Invoke = () => ChangeCard(index, SdSocketSettings.Empty)
            }
        ];
    }

    private void WriteImage(string path, Action<Stream> write, Action then)
    {
        try
        {
            using (Stream stream = _files.OpenFile(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                write(stream);
            }

            _fileProblem = string.Empty;
            then();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _fileProblem = $"{Path.GetFileName(path)} could not be written: {e.Message}";
            ConfigurationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ChangeCard(int index, SdSocketSettings socket)
    {
        _sockets[index] = socket;
        _media[index]?.Dispose();
        Insert(index);
        _core?.HostInput.ForgetPast();
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetProtected(int index, bool isProtected)
    {
        _sockets[index] = _sockets[index] with { IsProtected = isProtected };
        if (_media[index] is { } media)
        {
            media.IsProtected = isProtected;
        }

        _core?.HostInput.ForgetPast();
        ConfigurationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Insert(int index)
    {
        SdSocketSettings socket = _sockets[index];
        ISdCardMedia? media = socket.Mode switch
        {
            SdCardMode.ImageFile => SdImageFile.Open(socket.Path, _files),
            SdCardMode.Folder when _files.DirectoryExists(socket.Path) => new SdFolder(_files.ResolveConfiguredPath(socket.Path)),
            _ => null
        };
        _media[index] = media is null ? null : new RecordedSdMedia(media, socket.IsProtected);
        Connect(_media[index]);
        PowerCard(index);
    }

    private void Connect(RecordedSdMedia? media)
    {
        if (media is not null)
        {
            media.HostInput = _core?.HostInput;
        }
    }

    private void PowerCard(int index)
    {
        _cards[index].PowerOn();
        _isChanged = true;
    }

    // The ROM file chosen in Setup, or the author's firmware of 2022.11.09 that YATE carries
    private void LoadRom(string fileName)
    {
        if (!string.IsNullOrWhiteSpace(fileName) && _files.FileExists(fileName))
        {
            try
            {
                byte[] rom = _files.ReadAllBytes(fileName);
                rom.AsSpan(0, Math.Min(rom.Length, FlashSize)).CopyTo(_flash);

                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        using Stream stream = typeof(SDDualExpansion).Assembly.GetManifestResourceStream(RomResourceName)
            ?? throw new InvalidOperationException($"The resource {RomResourceName} is missing.");
        stream.ReadAtLeast(_flash, (int)Math.Min(stream.Length, FlashSize));
    }
}
