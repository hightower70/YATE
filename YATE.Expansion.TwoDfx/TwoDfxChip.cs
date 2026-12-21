using System.Buffers.Binary;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TwoDfx;

internal enum TwoDfxEngineMode : byte
{
    Off,

    /// <summary>The transparent colour lets the picture of the TVC through.</summary>
    Normal,

    /// <summary>Nothing of the TVC's picture is seen.</summary>
    Forced
}

/// <summary>
/// The 2dfx graphics card: commands and their data come from two ports, the pictures and the lists of what to draw are in
/// its own memory. Ported from the portable 2dfx emulator of Károly Vaczkó, version 1.1.0 (MIT, see LICENSE-2dfx.txt),
/// without the built-in demos (commands C0h to DFh) and with only the logo on the firmware information page (8Eh).
/// </summary>
internal sealed class TwoDfxChip
{
    public const int RamSize = 8 * 1024 * 1024;

    private const int AddressMask = RamSize - 1;
    private const int RasterInterruptCount = 4;
    private const int MaxRasterLine = 311;
    private const int StatePageSize = 16 * 1024;
    private const int UploadHeaderLength = 5;

    private const byte SetEngineMode = 0x50;
    private const byte ShowFirmware = 0x8e;
    private const byte SystemReset = 0x8f;

    /// <summary>What the bytes of the data port belong to.</summary>
    private enum Session : byte
    {
        None,
        Sprite,
        Slot,
        Control,
        Upload,
        Unpack
    }

    private readonly byte[] _ram = new byte[RamSize];
    private readonly TwoDfxScene _next = new(); // the one that the program changes
    private readonly TwoDfxScene _shown = new();
    private readonly TwoDfxRenderer _renderer;

    private bool _isAwake;
    private bool _isTerminal; // showing the firmware information until the next reset
    private bool _isHalfRate;
    private uint _frames;
    private bool _isChanged;

    private Session _session;
    private byte _command;
    private byte _layer;
    private readonly byte[] _arguments = new byte[TwoDfxScene.MaxArguments + 1];
    private int _argumentCount;
    private int _argumentsNeeded;
    private int _uploadAddress;
    private int _uploadLeft;

    private bool _isUnpacking;
    private int _unpackSource;
    private int _unpackTarget;
    private byte _unpackFormat;

    private readonly int[] _rasterLines = new int[RasterInterruptCount];
    private byte _pendingInterrupts;

    private bool _collision;      // what the status shows
    private bool _nextCollision;  // of the frame that is on the screen now
    private bool _hasNextCollision;

    private bool _isLogoVisible;
    private int _logoX;
    private int _logoY;

    public TwoDfxChip() => _renderer = new TwoDfxRenderer(_ram);

    public TwoDfxEngineMode EngineMode { get; private set; }
    public byte TransparentColour { get; private set; }
    public bool IsInterruptRequested => _pendingInterrupts != 0;

    /// <summary>Changes with every new picture.</summary>
    public int PictureVersion { get; private set; }

    /// <summary>The row of a line of the beam with the flag <see cref="TwoDfxRaster.Covered"/>, empty where there is none.</summary>
    public ReadOnlySpan<byte> GetRow(int rasterLine) =>
        EngineMode != TwoDfxEngineMode.Off && _isAwake && (uint)(rasterLine - TwoDfxRenderer.FirstLine) < TwoDfxRenderer.Height
            ? _renderer.Raster.GetRow(rasterLine - TwoDfxRenderer.FirstLine)
            : [];

    public void PowerOn()
    {
        _isAwake = false;
        _isTerminal = false;
        EngineMode = TwoDfxEngineMode.Off;
        _frames = 0;
        ResetApplication();
    }

    private void ResetApplication()
    {
        Array.Clear(_ram);
        _next.Clear();
        _shown.Clear();
        Array.Clear(_rasterLines);
        _pendingInterrupts = 0;
        (_collision, _nextCollision, _hasNextCollision) = (false, false, false);
        TransparentColour = 0;
        _isLogoVisible = false;
        _isHalfRate = false;
        _isUnpacking = false;
        EndSession();
        Draw();
    }

