namespace YATECommon.Platform
{
  public delegate int HostAudioRenderCallback(short[] buffer, int sampleFrames);

  public interface IHostAudioOutput
  {
    int SampleRate { get; }
    int ChannelCount { get; }

    void Start(HostAudioRenderCallback renderCallback);
    void Stop();
  }
}
