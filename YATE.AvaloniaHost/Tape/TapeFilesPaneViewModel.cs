using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using YATE.AvaloniaHost.Debugging;
using YATE.AvaloniaHost.Platform;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.Files.TapeDecoding;

namespace YATE.AvaloniaHost.Tape;

/// <summary>What the tape container needs from the main window: the emulator's tape deck.</summary>
public interface ITapeFilesHost
{
    void InsertTape(TapeSignal signal);

    /// <summary>What the TVC has saved on the deck's empty tape, or null.</summary>
    TapeSignal? GetRecording();
}

/// <summary>
/// The tape container: programs read from WAV files, the audio input, CAS or TTP files, or the emulator's own tape
/// recording. They are saved as CAS files into a folder, or together as a WAV or TTP file, or put in the tape deck.
/// </summary>
/// <remarks>The decoder is TVCTape's, by Laszlo Arvai: it cleans the sound with a filter and a level control first.</remarks>
public sealed class TapeFilesPaneViewModel : DebugPaneViewModel
{
    public const string AutomaticFilter = "Automatic";
    private const string DefaultInput = "Default input";

    private readonly ITapeFilesHost _host;
    private readonly object _captureLock = new();
    private Sdl2AudioCapture? _capture;
    private TapeDecoder? _captureDecoder;
    private string _filter = AutomaticFilter;
    private string _input = DefaultInput;
    private string _statusText = "Open a WAV file, or record from the audio input";
    private int _level;
    private bool _isBusy;

    internal TapeFilesPaneViewModel(DebuggerController debugger, ITapeFilesHost host)
        : base(debugger, "TapeFiles", "Tape Files")
    {
        _host = host;
    }

    /// <summary>It is listed with the tools, not with the debugger's windows.</summary>
    public override bool IsTool => true;

    public ObservableCollection<TapeProgramItem> Programs { get; } = [];

    public IReadOnlyList<string> Filters { get; } = [AutomaticFilter, nameof(TapeFilter.Strong), nameof(TapeFilter.Fast), nameof(TapeFilter.None)];

    public string Filter
    {
        get => _filter;
        set => SetProperty(ref _filter, value);
    }

    public IReadOnlyList<string> Inputs { get; private set; } = [DefaultInput];

    public string Input
    {
        get => _input;
        set => SetProperty(ref _input, value ?? DefaultInput);
    }

