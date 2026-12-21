using System.Diagnostics;
using YATE.Core.Emulation;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

public sealed class SessionTests
{
    [Fact]
    public void Starting_skips_the_logo_and_then_runs_in_real_time()
    {
        using var session = new EmulatorSession { FastBootEnabled = true };
        using var firstFrame = new ManualResetEventSlim();
        int frames = 0;
        session.FrameReady += _ =>
        {
            Interlocked.Increment(ref frames);
            firstFrame.Set();
        };
        session.ColdReset();
        Assert.True(session.IsFastBootPending);

        session.Start();
        Assert.True(firstFrame.Wait(TimeSpan.FromSeconds(30)));
        Assert.False(session.IsFastBootPending);
        int before = Volatile.Read(ref frames);
        var watch = Stopwatch.StartNew();
        Thread.Sleep(1000);
        double framesPerSecond = (Volatile.Read(ref frames) - before) / watch.Elapsed.TotalSeconds;
        session.Stop();

        Assert.InRange(framesPerSecond, 35, 55);
        Assert.True(session.Core.IsInstructionBoundary);
        int stopped = frames;
        Thread.Sleep(100);
        Assert.Equal(stopped, frames);
    }

    [Fact]
    public void The_sound_device_sets_the_pace_and_is_stopped()
    {
        var audio = new FakeAudio();
        using var session = new EmulatorSession();
        session.SetAudioOutput(audio);
        session.Start();
        Assert.True(audio.Started.Wait(TimeSpan.FromSeconds(30)));
        Thread.Sleep(300);
        ulong paused = session.Core.TotalTStates;
        Thread.Sleep(200);
        Assert.Equal(paused, session.Core.TotalTStates); // nobody takes samples, so the machine waits

        audio.Take(PortableTvcSound.DefaultSampleRate / 10);
        Thread.Sleep(200);
        Assert.True(session.Core.TotalTStates > paused);
        session.Stop();
        Assert.True(audio.Stopped);
    }

    [Fact]
    public void A_broken_sound_device_does_not_stop_the_machine()
    {
        using var session = new EmulatorSession();
        using var failed = new ManualResetEventSlim();
        session.AudioFailed += _ => failed.Set();
        session.SetAudioOutput(new FakeAudio { Fails = true });
        session.Start();
        Assert.True(failed.Wait(TimeSpan.FromSeconds(30)));
        ulong before = session.Core.TotalTStates;
        Thread.Sleep(300);
        session.Stop();
        Assert.True(session.Core.TotalTStates > before);
    }

    [Fact]
    public void Typed_keys_are_timed_in_frames()
    {
        using var session = new EmulatorSession { FastBootEnabled = true };
        session.ColdReset();
        session.CompleteFastBoot();
        session.TypeKeys(HostKey.P, HostKey.R, HostKey.I, HostKey.N, HostKey.T, HostKey.D7, HostKey.Return);
        for (int i = 0; i < 80; i++)
        {
            session.RunFrame();
        }

        ReadOnlySpan<byte> screen = session.Core.Memory.Snapshot().Span.Slice(0x0100, 64 * 24);
        Assert.True(screen.IndexOf(" 7 "u8) >= 0, System.Text.Encoding.Latin1.GetString(screen));
    }

    [Fact]
    public void Stepping_gives_up_a_pending_fast_boot()
    {
        using var session = new EmulatorSession { FastBootEnabled = true };
        session.ColdReset();
        session.StepInstruction();
        Assert.False(session.IsFastBootPending);
        Assert.True(session.Core.Video.RenderingEnabled);
        Assert.InRange(session.Core.TotalTStates, 1ul, 30ul);
    }

    private sealed class FakeAudio : IHostAudioOutput
    {
        private HostAudioRenderCallback? _callback;

        public bool Fails { get; init; }
        public bool Stopped { get; private set; }
        public ManualResetEventSlim Started { get; } = new();

        public void Start(HostAudioRenderCallback callback)
        {
            if (Fails)
            {
                throw new InvalidOperationException("No sound device.");
            }

            _callback = callback;
            Started.Set();
        }

        public void Take(int sampleFrames) =>
            _callback!(new short[sampleFrames * EmulatorSession.AudioChannelCount], sampleFrames);

        public void Stop() => Stopped = true;
        public void Dispose() => Stop();
    }
}
