using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

public sealed class PortableExpansionAudioMixer : IPortableTvcState
{
    public delegate void RenderAudioHandler(int[] stereoBuffer, int startSampleIndex, int endSampleIndex);

    private sealed class Channel
    {
        public Channel(int id, RenderAudioHandler renderAudio, ulong absoluteSample)
        {
            Id = id;
            RenderAudio = renderAudio;
            RenderedUntilAbsoluteSample = absoluteSample;
        }

        public int Id { get; }
        public RenderAudioHandler RenderAudio { get; }
        public ulong RenderedUntilAbsoluteSample { get; set; }
    }

    private readonly List<Channel> _channels = new();
    private readonly short[] _targetFrameSamples;
    private readonly int[] _scratchBuffer;
    private readonly int _sampleRate;
    private int _nextChannelId;
    private ulong _frameStartAbsoluteSample;
    private int _availableFrameSamples;

    public PortableExpansionAudioMixer(int sampleRate, short[] targetFrameSamples)
    {
        _sampleRate = sampleRate;
        _targetFrameSamples = targetFrameSamples;
        _scratchBuffer = new int[targetFrameSamples.Length];
    }

    public void BeginFrame(ulong frameStartAbsoluteSample)
    {
        _frameStartAbsoluteSample = frameStartAbsoluteSample;
        _availableFrameSamples = 0;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _frameStartAbsoluteSample);
        archive.Sync(ref _availableFrameSamples);
        foreach (Channel channel in _channels)
        {
            channel.RenderedUntilAbsoluteSample = archive.Sync(channel.RenderedUntilAbsoluteSample);
        }
    }

    public int OpenChannel(RenderAudioHandler renderAudio, ulong cpuTicks)
    {
        int id = _nextChannelId++;
        _channels.Add(new Channel(id, renderAudio, CpuTicksToSample(cpuTicks)));
        return id;
    }

    public void CloseChannel(int channelId)
    {
        int index = _channels.FindIndex(channel => channel.Id == channelId);
        if (index >= 0)
        {
            _channels.RemoveAt(index);
        }
    }

    public void SetAvailableFrameSamples(int sampleFrames)
    {
        _availableFrameSamples = sampleFrames;
    }

    public void AdvanceChannel(int channelId, ulong cpuTicks)
    {
        Channel channel = _channels.FirstOrDefault(channel => channel.Id == channelId);
        if (channel is not null)
        {
            AdvanceChannel(channel, CpuTicksToSample(cpuTicks));
        }
    }

    public void AdvanceAll(ulong cpuTicks)
    {
        ulong targetSample = CpuTicksToSample(cpuTicks);
        foreach (Channel channel in _channels)
        {
            AdvanceChannel(channel, targetSample);
        }
    }

    private void AdvanceChannel(Channel channel, ulong targetAbsoluteSample)
    {
        if (targetAbsoluteSample <= channel.RenderedUntilAbsoluteSample)
        {
            // The emulation clock only advances during a run, so a target that is *behind* the
            // channel's rendered position means the machine clock was reset after the channel was
            // opened (a cold/warm restart zeroes Cpu.TotalTState). The channel was opened with the
            // pre-reset (large) t-state, leaving RenderedUntilAbsoluteSample ahead of the new
            // timeline; without this resync the guard above would block every future render and the
            // channel would stay silent until the clock climbed back past the stale value. Equal
            // positions just mean the channel is already up to date.
            if (targetAbsoluteSample < channel.RenderedUntilAbsoluteSample)
            {
                channel.RenderedUntilAbsoluteSample = targetAbsoluteSample;
            }

            return;
        }

        ulong startAbsoluteSample = channel.RenderedUntilAbsoluteSample;
        ulong endAbsoluteSample = targetAbsoluteSample;
        channel.RenderedUntilAbsoluteSample = targetAbsoluteSample;

        ulong frameEndAbsoluteSample = _frameStartAbsoluteSample + (ulong)_availableFrameSamples;
        if (endAbsoluteSample <= _frameStartAbsoluteSample || startAbsoluteSample >= frameEndAbsoluteSample)
        {
            return;
        }

        ulong clippedStart = Math.Max(startAbsoluteSample, _frameStartAbsoluteSample);
        ulong clippedEnd = Math.Min(endAbsoluteSample, frameEndAbsoluteSample);
        int sampleCount = (int)(clippedEnd - clippedStart);
        if (sampleCount <= 0)
        {
            return;
        }

        Array.Clear(_scratchBuffer, 0, sampleCount * 2);
        channel.RenderAudio(_scratchBuffer, 0, sampleCount);

        int targetOffset = (int)(clippedStart - _frameStartAbsoluteSample) * 2;
        for (int i = 0; i < sampleCount * 2; i++)
        {
            _targetFrameSamples[targetOffset + i] = ClampToInt16(_targetFrameSamples[targetOffset + i] + _scratchBuffer[i]);
        }
    }

    private ulong CpuTicksToSample(ulong cpuTicks)
    {
        return cpuTicks * (ulong)_sampleRate / PortableTvcCore.CpuClock;
    }

    private static short ClampToInt16(int sample)
    {
        if (sample > short.MaxValue)
        {
            return short.MaxValue;
        }

        if (sample < short.MinValue)
        {
            return short.MinValue;
        }

        return (short)sample;
    }
}
