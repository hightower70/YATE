using System.Text;
using YATE.Core.Emulation;
using YATE.Core.Emulation.States;

namespace YATE.AvaloniaExpansion;

/// <summary>
/// The folder of an emulated SD card or drive. The machine can go back in time with files in use: in its past it gets the
/// same answers as before, and the files of the host are neither read nor written. Going back does not undo what was
/// written to them, so a machine that runs on from a past moment finds the files as they are now.
/// Every failure is an <see cref="IOException"/>, now as in the past.
/// A program can put anything into a file name, such as "..\\" or "C:\\". Nothing outside the folder exists for it.
/// </summary>
/// <param name="files">The files of the host.</param>
/// <param name="root">The folder. Without one there are no files.</param>
public sealed class RecordedFileSystem(IExpansionFileSystem files, string root) : IExpansionFileSystem
{
    private const byte Succeeded = 0;
    private const byte Failed = 1;

    // Answers to questions about the existence of something.
    private const byte No = 0;
    private const byte Yes = 1;
    private const byte Unknown = 2;

    /// <summary>Set it while the card is installed. Without it everything goes straight to the host.</summary>
    public PortableTvcHostInput? HostInput { get; set; }

    public string ConfigurationDirectory => files.ConfigurationDirectory;
    public string UserDataDirectory => files.UserDataDirectory;
    public string GetExpansionDataDirectory(string expansionId) => files.GetExpansionDataDirectory(expansionId);
    public string ResolveConfiguredPath(string path) => files.ResolveConfiguredPath(path);

    public bool FileExists(string path) => Exists(() => IsInFolder(path) && files.FileExists(path));
    public bool DirectoryExists(string path) => Exists(() => IsInFolder(path) && files.DirectoryExists(path));

    public IReadOnlyList<ExpansionFileEntry> EnumerateFiles(string path)
    {
        ReadOnlySpan<byte> answer = Ask(() => Write(writer =>
        {
            foreach (ExpansionFileEntry entry in files.EnumerateFiles(Check(path)))
            {
                writer.Write(entry.Name);
                writer.Write(entry.Length);
            }
        }));

        return ReadAll(answer, reader => new ExpansionFileEntry(reader.ReadString(), reader.ReadInt64()));
    }

    public IReadOnlyList<ExpansionFileSystemEntry> EnumerateEntries(string path)
    {
        ReadOnlySpan<byte> answer = Ask(() => Write(writer =>
        {
            foreach (ExpansionFileSystemEntry entry in files.EnumerateEntries(Check(path)))
            {
                writer.Write(entry.Name);
                writer.Write(entry.FullPath);
                writer.Write(entry.IsDirectory);
                writer.Write(entry.Length);
            }
        }));

        return ReadAll(
            answer, reader => new ExpansionFileSystemEntry(reader.ReadString(), reader.ReadString(), reader.ReadBoolean(), reader.ReadInt64()));
    }

