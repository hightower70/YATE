using System;
using System.Collections.Generic;
using System.IO;

namespace YATE.AvaloniaHost.Configuration;

/// <summary>
/// The <c>--config</c> option: a settings file of its own, so that two YATEs can run with different cards. A name
/// without a folder is in YATE's settings folder, where the key maps and saved games are shared. A new file starts as a
/// copy of the usual settings.
/// </summary>
internal static class SettingsFileOption
{
    public const string Name = "--config";
    private const string Extension = ".config";

    /// <summary>The file the arguments ask for, or null for the usual one. It throws if it cannot be used.</summary>
    public static string? GetFile(IReadOnlyList<string> args, string usualFile)
    {
        string? value = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == Name)
            {
                value = i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : string.Empty;
            }
            else if (args[i].StartsWith(Name + "=", StringComparison.Ordinal))
            {
                value = args[i][(Name.Length + 1)..];
            }
        }

        if (value is null)
        {
            return null;
        }

        value = value.Trim();
        if (value.Length == 0)
        {
            throw new ArgumentException($"{Name} needs the name of a settings file.");
        }

        if (!Path.HasExtension(value))
        {
            value += Extension;
        }

        string folder = Path.GetDirectoryName(Path.GetFullPath(usualFile))!;
        string file = Path.GetFileName(value) == value ? Path.Combine(folder, value) : Path.GetFullPath(value);
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (File.Exists(usualFile))
            {
                File.Copy(usualFile, file);
            }
        }

        return file;
    }
}
