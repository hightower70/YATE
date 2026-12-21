namespace YATE.Core.Emulation.States;

/// <param name="Game">The program it belongs to, as the name of its folder.</param>
/// <param name="PictureFile">A PNG of the screen, if there is one.</param>
public sealed record SavedGame(string Game, string Name, string File, string? PictureFile, DateTime Time);

/// <summary>Saved states with names, in a folder for each game.</summary>
public sealed class SavedGameStore
{
    private const string PictureExtension = ".png";
    private const int MaxNameLength = 80;

    private static readonly string[] s_deviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        .. Enumerable.Range(1, 9).Select(i => $"COM{i}"),
        .. Enumerable.Range(1, 9).Select(i => $"LPT{i}")
    ];

    public SavedGameStore(string folder)
    {
        Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    }

    public string Folder { get; }

    /// <summary>The games with saves, by name.</summary>
    public IReadOnlyList<string> GetGames() => !Directory.Exists(Folder) ? [] :
    [
        .. Directory.EnumerateDirectories(Folder)
            .Where(folder => Directory.EnumerateFiles(folder, "*" + MachineStateFile.Extension).Any())
            .Select(folder => Path.GetFileName(folder))
            .Order(StringComparer.CurrentCultureIgnoreCase)
    ];

    /// <summary>The newest first.</summary>
    public IReadOnlyList<SavedGame> GetSaves(string game)
    {
        string folder = Path.Combine(Folder, ToFileName(game));

        return !Directory.Exists(folder) ? [] :
        [
            .. Directory.EnumerateFiles(folder, "*" + MachineStateFile.Extension)
                .Select(Create)
                .OrderByDescending(save => save.Time)
        ];
    }

    public bool Contains(string game, string name) => File.Exists(GetFile(game, name));

    /// <summary>"Save 1" and so on, after the highest number.</summary>
    public string GetNextName(string game)
    {
        const string prefix = "Save ";
        int last = GetSaves(game)
            .Select(save => save.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(save.Name.AsSpan(prefix.Length), out int number) ? number : 0)
            .Append(0)
            .Max();

        return prefix + (last + 1);
    }

    /// <summary>Replaces a save with the same name. If that fails, the old one stays.</summary>
    /// <param name="picture">A PNG of the screen.</param>
    public SavedGame Save(string game, string name, byte[] state, byte[] picture)
    {
        string file = GetFile(game, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string unfinished = file + ".new";
        try
        {
            File.WriteAllBytes(unfinished, state);
            File.Move(unfinished, file, overwrite: true);
        }
        catch
        {
            File.Delete(unfinished);
            throw;
        }

        File.WriteAllBytes(GetPictureFile(file), picture);

        return Create(file);
    }

    /// <summary>The game that a file is a save of, or null if it is somewhere else.</summary>
    public string? FindGame(string file)
    {
        string? folder = Path.GetDirectoryName(Path.GetFullPath(file));
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return string.Equals(Path.GetDirectoryName(folder), Folder, comparison) ? Path.GetFileName(folder) : null;
    }

    /// <summary>A name that is allowed on every system and stays in its folder.</summary>
    public static string ToFileName(string name)
    {
        char[] characters = [.. name.Trim().Take(MaxNameLength).Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c)];
        string fileName = new string(characters).TrimEnd('.', ' ');
        bool isReserved = s_deviceNames.Contains(fileName.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase);

        return fileName.Length == 0 || isReserved ? "_" + fileName : fileName;
    }

    private string GetFile(string game, string name) => Path.Combine(Folder, ToFileName(game), ToFileName(name) + MachineStateFile.Extension);

    private static string GetPictureFile(string file) => Path.ChangeExtension(file, PictureExtension);

    private static SavedGame Create(string file)
    {
        string picture = GetPictureFile(file);

        return new SavedGame(
            Path.GetFileName(Path.GetDirectoryName(file))!,
            Path.GetFileNameWithoutExtension(file),
            file,
            File.Exists(picture) ? picture : null,
            File.GetLastWriteTime(file));
    }
}
