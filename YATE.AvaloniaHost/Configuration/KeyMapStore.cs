using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YATE.Core.Emulation;

namespace YATE.AvaloniaHost.Configuration;

/// <summary>The key maps of YATE, and the user's own ones in a folder. Their id is the file name.</summary>
internal sealed class KeyMapStore
{
    public const string CharactersId = "default"; // as it has always been in the settings
    public const string PositionsId = "position";

    public string Folder { get; } = Path.Combine(Path.GetDirectoryName(AvaloniaSettingsPathProvider.GetConfigFileName())!, "KeyMaps");

    public static string GetName(string id) => id switch
    {
        CharactersId => "By character, for typing",
        PositionsId => "By position, for games",
        _ => Path.GetFileNameWithoutExtension(id)
    };

    public IReadOnlyList<string> GetIds()
    {
        string[] files = [];
        try
        {
            if (Directory.Exists(Folder))
            {
                files = Directory.GetFiles(Folder, "*.txt");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then there are only those of YATE.
        }

        return [CharactersId, PositionsId, .. files.Select(file => Path.GetFileName(file)).Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    public KeyboardMap Load(string id) => id switch
    {
        CharactersId => KeyboardMap.Characters,
        PositionsId => KeyboardMap.Positions,
        _ => KeyboardMap.Parse(File.ReadAllText(Path.Combine(Folder, Path.GetFileName(id))))
    };

    /// <summary>Copies to change, if there is no file yet.</summary>
    public void CreateExample()
    {
        Directory.CreateDirectory(Folder);
        if (Directory.GetFiles(Folder, "*.txt").Length == 0)
        {
            File.WriteAllText(Path.Combine(Folder, "My keys by character.txt"), KeyboardMap.CharactersText);
            File.WriteAllText(Path.Combine(Folder, "My keys by position.txt"), KeyboardMap.PositionsText);
        }
    }
}
