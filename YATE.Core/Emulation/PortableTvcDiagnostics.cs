using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public sealed class PortableTvcDiagnostics : IPortableTvcState
{
    public ulong TotalInstructions { get; internal set; }
    public ulong TotalInterruptRequests { get; internal set; }
    public ulong TotalAcceptedInterrupts { get; internal set; }
    public ulong TotalFrames { get; internal set; }
    public ulong LastFrameTStates { get; internal set; }
    public ulong LastFrameInstructions { get; internal set; }
    public ulong LastFrameInterruptRequests { get; internal set; }
    public ulong LastFrameAcceptedInterrupts { get; internal set; }
    public uint RenderedFrameCount { get; internal set; }
    public ulong TotalAudioSampleFrames { get; internal set; }
    public int LastFrameAudioSampleFrames { get; internal set; }

    public void SyncState(StateArchive archive)
    {
        TotalInstructions = archive.Sync(TotalInstructions);
        TotalInterruptRequests = archive.Sync(TotalInterruptRequests);
        TotalAcceptedInterrupts = archive.Sync(TotalAcceptedInterrupts);
        TotalFrames = archive.Sync(TotalFrames);
        LastFrameTStates = archive.Sync(LastFrameTStates);
        LastFrameInstructions = archive.Sync(LastFrameInstructions);
        LastFrameInterruptRequests = archive.Sync(LastFrameInterruptRequests);
        LastFrameAcceptedInterrupts = archive.Sync(LastFrameAcceptedInterrupts);
        RenderedFrameCount = archive.Sync(RenderedFrameCount);
        TotalAudioSampleFrames = archive.Sync(TotalAudioSampleFrames);
        LastFrameAudioSampleFrames = archive.Sync(LastFrameAudioSampleFrames);
    }

    internal void Reset()
    {
        TotalInstructions = 0;
        TotalInterruptRequests = 0;
        TotalAcceptedInterrupts = 0;
        TotalFrames = 0;
        LastFrameTStates = 0;
        LastFrameInstructions = 0;
        LastFrameInterruptRequests = 0;
        LastFrameAcceptedInterrupts = 0;
        RenderedFrameCount = 0;
        TotalAudioSampleFrames = 0;
        LastFrameAudioSampleFrames = 0;
    }
}

public readonly struct PortableTvcFrameResult
{
    public PortableTvcFrameResult(HostVideoFrame videoFrame, ulong elapsedTStates, ulong executedInstructions)
    {
        VideoFrame = videoFrame;
        ElapsedTStates = elapsedTStates;
        ExecutedInstructions = executedInstructions;
    }

    public HostVideoFrame VideoFrame { get; }
    public ulong ElapsedTStates { get; }
    public ulong ExecutedInstructions { get; }
}
