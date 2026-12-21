using System;

namespace YATE.Core.Platform;

public sealed class AudioSampleQueue
{
    private readonly object _sync = new();
    private readonly short[] _samples;
    private readonly short[] _lastSamples;
    private int _readIndex;
    private int _writeIndex;
    private int _sampleCount;
    private float _volume = 1;
    private float _playedVolume = 1;

    public AudioSampleQueue(int capacitySampleFrames, int channelCount)
    {
        ChannelCount = channelCount;
        _samples = new short[capacitySampleFrames * channelCount];
        _lastSamples = new short[channelCount];
    }

    public int ChannelCount { get; }
    public int BufferedSampleFrames
    {
        get
        {
            lock (_sync)
            {
                return _sampleCount / ChannelCount;
            }
        }
    }

    /// <summary>1 leaves the samples as they are. It acts on what is played, so there is no delay.</summary>
    public float Volume
    {
        get
        {
            lock (_sync)
            {
                return _volume;
            }
        }
        set
        {
            lock (_sync)
            {
                _volume = value;
            }
        }
    }

    public ulong UnderrunCount { get; private set; }
    public ulong DroppedSampleFrames { get; private set; }

    public void Clear()
    {
        lock (_sync)
        {
            _readIndex = 0;
            _writeIndex = 0;
            _sampleCount = 0;
            Array.Clear(_lastSamples);
            UnderrunCount = 0;
            DroppedSampleFrames = 0;
        }
    }

    public void Enqueue(ReadOnlySpan<short> samples)
    {
        lock (_sync)
        {
            int alignedSampleCount = samples.Length - samples.Length % ChannelCount;
            EnsureFreeSpace(alignedSampleCount);

            for (int i = 0; i < alignedSampleCount; i++)
            {
                _samples[_writeIndex] = samples[i];
                _writeIndex = (_writeIndex + 1) % _samples.Length;
            }

            _sampleCount += alignedSampleCount;
        }
    }

    public void Dequeue(short[] destination, int sampleFrames)
    {
        int requestedSamples = Math.Min(destination.Length, sampleFrames * ChannelCount);

        lock (_sync)
        {
            int copiedSamples = 0;
            while (copiedSamples < requestedSamples && _sampleCount > 0)
            {
                short sample = _samples[_readIndex];
                int channelIndex = copiedSamples % ChannelCount;
                destination[copiedSamples++] = sample;
                _lastSamples[channelIndex] = sample;
                _readIndex = (_readIndex + 1) % _samples.Length;
                _sampleCount--;
            }

            if (copiedSamples < requestedSamples)
            {
                while (copiedSamples < requestedSamples)
                {
                    destination[copiedSamples] = _lastSamples[copiedSamples % ChannelCount];
                    copiedSamples++;
                }

                UnderrunCount++;
            }

            ApplyVolume(destination.AsSpan(0, requestedSamples));

            if (requestedSamples < destination.Length)
            {
                Array.Clear(destination, requestedSamples, destination.Length - requestedSamples);
            }
        }
    }

    /// <summary>A new volume is reached at the end of the samples, because a jump would click.</summary>
    private void ApplyVolume(Span<short> samples)
    {
        if (_volume == 1 && _playedVolume == 1)
        {
            return;
        }

        float step = (_volume - _playedVolume) * ChannelCount / Math.Max(samples.Length, 1);
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)Math.Clamp(samples[i] * (_playedVolume + step * (i / ChannelCount + 1)), short.MinValue, short.MaxValue);
        }

        _playedVolume = _volume;
    }

    private void EnsureFreeSpace(int requiredSamples)
    {
        int overflowSamples = _sampleCount + requiredSamples - _samples.Length;
        if (overflowSamples <= 0)
        {
            return;
        }

        int alignedOverflowSamples = overflowSamples + (ChannelCount - overflowSamples % ChannelCount) % ChannelCount;
        _readIndex = (_readIndex + alignedOverflowSamples) % _samples.Length;
        _sampleCount -= alignedOverflowSamples;
        DroppedSampleFrames += (ulong)(alignedOverflowSamples / ChannelCount);
    }
}
