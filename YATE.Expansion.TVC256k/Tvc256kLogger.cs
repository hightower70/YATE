using System;
using System.IO;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Shared diagnostic log for the card, written to the expansion data directory
/// (<c>%LOCALAPPDATA%\YATE\Expansions\TVC256k\tvc256k-msc.log</c>). Used by the file system (MSC /
/// $C0 file commands) and the video engine (sprite / video-mode setup).
/// </summary>
internal sealed class Tvc256kLogger
{
    private readonly string? _path;
    private readonly object _sync = new();

    private Tvc256kLogger(string? path) => _path = path;

    /// <summary>Set it while the card is installed, to log nothing twice when the machine goes through its past.</summary>
    public PortableTvcHostInput? HostInput { get; set; }

    public static Tvc256kLogger Create(IExpansionFileSystem fileSystem)
    {
        try
        {
            string path = Path.Combine(fileSystem.GetExpansionDataDirectory(Tvc256kExpansion.ExpansionId), "tvc256k-msc.log");
            File.WriteAllText(path, "TVC256k log" + Environment.NewLine);
            return new Tvc256kLogger(path);
        }
        catch
        {
            return new Tvc256kLogger(null);
        }
    }

    public void Log(string message)
    {
        if (_path is null || HostInput?.IsReplaying == true)
        {
            return;
        }

        try
        {
            lock (_sync)
            {
                File.AppendAllText(_path, message + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never disturb emulation.
        }
    }
}
