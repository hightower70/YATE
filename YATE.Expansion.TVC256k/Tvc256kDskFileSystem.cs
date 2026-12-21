using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Files;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Backs the mounted DSK drive with a FAT12 floppy image (a .dsk file), reusing Core's
/// <see cref="PortableFat12DiskFileSystem"/> - the same engine the host's FAT12 disk-image editor
/// uses. The drive is flat (root directory only, as TVC .dsk images are), read/write; the mutated
/// image bytes are written back to the source .dsk file on unmount. Paths are POSIX and only the leaf
/// (8.3) file name is significant.
/// </summary>
internal sealed class Tvc256kDskFileSystem : IExpansionFileSystem
{
    private readonly byte[] _image;
    private PortableFat12DiskFileSystem _fs;

    public Tvc256kDskFileSystem(byte[] image)
    {
        _image = image;
        _fs = PortableFat12DiskFileSystem.Read(image);
    }

    /// <summary>The (possibly modified) disk image, for writing back to the .dsk file on unmount.</summary>
    public byte[] Image => _image;

    public string ConfigurationDirectory => string.Empty;
    public string UserDataDirectory => string.Empty;
    public string GetExpansionDataDirectory(string expansionId) => string.Empty;
    public string ResolveConfiguredPath(string path) => path;

    public bool FileExists(string path) => FindEntry(Leaf(path)) is not null;

    public bool DirectoryExists(string path) => Leaf(path).Length == 0; // flat: only the root exists

    public IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path)
    {
        return _fs.Files.Select(f => new ExpansionFileEntry(f.FileName, f.Size)).ToList();
    }

    public IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path)
    {
        return _fs.Files.Select(f => new ExpansionFileSystemEntry(f.FileName, "/" + f.FileName, false, f.Size)).ToList();
    }

    public void CreateDirectory(string path)
    {
        // FAT12 TVC .dsk images are flat; subdirectories are not supported.
    }

    public void DeleteDirectory(string path)
    {
    }

    public void DeleteFile(string path)
    {
        DiskImageFileEntry? entry = FindEntry(Leaf(path));
        if (entry is not null)
        {
            _fs.DeleteFile(_image, entry, out _);
            Reparse();
        }
    }

    public byte[] ReadAllBytes(string path)
    {
        DiskImageFileEntry? entry = FindEntry(Leaf(path));
        return entry is null ? Array.Empty<byte>() : _fs.ReadFile(_image, entry);
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        string name = Leaf(path);
        byte[] content = data.ToArray();
        DiskImageFileEntry? entry = FindEntry(name);
        if (entry is not null)
        {
            _fs.WriteFile(_image, entry, content, out _);
        }
        else
        {
            _fs.AddFile(_image, name, content, out _);
        }

        Reparse();
    }

    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share)
    {
        if (mode == FileMode.Open)
        {
            return new MemoryStream(ReadAllBytes(path), writable: false);
        }

        return new CommitStream(bytes => WriteAllBytes(path, bytes));
    }

    public void Rename(string from, string to)
    {
        DiskImageFileEntry? entry = FindEntry(Leaf(from));
        if (entry is not null)
        {
            _fs.RenameFile(_image, entry, Leaf(to), out _);
            Reparse();
        }
    }

    public IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => InactiveWatcher.Instance;
    public IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) => InactiveWatcher.Instance;

    private DiskImageFileEntry? FindEntry(string name)
    {
        return name.Length == 0
            ? null
            : _fs.Files.FirstOrDefault(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase));
    }

    // The FAT12 operations mutate the image bytes in place; re-parse so the directory listing and
    // subsequent operations see the new state.
    private void Reparse() => _fs = PortableFat12DiskFileSystem.Read(_image);

    private static string Leaf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private sealed class CommitStream : MemoryStream
    {
        private readonly Action<byte[]> _commit;
        private bool _committed;

        public CommitStream(Action<byte[]> commit) => _commit = commit;

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_committed)
            {
                _committed = true;
                _commit(ToArray());
            }

            base.Dispose(disposing);
        }
    }

    private sealed class InactiveWatcher : IExpansionFileWatcher
    {
        public static readonly InactiveWatcher Instance = new();
        public bool IsActive => false;
        public void Dispose() { }
    }
}
