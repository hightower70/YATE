using System;

namespace YATE.AvaloniaHost.Platform;

internal sealed class AudioSampleQueue
{
    private readonly object _sync = new();
    private readonly short[] _samples;
    private readonly short[] _lastSamples;
    private int _readIndex;
    private int _writeIndex;
    private int _sampleCount;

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

            if (requestedSamples < destination.Length)
            {
                Array.Clear(destination, requestedSamples, destination.Length - requestedSamples);
            }
        }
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