    public bool IsRecording => _capture is not null;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>How loud the audio input is, 0-100.</summary>
    public int Level
    {
        get => _level;
        private set => SetProperty(ref _level, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool HasPrograms => Programs.Count > 0;

    public override string? State
    {
        get => Filter == AutomaticFilter ? null : Filter;
        set => Filter = Filters.Contains(value) ? value! : AutomaticFilter;
    }

    protected override void Refresh()
    {
    }

    public void RefreshInputs()
    {
        Inputs = [DefaultInput, .. Sdl2AudioCapture.GetDeviceNames()];
        OnPropertyChanged(nameof(Inputs));
        if (!Inputs.Contains(Input))
        {
            Input = DefaultInput;
        }
    }

    // --- Reading ---

    /// <summary>Reads WAV, CAS and TTP files. Programs found in a WAV file are added as they are found.</summary>
    public async Task OpenAsync(IReadOnlyList<string> files)
    {
        IsBusy = true;
        int before = Programs.Count;
        var problems = new List<string>();
        try
        {
            foreach (string file in files)
            {
                StatusText = $"Reading {Path.GetFileName(file)}...";
                try
                {
                    IReadOnlyList<TapeProgram> programs = await Task.Run(() => Read(file));
                    if (programs.Count == 0)
                    {
                        problems.Add($"{Path.GetFileName(file)} has no programs that can be read");
                    }

                    Add(programs, Path.GetFileName(file));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        StatusText = string.Join(". ", [Found(Programs.Count - before), .. problems]);
    }

    private IReadOnlyList<TapeProgram> Read(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        string name = Path.GetFileNameWithoutExtension(file);

        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".cas" => [TapeProgram.FromCas(name, bytes)],
            ".ttp" => PortableTvcTapeFile.ProgramsFromTtp(bytes),
            _ => TapeDecoder.Decode(PortableTvcTapeFile.ReadSamplesForDecoding(bytes), GetFilter(TapeFilter.Strong))
        };
    }

    /// <summary>Reads what the TVC has saved on the tape deck's empty tape.</summary>
    public async Task ReadTapeDeckAsync()
    {
        if (_host.GetRecording() is not { } recording)
        {
            StatusText = "The tape deck has no recording. Choose Record on the tape menu, then SAVE in the TVC";
            return;
        }

        IsBusy = true;
        try
        {
            IReadOnlyList<TapeProgram> programs = await Task.Run(() =>
                TapeDecoder.Decode(PortableTvcTapeFile.ReadSamplesForDecoding(PortableTvcTapeFile.ToWav(recording)), TapeFilter.None));
            Add(programs, "tape deck");
            StatusText = programs.Count == 0 ? "The tape deck's recording has no programs" : Found(programs.Count);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private TapeFilter GetFilter(TapeFilter automatic) => Enum.TryParse(Filter, out TapeFilter filter) ? filter : automatic;

    private void Add(IEnumerable<TapeProgram> programs, string source)
    {
        foreach (TapeProgram program in programs)
        {
            Programs.Add(new TapeProgramItem(program, source));
        }

        OnPropertyChanged(nameof(HasPrograms));
    }

    private static string Found(int count) => count switch
    {
        0 => "No programs found",
        1 => "1 program found",
        _ => $"{count} programs found"
    };

    // --- The audio input ---

    public void StartRecording()
    {
        if (_capture is not null)
        {
            return;
        }

        var decoder = new TapeDecoder(GetFilter(TapeFilter.Fast));
        int found = 0;
        decoder.ProgramFound += program => Dispatcher.UIThread.Post(() =>
        {
            Add([program], "audio input");
            found++;
            StatusText = $"Recording. {Found(found)}";
        });
        try
        {
            lock (_captureLock)
            {
                _captureDecoder = decoder;
                _capture = new Sdl2AudioCapture(Input == DefaultInput ? string.Empty : Input, TapeDecoder.SampleRate, OnCapturedSamples);
            }

            StatusText = "Recording. Play the tape";
        }
        catch (InvalidOperationException ex)
        {
            lock (_captureLock)
            {
                _captureDecoder = null;
                _capture = null;
            }

            StatusText = ex.Message;
        }

        OnPropertyChanged(nameof(IsRecording));
    }

    public void StopRecording()
    {
        Sdl2AudioCapture? capture;
        lock (_captureLock)
        {
            capture = _capture;
            _capture = null;
        }

        if (capture is null)
        {
            return;
        }

        capture.Dispose(); // no callback runs after this
        TapeDecoder? decoder;
        lock (_captureLock)
        {
            decoder = _captureDecoder;
            _captureDecoder = null;
        }

        decoder?.Flush(); // a program the recording cut short
        Level = 0;
        StatusText = $"Recording stopped. {Programs.Count} program{(Programs.Count == 1 ? "" : "s")} in the list";
        OnPropertyChanged(nameof(IsRecording));
    }

    // SDL's audio thread
    private void OnCapturedSamples(short[] samples, int count)
    {
        TapeDecoder? decoder;
        lock (_captureLock)
        {
            decoder = _captureDecoder;
        }

        if (decoder is null)
        {
            return;
        }

        int peak = 0;
        for (int i = 0; i < count; i++)
        {
            decoder.Process(samples[i]);
            peak = Math.Max(peak, Math.Abs((int)samples[i]));
        }

        Dispatcher.UIThread.Post(() => Level = peak * 100 / 32768);
    }

    // --- Writing ---

    /// <summary>Each program into its own CAS file, named after it. A damaged one gets a ! as TVCTape gives it.</summary>
    public void SaveCasFiles(IReadOnlyList<TapeProgramItem> items, string folder)
    {
        string last = string.Empty;
        try
        {
            foreach (TapeProgramItem item in items)
            {
                string name = item.Program.FileName + (item.Program.HasChecksumError ? "!" : "");
                string path = Path.Combine(folder, name + ".cas");
                for (int copy = 2; File.Exists(path); copy++)
                {
                    path = Path.Combine(folder, $"{name} ({copy}).cas");
                }

                File.WriteAllBytes(path, item.Program.ToCas());
                last = path;
            }

            StatusText = items.Count == 1 ? $"Saved {Path.GetFileName(last)}" : $"{items.Count} CAS files saved in {folder}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Not saved: {ex.Message}";
        }
    }

    public void SaveWav(IReadOnlyList<TapeProgramItem> items, string file) => Write(items, file, () =>
        PortableTvcTapeFile.ToWav(PortableTvcTapeFile.FromPrograms(Path.GetFileNameWithoutExtension(file), items.Select(item => item.Program))));

    public void SaveTtp(IReadOnlyList<TapeProgramItem> items, string file) => Write(items, file, () =>
        PortableTvcTapeFile.ToTtp(items.Select(item => item.Program)));

    private void Write(IReadOnlyList<TapeProgramItem> items, string file, Func<byte[]> bytes)
    {
        if (items.Count == 0)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(file, bytes());
            StatusText = $"Saved {Path.GetFileName(file)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusText = $"Not saved: {ex.Message}";
        }
    }

    public void InsertInTapeDeck(IReadOnlyList<TapeProgramItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        string name = items.Count == 1 ? items[0].Name : "Tape Files";
        _host.InsertTape(PortableTvcTapeFile.FromPrograms(name, items.Select(item => item.Program)));
        StatusText = items.Count == 1
            ? $"{items[0].Name} is in the tape deck. Type LOAD to read it"
            : $"{items.Count} programs are in the tape deck. Type LOAD to read the first";
    }

    public void Remove(IReadOnlyList<TapeProgramItem> items)
    {
        foreach (TapeProgramItem item in items)
        {
            Programs.Remove(item);
        }

        OnPropertyChanged(nameof(HasPrograms));
    }

    public void Move(TapeProgramItem item, int by)
    {
        int index = Programs.IndexOf(item);
        int target = Math.Clamp(index + by, 0, Programs.Count - 1);
        if (index >= 0 && target != index)
        {
            Programs.Move(index, target);
        }
    }
}

/// <summary>A program of the list. Its name can be changed before it is saved.</summary>
public sealed class TapeProgramItem(TapeProgram program, string source) : ViewModelBase
{
    public TapeProgram Program { get; private set; } = program;

    public string Name
    {
        get => Program.Name;
        set
        {
            string name = (value ?? string.Empty).Length > TapeProgram.MaxNameLength ? value![..TapeProgram.MaxNameLength] : value ?? string.Empty;
            if (name != Program.Name)
            {
                Program = Program with { Name = name };
                OnPropertyChanged();
            }
        }
    }

    public string Type => Program.TypeName;
    public string Length => $"{Program.Data.Length:N0}";
    public string AutoStart => Program.IsAutoStart ? "Yes" : "";
    public string CopyProtected => Program.IsCopyProtected ? "Yes" : "";
    public string Status => Program.HasChecksumError ? "Checksum error" : "OK";
    public bool HasChecksumError => Program.HasChecksumError;
    public string Source { get; } = source;

    public string Position => Source is "audio input" or "tape deck" || Program.Position > 0
        ? TimeSpan.FromSeconds(Program.Position).ToString(@"m\:ss")
        : "";
}
