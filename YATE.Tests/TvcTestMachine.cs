using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.Tests;

/// <summary>
/// A TVC without a window. All input is timed by emulated frames, so the same calls always give the same result.
/// </summary>
internal sealed class TvcTestMachine
{
    public const int ScreenColumns = 64;
    public const int ScreenRows = 24;

    private const int LogoFrames = 400;
    private const int PromptFrames = 100;
    private const int KeyFrames = 4;
    private const int TextScreenAddress = 0x0100;

    private readonly List<short> _audio = new();
    private HostVideoFrame? _lastFrame;

    public TvcTestMachine(PortableTvcRomVersion rom = PortableTvcRomVersion.Basic22)
    {
        Core.Memory.LoadRom(PortableRomSet.Load(rom));
        Core.ColdReset();
    }

    public PortableTvcCore Core { get; } = new();

    /// <summary>Interleaved stereo samples produced since the start or the last <see cref="ClearAudio"/>.</summary>
    public IReadOnlyList<short> Audio => _audio;

    public string MemoryHash => Hash(Core.Memory.Snapshot().Span);

    public string AudioHash => Hash(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_audio)));

    public string FrameHash => Hash(MemoryMarshal.AsBytes<int>(_lastFrame!.Int32Pixels));

    public void RunFrames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _lastFrame = Core.RunFrame().VideoFrame ?? _lastFrame;
            _audio.AddRange(Core.Sound.FrameSamples);
        }
    }

    public void ClearAudio() => _audio.Clear();

    /// <summary>Boots through the start-up logo, which waits for a key, to the BASIC prompt.</summary>
    public void BootToPrompt()
    {
        RunFrames(LogoFrames);
        Press(HostKey.Space);
        RunFrames(PromptFrames);
    }

    public void Press(HostKey key)
    {
        Core.Keyboard.KeyDown(key, HostKeyModifiers.None);
        RunFrames(KeyFrames);
        Core.Keyboard.KeyUp(key, HostKeyModifiers.None);
        RunFrames(KeyFrames);
    }

    /// <summary>Types letters, digits and spaces, then RETURN.</summary>
    public void TypeLine(string text)
    {
        foreach (char c in text.ToUpperInvariant())
        {
            Press(c switch
            {
                ' ' => HostKey.Space,
                >= '0' and <= '9' => HostKey.D0 + (c - '0'),
                >= 'A' and <= 'Z' => HostKey.A + (c - 'A'),
                _ => throw new ArgumentException($"Cannot type '{c}'.", nameof(text)),
            });
        }

        Press(HostKey.Return);
        RunFrames(50);
    }

    /// <summary>The text screen the TVC's editor keeps in memory; characters outside ASCII become '.'.</summary>
    public string[] ReadScreen()
    {
        ReadOnlySpan<byte> memory = Core.Memory.Snapshot().Span;
        var rows = new string[ScreenRows];
        for (int row = 0; row < ScreenRows; row++)
        {
            var text = new StringBuilder(ScreenColumns);
            foreach (byte code in memory.Slice(TextScreenAddress + row * ScreenColumns, ScreenColumns))
            {
                text.Append(code is >= 0x20 and < 0x7f ? (char)code : '.');
            }

            rows[row] = text.ToString().TrimEnd();
        }

        return rows;
    }

    public static string Hash<T>(ReadOnlySpan<T> data) where T : struct => Hash(MemoryMarshal.AsBytes(data));

    private static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data))[..16];
}