    public byte ReadStatus()
    {
        int status = 0xff & ~(_pendingInterrupts << 1);
        status &= _isAwake ? ~0x40 : ~0;
        status &= _collision ? ~0x80 : ~0;

        return (byte)status;
    }

    public void WriteCommand(byte command)
    {
        if (_isTerminal)
        {
            return;
        }

        if (!_isAwake)
        {
            EndSession();
            if (command == SetEngineMode)
            {
                BeginSession(Session.Control, command, 1);
            }

            return;
        }

        if (command == SystemReset)
        {
            ResetApplication();
            return;
        }

        if (_session is Session.Upload or Session.Unpack)
        {
            return;
        }

        EndSession();
        _isChanged = true;
        switch (command)
        {
            case < 0x40:
                BeginSession(Session.Sprite, command, TwoDfxScene.SpriteLength);
                break;

            case < 0x50:
                TransparentColour = (byte)(command & 15);
                break;

            case 0x58:
                _pendingInterrupts = 0;
                break;

            case >= 0x60 and < 0x80 or >= 0xe0:
                _layer = (byte)(command >> 7);
                BeginSession(Session.Slot, (byte)(command & 0x7f), GetArgumentCount((byte)(command & 0x7f)));
                break;

            case >= 0x80 and <= 0x82:
                BeginSession(Session.Upload, command, UploadHeaderLength);
                break;

            case >= 0x83 and <= 0x85:
                BeginSession(Session.Unpack, command, 6);
                break;

            case ShowFirmware:
                _isTerminal = true;
                break;

            case 0x91:
                _isLogoVisible = false;
                break;

            default:
                BeginSession(Session.Control, command, GetControlArgumentCount(command));
                break;
        }
    }

    public void WriteData(byte value)
    {
        if (_isTerminal || _session == Session.None)
        {
            return;
        }

        _isChanged = true;
        if (_session == Session.Upload && _argumentCount == _argumentsNeeded)
        {
            _ram[_uploadAddress] = ConvertPixels(value, _command - 0x80);
            _uploadAddress = (_uploadAddress + 1) & AddressMask;
            if (--_uploadLeft == 0)
            {
                EndSession();
            }

            return;
        }

        if (_session == Session.Sprite)
        {
            _next.GetSprite(_command)[_argumentCount] = value; // counts at once
        }

        _arguments[_argumentCount++] = value;
        if (_argumentCount < _argumentsNeeded)
        {
            return;
        }

        if (_session == Session.Upload)
        {
            _uploadAddress = GetAddress(_arguments);
            _uploadLeft = GetWord(3) is var length and > 0 ? length : 0x10000;
            return;
        }

        if (_session == Session.Slot)
        {
            Span<byte> slot = _next.GetSlot(_layer, _arguments[0]);
            slot.Clear();
            slot[0] = _command;
            slot[1] = (byte)(_argumentCount - 1);
            _arguments.AsSpan(1, _argumentCount - 1).CopyTo(slot[2..]);
        }
        else if (_session == Session.Unpack && !_isUnpacking) // only one at a time
        {
            _isUnpacking = true;
            _unpackSource = GetAddress(_arguments);
            _unpackTarget = GetAddress(_arguments.AsSpan(3));
            _unpackFormat = (byte)(_command - 0x83);
        }
        else if (_session == Session.Control)
        {
            RunControlCommand();
        }

        EndSession();
    }

    private void BeginSession(Session session, byte command, int argumentsNeeded)
    {
        if (argumentsNeeded > 0)
        {
            (_session, _command, _argumentsNeeded) = (session, command, argumentsNeeded);
        }
    }

    private void EndSession() => (_session, _argumentCount, _argumentsNeeded, _uploadLeft) = (Session.None, 0, 0, 0);

