using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MMKiwi.MdbReader;
using YATE.AvaloniaHost.Configuration;

namespace YATE.AvaloniaHost.Gamebase;

public sealed class GamebaseCatalogReader
{
    public IReadOnlyList<GamebaseEntry> Load(AvaloniaGamebaseSettings settings)
    {
        string databaseFile = ResolveDatabaseFile(settings);
        if (string.IsNullOrWhiteSpace(databaseFile))
        {
            return Array.Empty<GamebaseEntry>();
        }

        string rootFolder = ResolveRootFolder(settings, databaseFile);
        using MdbConnection connection = MdbConnection.Open(databaseFile);
        return LoadFromMdb(connection, rootFolder);
    }

    private static IReadOnlyList<GamebaseEntry> LoadFromMdb(MdbConnection connection, string rootFolder)
    {
        Dictionary<int, string> difficulties = LoadLookup(connection, "Difficulty", "DI_Id", "Difficulty");
        Dictionary<int, string> publishers = LoadLookup(connection, "Publishers", "PU_Id", "Publisher");
        Dictionary<int, string> genres = LoadLookup(connection, "Genres", "GE_Id", "Genre");
        Dictionary<int, string> languages = LoadLookup(connection, "Languages", "LA_Id", "Language");
        Dictionary<int, string> years = LoadLookup(connection, "Years", "YE_Id", "Year");
        Dictionary<int, string> programmers = LoadLookup(connection, "Programmers", "PR_Id", "Programmer");

        List<GamebaseEntry> entries = new();
        foreach (MdbDataRow row in connection.Tables["Games"].Rows)
        {
            GamebaseEntry entry = CreateEntry(row, rootFolder, difficulties, publishers, genres, languages, years, programmers);
            if (!string.IsNullOrWhiteSpace(entry.Name))
            {
                entries.Add(entry);
            }
        }

        return entries
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static Dictionary<int, string> LoadLookup(MdbConnection connection, string tableName, string keyColumn, string valueColumn)
    {
        MdbTable? table = connection.Tables.TryGetValue(tableName);
        if (table is null)
        {
            return new Dictionary<int, string>();
        }

        Dictionary<int, string> values = new();
        foreach (MdbDataRow row in table.Rows)
        {
            int key = ReadInt(row, keyColumn);
            if (key >= 0 && !values.ContainsKey(key))
            {
                values.Add(key, ReadString(row, valueColumn));
            }
        }

        return values;
    }

    private static GamebaseEntry CreateEntry(
        MdbDataRow row,
        string rootFolder,
        IReadOnlyDictionary<int, string> difficulties,
        IReadOnlyDictionary<int, string> publishers,
        IReadOnlyDictionary<int, string> genres,
        IReadOnlyDictionary<int, string> languages,
        IReadOnlyDictionary<int, string> years,
        IReadOnlyDictionary<int, string> programmers)
    {
        string screenshotFileName = ReadString(row, "ScrnshotFilename");
        string gameFileName = ReadString(row, "Filename");

        return new GamebaseEntry(
            Lookup(difficulties, ReadInt(row, "DI_Id")),
            Lookup(publishers, ReadInt(row, "PU_Id")),
            ReadString(row, "Name"),
            ReadString(row, "Comment"),
            ReadString(row, "MemoText"),
            Lookup(genres, ReadInt(row, "GE_Id")),
            Lookup(languages, ReadInt(row, "LA_Id")),
            Lookup(years, ReadInt(row, "YE_Id")),
            Lookup(programmers, ReadInt(row, "PR_Id")),
            screenshotFileName,
            gameFileName,
            Path.Combine(rootFolder, "Pictures", screenshotFileName),
            Path.Combine(rootFolder, "Games", gameFileName));
    }

    private static string Lookup(IReadOnlyDictionary<int, string> values, int key)
    {
        return values.TryGetValue(key, out string? value) ? value : string.Empty;
    }

    private static int ReadInt(MdbDataRow row, string columnName)
    {
        if (row.IsNull(columnName))
        {
            return -1;
        }

        return row.GetColumnType(columnName) switch
        {
            MdbColumnType.Byte or MdbColumnType.Int or MdbColumnType.LongInt => row.GetInt32(columnName),
            MdbColumnType.Text or MdbColumnType.Memo => int.TryParse(row.GetString(columnName), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : -1,
            _ => ConvertToInt(row.GetValue(columnName))
        };
    }

    private static string ReadString(MdbDataRow row, string columnName)
    {
        if (row.IsNull(columnName))
        {
            return string.Empty;
        }

        return row.GetColumnType(columnName) switch
        {
            MdbColumnType.Text or MdbColumnType.Memo => row.GetString(columnName) ?? string.Empty,
            MdbColumnType.Byte or MdbColumnType.Int or MdbColumnType.LongInt => row.GetInt32(columnName).ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(row.GetValue(columnName), CultureInfo.CurrentCulture) ?? string.Empty
        };
    }

    private static int ConvertToInt(object? value)
    {
        if (value is null)
        {
            return -1;
        }

        if (value is IConvertible convertible)
        {
            return convertible.ToInt32(CultureInfo.InvariantCulture);
        }

        return int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
            ? result
            : -1;
    }

    private static string ResolveDatabaseFile(AvaloniaGamebaseSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.DatabaseFile) && File.Exists(settings.DatabaseFile))
        {
            return settings.DatabaseFile;
        }

        if (string.IsNullOrWhiteSpace(settings.RootFolder) || !Directory.Exists(settings.RootFolder))
        {
            return string.Empty;
        }

        return Directory
            .EnumerateFiles(settings.RootFolder, "*.mdb", SearchOption.TopDirectoryOnly)
            .OrderBy(fileName => fileName)
            .FirstOrDefault() ?? string.Empty;
    }

    private static string ResolveRootFolder(AvaloniaGamebaseSettings settings, string databaseFile)
    {
        if (!string.IsNullOrWhiteSpace(settings.RootFolder) && Directory.Exists(settings.RootFolder))
        {
            return settings.RootFolder;
        }

        return Path.GetDirectoryName(databaseFile) ?? string.Empty;
    }
}
