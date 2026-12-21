using System.Buffers.Binary;
using System.Text;
using Xunit;
using YATE.Automation;
using YATE.Automation.Capture;

namespace YATE.Tests;

/// <summary>
/// MP4 recordings with each encoder there is: Windows' own on Windows, and ffmpeg when YATE_FFMPEG or the PATH has one.
/// The files are checked by reading their boxes.
/// </summary>
public sealed class VideoRecordingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("yate-video-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<VideoEncoderKind> Encoders()
    {
        var encoders = new TheoryData<VideoEncoderKind>();
        if (OperatingSystem.IsWindows())
        {
            encoders.Add(VideoEncoderKind.Windows);
        }

        if (FfmpegEncoder.Find() is not null)
        {
            encoders.Add(VideoEncoderKind.Ffmpeg);
        }

        return encoders;
    }

    [Theory]
    [MemberData(nameof(Encoders))]
    public void Two_seconds_of_the_machine_make_two_seconds_of_video_and_sound(VideoEncoderKind encoder)
    {
        using var machine = new TvcMachine();
        string path = Path.Combine(_folder, $"{encoder}.mp4");
        using (VideoRecorder video = VideoRecorder.Start(machine.Session, path, encoder))
        {
            machine.Session.RunFrames(100);
            video.Stop();
            Assert.InRange(video.Duration.TotalSeconds, 1.99, 2.03);
        }

        Mp4 mp4 = Mp4.Read(path);
        Assert.Equal(["soun", "vide"], mp4.Tracks.Select(track => track.Handler).Order());
        Mp4Track picture = mp4.Tracks.Single(track => track.Handler == "vide");
        Assert.Equal((VideoRecorder.Width, VideoRecorder.Height), (picture.Width, picture.Height));
        Assert.InRange(picture.Seconds, 1.9, 2.1);
        Assert.InRange(picture.Samples / picture.Seconds, 49.5, 50.5); // the machine's 49.7 frames a second
        Assert.InRange(mp4.Tracks.Single(track => track.Handler == "soun").Seconds, 1.9, 2.1);
        Assert.False(File.Exists(path + ".video.mp4") || File.Exists(path + ".audio.raw"), "no files left behind");
    }

    [Fact]
    public void The_picture_is_four_lines_a_line_in_video_colours()
    {
        const int width = 640;
        int[] pixels = new int[width * 288];
        Array.Fill(pixels, unchecked((int)0xff_ff_ff_ff));
        pixels.AsSpan(0, width).Fill(unchecked((int)0xff_00_00_00)); // a black first line
        var nv12 = new byte[VideoRecorder.Width * VideoRecorder.Height * 3 / 2];
        new VideoPicture(width, 288).ToNv12(pixels, nv12);

        Assert.All(Enumerable.Range(0, 4), line => Assert.Equal(16, nv12[line * VideoRecorder.Width + 100]));
        Assert.Equal(235, nv12[4 * VideoRecorder.Width + 100]);
        Assert.Equal(128, nv12[VideoRecorder.Width * VideoRecorder.Height + 100]); // no colour
    }

    [Fact]
    public void Without_an_encoder_it_says_what_to_install()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("Windows", VideoRecorder.DescribeEncoder(VideoEncoderKind.Automatic, ffmpeg: Path.Combine(_folder, "none")) +
                VideoRecorder.DescribeEncoder(VideoEncoderKind.Windows));
        }

        string? saved = Environment.GetEnvironmentVariable("PATH");
        string? variable = Environment.GetEnvironmentVariable("YATE_FFMPEG");
        try
        {
            Environment.SetEnvironmentVariable("PATH", _folder);
            Environment.SetEnvironmentVariable("YATE_FFMPEG", null);
            Assert.Contains("install it", VideoRecorder.DescribeEncoder(VideoEncoderKind.Ffmpeg));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
            Environment.SetEnvironmentVariable("YATE_FFMPEG", variable);
        }
    }

    private sealed record Mp4Track(string Handler, double Seconds, int Samples, int Width, int Height);

    /// <summary>The tracks of an MP4 file: moov, trak, mdia (mdhd, hdlr), minf, stbl (stsd, stsz).</summary>
    private sealed record Mp4(List<Mp4Track> Tracks)
    {
        public static Mp4 Read(string path)
        {
            byte[] file = File.ReadAllBytes(path);
            Assert.Equal("ftyp", Encoding.ASCII.GetString(file, 4, 4));
            var tracks = new List<Mp4Track>();
            foreach (Memory<byte> trak in Boxes(Find(file, "moov"), "trak"))
            {
                Memory<byte> mdia = Find(trak, "mdia");
                Span<byte> mdhd = Find(mdia, "mdhd").Span;
                bool isLong = mdhd[0] == 1;
                uint scale = BinaryPrimitives.ReadUInt32BigEndian(mdhd[(isLong ? 20 : 12)..]);
                double length = isLong ? BinaryPrimitives.ReadUInt64BigEndian(mdhd[24..]) : BinaryPrimitives.ReadUInt32BigEndian(mdhd[16..]);
                string handler = Encoding.ASCII.GetString(Find(mdia, "hdlr").Span.Slice(8, 4));
                Memory<byte> stbl = Find(Find(mdia, "minf"), "stbl");
                int samples = (int)BinaryPrimitives.ReadUInt32BigEndian(Find(stbl, "stsz").Span[8..]);
                Span<byte> entry = Find(stbl, "stsd").Span[8..];
                (int width, int height) = handler == "vide"
                    ? (BinaryPrimitives.ReadUInt16BigEndian(entry[32..]), BinaryPrimitives.ReadUInt16BigEndian(entry[34..]))
                    : (0, 0);
                tracks.Add(new Mp4Track(handler, length / scale, samples, width, height));
            }

            return new Mp4(tracks);
        }

        private static Memory<byte> Find(Memory<byte> data, string type) => Boxes(data, type).First();

        private static IEnumerable<Memory<byte>> Boxes(Memory<byte> data, string type)
        {
            for (int at = 0; at + 8 <= data.Length;)
            {
                long size = BinaryPrimitives.ReadUInt32BigEndian(data.Span[at..]);
                int header = 8;
                if (size == 1)
                {
                    size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.Span[(at + 8)..]);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = data.Length - at;
                }

                if (Encoding.ASCII.GetString(data.Span.Slice(at + 4, 4)) == type)
                {
                    yield return data.Slice(at + header, (int)size - header);
                }

                at += (int)size;
            }
        }
    }
}