    private void RunControlCommand()
    {
        byte[] p = _arguments;
        switch (_command)
        {
            case SetEngineMode:
                EngineMode = p[0] switch
                {
                    0 => TwoDfxEngineMode.Off,
                    0xff => TwoDfxEngineMode.Forced,
                    _ => TwoDfxEngineMode.Normal
                };
                _isAwake |= p[0] != 0;
                break;

            case 0x51:
                _isHalfRate = p[0] != 0;
                break;

            case >= 0x54 and <= 0x57:
                int line = p[0] << 8 | p[1];
                _rasterLines[_command - 0x54] = line <= MaxRasterLine ? line : 0;
                _pendingInterrupts &= (byte)~(1 << _command - 0x54);
                break;

            case 0x5b:
                _next.Fonts[p[0] & 63] = new TwoDfxFont(GetAddress(p.AsSpan(1)), (p[4] >> 4) + 1, (p[4] & 15) + 1);
                break;

            case 0x5c:
                _next.Bitmaps[p[0]] = new TwoDfxBitmap(GetAddress(p.AsSpan(1)), (p[4] & 6) << 7 | p[5], (p[4] & 1) << 8 | p[6]);
                break;

            case 0x5d:
                _next.Patterns[p[0] & 63] = GetAddress(p.AsSpan(1));
                break;

            case 0x5e:
                _next.TileSets[p[0] & 63] = GetAddress(p.AsSpan(1));
                break;

            case 0x5f:
                _next.TileMaps[p[0] & 31] = new TwoDfxTileMap(GetAddress(p.AsSpan(1)), p[4] + 1, p[5] + 1, p[6] & 63);
                break;

            case 0x86:
                _next.Meshes[p[0]] = new TwoDfxMesh(GetAddress(p.AsSpan(1)), p[4] + 1, GetWord(5));
                break;

            case 0x87:
                var projection = new TwoDfxProjection(GetWord(0), GetWord(2), GetWord(4), GetWord(6));
                _next.Projection = projection.IsValid ? projection : _next.Projection;
                break;

            case 0x88:
                _next.Camera = TwoDfxPose.Read(p);
                break;

            case 0x90: // the colours are always the same on the TVC
                _isLogoVisible = true;
                _logoX = (p[0] & 6) << 7 | p[1];
                _logoY = (p[0] & 1) << 8 | p[2];
                break;
        }
    }

    private int GetWord(int index) => BinaryPrimitives.ReadUInt16LittleEndian(_arguments.AsSpan(index));

    public static int GetAddress(ReadOnlySpan<byte> data) => data[0] | data[1] << 8 | (data[2] & 0x7f) << 16;

    /// <summary>For the commands that go into a slot, with the number of the slot.</summary>
    public static int GetArgumentCount(byte command) => command switch
    {
        0x60 or 0x7f => 1,
        0x61 or 0x6f => 2,
        0x6e => 3,
        0x62 or 0x65 => 4,
        0x71 => 5,
        0x63 or 0x64 or 0x66 or 0x67 or 0x6a or 0x6b or 0x74 or 0x79 => 6,
        0x68 or 0x69 or 0x6c or 0x6d or 0x70 or 0x72 or 0x73 => 8,
        0x75 or 0x76 => 9,
        0x77 => 10,
        0x78 or 0x7a or 0x7b or 0x7c => 12,
        _ => 0
    };

    private static int GetControlArgumentCount(byte command) => command switch
    {
        0x50 or 0x51 or 0x52 => 1,
        >= 0x54 and <= 0x57 => 2,
        0x5d or 0x5e or 0x90 => 4,
        0x5b => 5,
        0x5c or 0x5f or 0x86 => 7,
        0x87 => 8,
        0x88 => TwoDfxPose.Length,
        _ => 0
    };

    /// <summary>
    /// The TVC and the Enterprise have the bits of the two pixels of a byte mixed, IIGGRRBB. The card keeps the left pixel in
    /// the low half, with the bits in the order BGRI for the TVC.
    /// </summary>
    /// <param name="format">0 leaves the byte as it is, 1 is for the Enterprise and 2 for the TVC.</param>
    public static byte ConvertPixels(byte value, int format)
    {
        if (format == 0)
        {
            return value;
        }

        return (byte)(GetPixel(value >> 1) | GetPixel(value) << 4);

        int GetPixel(int bits)
        {
            int pixel = bits >> 3 & 8 | bits >> 2 & 4 | bits >> 1 & 2 | bits & 1;

            return format == 2 ? pixel >> 3 | pixel & 6 | (pixel & 1) << 3 : pixel;
        }
    }

    /// <summary>The beam starts a line.</summary>
    public void StartLine(int rasterLine)
    {
        if (!_isAwake || _isTerminal)
        {
            return;
        }

        for (int i = 0; i < RasterInterruptCount; i++)
        {
            if (_rasterLines[i] != 0 && _rasterLines[i] == rasterLine)
            {
                _pendingInterrupts |= (byte)(1 << i);
            }
        }
    }