    public void CreateDirectory(string path) => Do(() => files.CreateDirectory(Check(path)));
    public void DeleteFile(string path) => Do(() => files.DeleteFile(Check(path)));
    public void DeleteDirectory(string path) => Do(() => files.DeleteDirectory(Check(path)));
    public byte[] ReadAllBytes(string path) => Ask(() => files.ReadAllBytes(Check(path))).ToArray();

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        byte[] copy = data.ToArray();
        Do(() => files.WriteAllBytes(Check(path), copy));
    }

    /// <summary>Renames a file or a directory.</summary>
    /// <returns>False if there is none.</returns>
    public bool Move(string from, string to) => Exists(() =>
    {
        string source = files.ResolveConfiguredPath(Check(from));
        string target = files.ResolveConfiguredPath(Check(to));
        if (File.Exists(source))
        {
            File.Move(source, target);
            return true;
        }

        if (Directory.Exists(source))
        {
            Directory.Move(source, target);
            return true;
        }

        return false;
    });

    public Stream OpenFile(string path, FileMode mode, FileAccess access, FileShare share)
    {
        Stream? opened = null;
        long length = BitConverter.ToInt64(Ask(() =>
        {
            opened = files.OpenFile(Check(path), mode, access, share);

            return BitConverter.GetBytes(opened.Length);
        }));

        return new RecordedStream(this, path, access, share, length, opened) { Position = mode == FileMode.Append ? length : 0 };
    }

    public IExpansionFileWatcher WatchFile(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) =>
        files.WatchFile(path, debounce, changed);

    public IExpansionFileWatcher WatchDirectory(string path, TimeSpan debounce, Action<ExpansionFileChangedEvent> changed) =>
        files.WatchDirectory(path, debounce, changed);

    /// <summary>
    /// Saves or loads an open file of this file system: its name and position, not its content. The file is opened again
    /// when it is used next, and gets back the length it had when it is written.
    /// </summary>
    public Stream? SyncStream(StateArchive archive, Stream? stream)
    {
        var recorded = stream as RecordedStream;
        bool isOpen = archive.Sync(recorded is not null);
        if (archive.IsLoading)
        {
            Release(recorded);
        }

        if (!isOpen)
        {
            return null;
        }

        string path = SyncPath(archive, recorded?.Path ?? "");
        FileAccess access = archive.Sync(recorded?.Access ?? default);
        FileShare share = archive.Sync(recorded?.Share ?? default);
        long length = archive.Sync(recorded?.Length ?? 0);
        long position = archive.Sync(recorded?.Position ?? 0);
        if (!archive.IsLoading)
        {
            return stream;
        }

        if (length < 0 || position < 0)
        {
            throw new InvalidDataException("The saved state has an open file with an impossible position.");
        }

        return new RecordedStream(this, path, access, share, length) { Position = position };
    }

    /// <summary>Gives an open file back to the host without the machine noticing it, because another state is loaded.</summary>
    public static void Release(Stream? stream) => (stream as RecordedStream)?.Release();

    /// <summary>Saves or loads a path within the folder, wherever the folder is. Other paths get lost: they become empty.</summary>
    public string SyncPath(StateArchive archive, string path)
    {
        string relative = archive.Sync(GetRelativePath(path)?.Replace('\\', '/') ?? "");
        if (!archive.IsLoading)
        {
            return path;
        }

        string folder = files.ResolveConfiguredPath(root);
        string loaded = relative.Length > 0 ? Path.Combine(folder, relative) : "";

        return IsInFolder(loaded) ? loaded : "";
    }

    private bool IsInFolder(string path) => GetRelativePath(path) is not null;

    private string Check(string path) =>
        IsInFolder(path) ? path : throw new IOException("The file is not in the folder of the card.");

    /// <summary>The path within the folder, or null if it leads out of it or is no path at all.</summary>
    private string? GetRelativePath(string path)
    {
        try
        {
            string folder = files.ResolveConfiguredPath(root);
            string file = files.ResolveConfiguredPath(path);
            if (folder.Length == 0 || file.Length == 0)
            {
                return null;
            }

            string relative = Path.GetRelativePath(folder, file);

            return Path.IsPathRooted(relative) || relative.Split('/', '\\').Contains("..") ? null : relative;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    /// <summary>Saves or loads a directory that has been read, without the full paths.</summary>
    public static IReadOnlyList<ExpansionFileSystemEntry> SyncEntries(StateArchive archive, IReadOnlyList<ExpansionFileSystemEntry> entries) =>
        SyncList(archive, entries, new ExpansionFileSystemEntry("", "", false, 0), entry =>
        {
            string name = archive.Sync(entry.Name);

            return new ExpansionFileSystemEntry(name, name, archive.Sync(entry.IsDirectory), archive.Sync(entry.Length));
        });

    /// <inheritdoc cref="SyncEntries(StateArchive, IReadOnlyList{ExpansionFileSystemEntry})"/>
    public static IReadOnlyList<ExpansionFileEntry> SyncEntries(StateArchive archive, IReadOnlyList<ExpansionFileEntry> entries) =>
        SyncList(archive, entries, new ExpansionFileEntry("", 0), entry =>
            new ExpansionFileEntry(archive.Sync(entry.Name), archive.Sync(entry.Length)));

    private static IReadOnlyList<T> SyncList<T>(StateArchive archive, IReadOnlyList<T> entries, T empty, Func<T, T> sync)
    {
        int count = entries.Count;
        archive.Sync(ref count, 0, int.MaxValue);
        var found = new List<T>();
        for (int i = 0; i < count; i++)
        {
            found.Add(sync(archive.IsLoading ? empty : entries[i]));
        }

        return archive.IsLoading ? found : entries;
    }

    private bool Exists(Func<bool> ask)
    {
        byte answer = HostInput?.Read(Answer, Yes) ?? Answer();

        return answer == Unknown ? throw new IOException("The host cannot access the file.") : answer == Yes;

        byte Answer()
        {
            try
            {
                return ask() ? Yes : No;
            }
            catch (Exception)
            {
                return Unknown;
            }
        }
    }

    private void Do(Action change) => Ask(() =>
    {
        change();

        return [];
    });

    private ReadOnlySpan<byte> Ask(Func<byte[]> ask)
    {
        byte[] answer = HostInput?.Read(Answer) ?? Answer();
        if (answer.Length > 0 && answer[0] == Failed)
        {
            throw new IOException(Encoding.UTF8.GetString(answer.AsSpan(1)));
        }

        return answer.Length > 0 ? answer.AsSpan(1) : [];

        byte[] Answer()
        {
            try
            {
                byte[] result = ask();

                return result.Length > 0 ? [Succeeded, .. result] : [];
            }
            catch (Exception ex)
            {
                return [Failed, .. Encoding.UTF8.GetBytes(ex.Message)];
            }
        }
    }

    private static byte[] Write(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        writer.Flush();

        return stream.ToArray();
    }

    private static List<T> ReadAll<T>(ReadOnlySpan<byte> answer, Func<BinaryReader, T> read)
    {
        using var stream = new MemoryStream(answer.ToArray());
        using var reader = new BinaryReader(stream);
        var entries = new List<T>();
        while (stream.Position < stream.Length)
        {
            entries.Add(read(reader));
        }

        return entries;
    }

    /// <summary>An open file, which knows its position and length without the host.</summary>
    private sealed class RecordedStream(
        RecordedFileSystem owner, string path, FileAccess access, FileShare share, long length, Stream? opened = null) : Stream
    {
        private Stream? _file = opened;
        private long _length = length;
        private bool _isClosed;

        // The file on the host may have become longer since the moment the machine has gone back to.
        private bool _mayBeLonger = opened is null;

        public string Path => path;
        public FileAccess Access => access;
        public FileShare Share => share;

        public override bool CanRead => !_isClosed && access.HasFlag(FileAccess.Read);
        public override bool CanWrite => !_isClosed && access.HasFlag(FileAccess.Write);
        public override bool CanSeek => !_isClosed;
        public override long Length => _length;
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = buffer.Length;
            ReadOnlySpan<byte> data = owner.Ask(() =>
            {
                byte[] block = new byte[count];

                return block[..OpenAtPosition().Read(block)];
            });
            data.CopyTo(buffer);
            Position += data.Length;
            _length = Math.Max(_length, Position);

            return data.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            byte[] data = buffer.ToArray();
            owner.Do(() => OpenToWrite().Write(data));
            Position += data.Length;
            _length = Math.Max(_length, Position);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long position = offset + origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => Position,
                _ => _length,
            };
            if (position < 0)
            {
                throw new IOException("A position before the start of the file.");
            }

            return Position = position;
        }

        public override void SetLength(long value)
        {
            owner.Do(() => OpenToWrite().SetLength(value));
            _length = value;
            Position = Math.Min(Position, value);
        }

        public override void Flush() => owner.Do(() => _file?.Flush());

        public void Release()
        {
            _isClosed = true;
            try
            {
                _file?.Dispose();
            }
            catch (IOException)
            {
                // The disk is full or gone, and nobody is waiting for the data any more.
            }

            _file = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_isClosed)
            {
                _isClosed = true;
                owner.Do(() => _file?.Dispose());
                _file = null;
            }

            base.Dispose(disposing);
        }

        private Stream OpenToWrite()
        {
            Stream file = OpenAtPosition();
            if (_mayBeLonger && file.Length > _length)
            {
                file.SetLength(_length);
                file.Position = Position;
            }

            _mayBeLonger = false;

            return file;
        }

        private Stream OpenAtPosition()
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            _file ??= path.Length > 0
                ? owner.OpenOnHost(path, access, share)
                : throw new IOException("The file is outside the folder of the card.");
            if (_file.Position != Position)
            {
                _file.Position = Position;
            }

            return _file;
        }
    }

    private Stream OpenOnHost(string path, FileAccess access, FileShare share) => files.OpenFile(path, FileMode.Open, access, share);
}
