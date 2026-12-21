using YATE.Core.Emulation.States;

namespace YATE.Expansion.TwoDfx;

internal record struct TwoDfxFont(int Address, int WidthInBytes, int HeightInBytes);

internal record struct TwoDfxBitmap(int Address, int Width, int Height);

internal record struct TwoDfxTileMap(int Address, int Columns, int Rows, int TileSet);

/// <summary>
/// What the 2dfx draws. There are two: the program writes into one, and the other, a copy made at the vertical sync, is on
/// the screen. A resource that is not defined has the length 0, or the address <see cref="Undefined"/>.
/// </summary>
internal sealed class TwoDfxScene
{
    public const int SpriteCount = 64;
    public const int SpriteLength = 9;
    public const int LayerCount = 2;
    public const int SlotCount = 256;
    public const int MaxArguments = 11;
    public const int SlotLength = 2 + MaxArguments; // command, number of arguments, arguments
    public const int Undefined = -1;
    public const byte Return = 0x7f;

    public byte[] Sprites { get; } = new byte[SpriteCount * SpriteLength];

    /// <summary>The commands of the background, then those of the foreground.</summary>
    public byte[] Commands { get; } = new byte[LayerCount * SlotCount * SlotLength];

    public TwoDfxFont[] Fonts { get; } = new TwoDfxFont[64];
    public TwoDfxBitmap[] Bitmaps { get; } = new TwoDfxBitmap[256];
    public int[] Patterns { get; } = new int[64];
    public int[] TileSets { get; } = new int[64];
    public TwoDfxTileMap[] TileMaps { get; } = new TwoDfxTileMap[32];
    public TwoDfxMesh[] Meshes { get; } = new TwoDfxMesh[256];
    public TwoDfxPose Camera;
    public TwoDfxProjection Projection;

    public TwoDfxScene() => Clear();

    public Span<byte> GetSprite(int index) => Sprites.AsSpan(index * SpriteLength, SpriteLength);

    public Span<byte> GetSlot(int layer, int slot) => Commands.AsSpan((layer * SlotCount + slot) * SlotLength, SlotLength);

    public void Clear()
    {
        foreach (Array table in Tables)
        {
            Array.Clear(table);
        }

        Array.Fill(Patterns, Undefined);
        Array.Fill(TileSets, Undefined);
        for (int layer = 0; layer < LayerCount; layer++)
        {
            GetSlot(layer, 0)[0] = Return;
        }

        Camera = default;
        Projection = TwoDfxProjection.Default;
    }

    public void CopyFrom(TwoDfxScene other)
    {
        foreach ((Array from, Array to) in other.Tables.Zip(Tables))
        {
            Array.Copy(from, to, from.Length);
        }

        Camera = other.Camera;
        Projection = other.Projection;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(Sprites);
        archive.Sync(Commands);
        archive.Sync(Fonts);
        archive.Sync(Bitmaps);
        archive.Sync(Patterns);
        archive.Sync(TileSets);
        archive.Sync(TileMaps);
        archive.Sync(Meshes);
        archive.Sync(ref Camera);
        archive.Sync(ref Projection);
    }

    private Array[] Tables => [Sprites, Commands, Fonts, Bitmaps, Patterns, TileSets, TileMaps, Meshes];
}