    /// <summary>The program's changes appear, and the picture is drawn.</summary>
    public void StartFrame()
    {
        _frames++;
        if (!_isAwake)
        {
            return;
        }

        if (_isTerminal)
        {
            if (_isChanged)
            {
                ShowFirmwarePage();
            }

            return;
        }

        if (_hasNextCollision)
        {
            _collision = _nextCollision;
            _hasNextCollision = false;
        }

        if (_isUnpacking)
        {
            Unpack(); // takes the whole frame
            return;
        }

        if (_isHalfRate && _frames % 2 != 0)
        {
            return;
        }

        if (_isChanged)
        {
            _isChanged = false;
            _shown.CopyFrom(_next);
            Draw();
            _nextCollision = _renderer.FindCollision();
        }

        _hasNextCollision = true;
    }

    private void Unpack()
    {
        _isUnpacking = false;
        if (Zx1.Unpack(_ram, _unpackSource, value => ConvertPixels(value, _unpackFormat)) is not { } data)
        {
            return;
        }

        int first = Math.Min(data.Length, RamSize - _unpackTarget);
        data.AsSpan(0, first).CopyTo(_ram.AsSpan(_unpackTarget));
        data.AsSpan(first).CopyTo(_ram);
    }

    private void ShowFirmwarePage()
    {
        _isChanged = false;
        _shown.Clear();
        TransparentColour = 0;
        EngineMode = TwoDfxEngineMode.Forced;
        (_isLogoVisible, _logoX, _logoY) = (true, 279, 129);
        (_collision, _pendingInterrupts) = (false, 0);
        Draw();
    }

    private void Draw()
    {
        _renderer.Draw(_shown, TransparentColour, _isLogoVisible ? (_logoX, _logoY) : null);
        PictureVersion++;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _isAwake);
        archive.Sync(ref _isTerminal);
        archive.Sync(ref _isHalfRate);
        archive.Sync(ref _frames);
        archive.Sync(ref _isChanged);
        EngineMode = (TwoDfxEngineMode)archive.Sync((byte)EngineMode);
        TransparentColour = (byte)(archive.Sync(TransparentColour) & 15);
        archive.Sync(ref _session);
        archive.Sync(ref _command);
        archive.Sync(ref _layer);
        archive.Sync(_arguments);
        archive.Sync(ref _argumentCount, 0, _arguments.Length);
        archive.Sync(ref _argumentsNeeded, 0, _arguments.Length);
        if (_argumentCount > _argumentsNeeded || _layer >= TwoDfxScene.LayerCount || _session > Session.Unpack ||
            _session == Session.Sprite && _command >= TwoDfxScene.SpriteCount)
        {
            throw new InvalidDataException("The saved state has an impossible command of the 2dfx.");
        }

        archive.Sync(ref _uploadAddress, 0, AddressMask);
        archive.Sync(ref _uploadLeft, 0, 0x10000);
        archive.Sync(ref _isUnpacking);
        archive.Sync(ref _unpackSource, 0, AddressMask);
        archive.Sync(ref _unpackTarget, 0, AddressMask);
        archive.Sync(ref _unpackFormat);
        archive.Sync(_rasterLines);
        archive.Sync(ref _pendingInterrupts);
        archive.Sync(ref _collision);
        archive.Sync(ref _nextCollision);
        archive.Sync(ref _hasNextCollision);
        archive.Sync(ref _isLogoVisible);
        archive.Sync(ref _logoX, 0, 1023);
        archive.Sync(ref _logoY, 0, 511);
        _next.SyncState(archive);
        _shown.SyncState(archive);
        for (int address = 0; address < RamSize; address += StatePageSize)
        {
            Span<byte> page = _ram.AsSpan(address, StatePageSize);
            if (archive.Sync(!archive.IsLoading && page.ContainsAnyExcept((byte)0)))
            {
                archive.Sync(page);
            }
            else if (archive.IsLoading)
            {
                page.Clear();
            }
        }

        if (archive.IsLoading)
        {
            Draw(); // what the program has uploaded since the vertical sync may already be seen
        }
    }
}
