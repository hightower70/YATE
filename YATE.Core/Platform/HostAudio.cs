namespace YATE.Core.Platform;

public delegate void HostAudioRenderCallback(short[] buffer, int sampleFrames);

public interface IHostAudioOutput : IDisposable
{
    void Start(HostAudioRenderCallback callback);
    void Stop();
}
