using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace YATE.Automation.Capture;

/// <summary>
/// Encodes with an ffmpeg program, as FreeTVC does. The machine's pixels go to ffmpeg through a pipe, which scales them to
/// the video's size and encodes H.264 into a file beside the output; the sound goes into a raw file. At the end ffmpeg
/// joins both into the output with the sound as AAC, and the two files are removed. If ffmpeg fails its messages stay in
/// <c>output.ffmpeg.log</c>.
/// </summary>
internal sealed class FfmpegEncoder : IVideoEncoder
{
    private readonly string _program;
    private readonly string _path;
    private readonly string _videoFile;
    private readonly string _audioFile;
    private readonly string _logFile;
    private readonly int _sampleRate;
    private readonly Process _process;
    private readonly Stream _input;
    private readonly FileStream _audio;
    private readonly StreamWriter _log;
    private readonly byte[] _bytes;

    private FfmpegEncoder(string program, string path, int width, int height, int sampleRate, int frameSamples)
    {
        _program = program;
        _path = path;
        _videoFile = path + ".video.mp4";
        _audioFile = path + ".audio.raw";
        _logFile = path + ".ffmpeg.log";
        _sampleRate = sampleRate;
        FrameSamples = frameSamples;
        _bytes = new byte[width * height * 4];
        _log = new StreamWriter(_logFile) { AutoFlush = true };
        _audio = new FileStream(_audioFile, FileMode.Create, FileAccess.Write);
        string rate = $"{sampleRate}/{frameSamples}";
        _process = Run(
        [
            "-f", "rawvideo", "-pix_fmt", "bgra", "-video_size", $"{width}x{height}", "-framerate", rate, "-i", "-",
            "-vf", $"scale={VideoRecorder.Width}:{height}:flags=area,scale={VideoRecorder.Width}:{VideoRecorder.Height}:flags=neighbor:out_color_matrix=bt709:out_range=tv",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "16", "-pix_fmt", "yuv420p",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv", _videoFile
        ], pipe: true);
        _input = _process.StandardInput.BaseStream;
    }

    public int FrameSamples { get; }

    /// <summary>
    /// The ffmpeg to use: <paramref name="path"/>, the YATE_FFMPEG variable, <c>ffmpeg</c> beside YATE or in its
    /// <c>ffmpeg</c> folder, then the PATH; null if there is none.
    /// </summary>
    public static string? Find(string? path = null)
    {
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        List<string> places = [];
        if (!string.IsNullOrWhiteSpace(path))
        {
            places.Add(path);
        }

        if (Environment.GetEnvironmentVariable("YATE_FFMPEG") is { Length: > 0 } variable)
        {
            places.Add(variable);
        }

        places.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg", name));
        places.Add(Path.Combine(AppContext.BaseDirectory, name));
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            if (folder.Length > 0)
            {
                places.Add(Path.Combine(folder.Trim('"'), name));
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            places.AddRange(["/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg"]);
        }

        return places.FirstOrDefault(File.Exists);
    }

    public void WriteVideo(int[] pixels)
    {
        MemoryMarshal.AsBytes(pixels.AsSpan()).CopyTo(_bytes);
        try
        {
            _input.Write(_bytes);
        }
        catch (IOException ex)
        {
            throw new IOException($"ffmpeg stopped: {LastLines()}", ex);
        }
    }

    public void WriteAudio(short[] samples) => _audio.Write(MemoryMarshal.AsBytes(samples.AsSpan()));

    public void Finish()
    {
        _input.Close();
        _audio.Close();
        if (!Wait(_process))
        {
            throw new IOException($"ffmpeg failed: {LastLines()}");
        }

        using Process join = Run(
        [
            "-i", _videoFile, "-f", "s16le", "-ar", _sampleRate.ToString(CultureInfo.InvariantCulture), "-ac", "2", "-i", _audioFile,
            "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", _path
        ], pipe: false);
        if (!Wait(join))
        {
            throw new IOException($"ffmpeg failed: {LastLines()}");
        }

        _log.Dispose();
        File.Delete(_logFile);
    }

    public void Dispose()
    {
        _input.Dispose();
        _audio.Dispose();
        if (!_process.HasExited)
        {
            _process.Kill();
            _process.WaitForExit();
        }

        _process.Dispose();
        _log.Dispose();
        File.Delete(_videoFile);
        File.Delete(_audioFile);
    }

    private Process Run(IEnumerable<string> arguments, bool pipe)
    {
        var start = new ProcessStartInfo(_program)
        {
            RedirectStandardInput = pipe,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in (string[])["-hide_banner", "-loglevel", "error", "-nostdin", "-y"])
        {
            if (!(pipe && argument == "-nostdin"))
            {
                start.ArgumentList.Add(argument);
            }
        }

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = start };
        process.ErrorDataReceived += (_, e) => Log(e.Data);
        process.OutputDataReceived += (_, e) => Log(e.Data);
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            process.Dispose();
            throw new IOException($"Cannot start {_program}: {ex.Message}", ex);
        }

        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        return process;
    }

    private void Log(string? line)
    {
        if (line is not null)
        {
            lock (_log)
            {
                _log.WriteLine(line);
            }
        }
    }

    private static bool Wait(Process process)
    {
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    private string LastLines()
    {
        try
        {
            lock (_log)
            {
                _log.Flush();
            }

            using var reader = new StreamReader(new FileStream(_logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            string[] lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length == 0 ? "no message" : string.Join(" ", lines.TakeLast(3)) + $" (see {_logFile})";
        }
        catch (IOException)
        {
            return $"see {_logFile}";
        }
    }

    internal sealed class Factory(string program) : IVideoEncoderFactory
    {
        public string Name => $"ffmpeg ({program})";

        public IVideoEncoder Create(string path, int width, int height, int sampleRate, int frameSamples) =>
            new FfmpegEncoder(program, path, width, height, sampleRate, frameSamples);
    }
}
