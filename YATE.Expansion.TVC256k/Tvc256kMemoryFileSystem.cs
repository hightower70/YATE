using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// A writable, hierarchical, in-memory file system used to back the PSRAM (slow-RAM) drive. The real
/// card stores this drive as a LittleFS image inside the 8 MB PSRAM; because the emulation works at
/// the file-operation level (like the USB drive being a host folder rather than emulated FAT), we
/// never touch the on-storage format - a plain in-memory store reproduces the card's behaviour:
/// read/write, subdirectories, and volatility (contents live only while the card is powered).
/// Paths are POSIX absolute ("/dir/file"), matching the drive's resolved paths, and are compared
/// case-insensitively.
/// </summary>
internal sealed class Tvc256kMemoryFileSystem : IExpansionFileSystem, IPortableTvcState
{
    private const int MaxFileLength = 32 * 1024 * 1024;

    // The order of both is that of the directory listings, so it is part of the state.
    private readonly OrderedDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _dirs = ["/"];

    public string ConfigurationDirectory => string.Empty;
    public string UserDataDirectory => string.Empty;
    public string GetExpansionDataDirectory(string expansionId) => string.Empty;
    public string ResolveConfiguredPath(string path) => Normalize(path);

    public void Clear()
    {
        _files.Clear();
        _dirs.Clear();
        _dirs.Add("/");
    }

    public void SyncState(StateArchive archive)
    {
        List<string> dirs = [.. _dirs];
        KeyValuePair<string, byte[]>[] files = [.. _files];
        int dirCount = archive.Sync(dirs.Count);
        int fileCount = archive.Sync(files.Length);
        if (archive.IsLoading)
        {
            _dirs.Clear();
            _files.Clear();
        }

        for (int i = 0; i < dirCount; i++)
        {
            string dir = archive.Sync(archive.IsLoading ? "" : dirs[i]);
            if (archive.IsLoading)
            {
                _dirs.Add(dir);
            }
        }

        for (int i = 0; i < fileCount; i++)
        {
            string path = archive.Sync(archive.IsLoading ? "" : files[i].Key);
            byte[] content = archive.Sync(archive.IsLoading ? [] : files[i].Value, MaxFileLength);
            if (archive.IsLoading)
            {
                _files[path] = content;
            }
        }
    }

    public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

    public bool DirectoryExists(string path)
    {
        string normalized = Normalize(path);
        return normalized == "/" || ContainsDirectory(normalized);
    }

    public IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path)
    {
        string dir = Normalize(path);
        return _files
            .Where(f => string.Equals(ParentOf(f.Key), dir, StringComparison.OrdinalIgnoreCase))
            .Select(f => new ExpansionFileEntry(LeafOf(f.Key), f.Value.Length))
            .ToList();
    }

    public IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path)
    {
        string dir = Normalize(path);
        var entries = new List<ExpansionFileSystemEntry>();
        foreach (string subDir in _dirs)
        {
            if (subDir != "/" && string.Equals(ParentOf(subDir), dir, StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(new ExpansionFileSystemEntry(LeafOf(subDir), subDir, true, 0));
            }
        }

        foreach (KeyValuePair<string, byte[]> file in _files)
        {
            if (string.Equals(ParentOf(file.Key), dir, StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(new ExpansionFileSystemEntry(LeafOf(file.Key), file.Key, false, file.Value.Length));
            }
        }

        return entries;
    }

    public void CreateDirectory(string path)
    {
        string normalized = Normalize(path);
        for (string current = normalized; current != "/"; current = ParentOf(current))
        {
            AddDirectory(current);
        }
    }

    public void DeleteFile(string path) => _files.Remove(Normalize(path));

    public void DeleteDirectory(string path)
    {
        string dir = Normalize(path);
        string prefix = dir == "/" ? "/" : dir + "/";
        foreach (string key in _files.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _files.Remove(key);
        }

        foreach (string sub in _dirs.Where(d => d == dir || d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _dirs.Remove(sub);
        }
    }

    public byte[] ReadAllBytes(string path)
    {
        return _files.TryGetValue(Normalize(path), out byte[]? data) ? data : Array.Empty<byte>();
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        string normalized = Normalize(path);
        EnsureParent(normalized);
        _files[normalized] = data.ToArray();
    }

    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share)
    {
        string normalized = Normalize(path);
        if (mode == FileMode.Open)
        {
            byte[] data = _files.TryGetValue(normalized, out byte[]? existing) ? existing : Array.Empty<byte>();
            return new Tvc256kMemoryStream(data);
        }

        EnsureParent(normalized);
        return new Tvc256kMemoryStream(this, normalized);
    }

    public void Rename(string from, string to)
    {
        string fromPath = Normalize(from);
        string toPath = Normalize(to);
        if (_files.TryGetValue(fromPath, out byte[]? data))
        {
            _files.Remove(fromPath);
            EnsureParent(toPath);
            _files[toPath] = data;
            return;
        }

        if (!ContainsDirectory(fromPath))
        {
            return;
        }

        string fromPrefix = fromPath + "/";
        string toPrefix = toPath + "/";
        CreateDirectory(toPath);
        foreach (string key in _files.Keys.Where(k => k.StartsWith(fromPrefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _files[toPrefix + key[fromPrefix.Length..]] = _files[key];
            _files.Remove(key);
        }

        foreach (string sub in _dirs.Where(d => d.StartsWith(fromPrefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            AddDirectory(toPrefix + sub[fromPrefix.Length..]);
            _dirs.Remove(sub);
        }

        _dirs.RemoveAll(dir => string.Equals(dir, fromPath, StringComparison.OrdinalIgnoreCase));
    }

    public IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => InactiveWatcher.Instance;
    public IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => InactiveWatcher.Instance;

    private bool ContainsDirectory(string path) => _dirs.Contains(path, StringComparer.OrdinalIgnoreCase);

    private void AddDirectory(string path)
    {
        if (!ContainsDirectory(path))
        {
            _dirs.Add(path);
        }
    }

    private void EnsureParent(string path)
    {
        string parent = ParentOf(path);
        if (parent != "/")
        {
            CreateDirectory(parent);
        }
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "/";
        }

        string normalized = path.Replace('\\', '/');
        if (!normalized.StartsWith('/'))
        {
            normalized = "/" + normalized;
        }

        if (normalized.Length > 1 && normalized.EndsWith('/'))
        {
            normalized = normalized.TrimEnd('/');
        }

        return normalized.Length == 0 ? "/" : normalized;
    }

    private static string ParentOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash <= 0 ? "/" : path[..slash];
    }

    private static string LeafOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private sealed class InactiveWatcher : IExpansionFileWatcher
    {
        public static readonly InactiveWatcher Instance = new();
        public bool IsActive => false;
        public void Dispose() { }
    }
}
