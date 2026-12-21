using System;
using YATE.Drivers;
using YATECommon.Platform;

namespace YATE.Platform
{
  internal sealed class WaveOutAudioOutput : IHostAudioOutput, IDisposable
  {
    private readonly int m_audio_out_device;
    private readonly int m_buffer_count;
    private readonly int m_buffer_sample_length;
    private WaveOut m_wave_out;

    public WaveOutAudioOutput(int in_audio_out_device, int in_sample_rate, int in_channel_count, int in_buffer_count, int in_buffer_sample_length)
    {
      m_audio_out_device = in_audio_out_device;
      SampleRate = in_sample_rate;
      ChannelCount = in_channel_count;
      m_buffer_count = in_buffer_count;
      m_buffer_sample_length = in_buffer_sample_length;
    }

    public int SampleRate { get; private set; }

    public int ChannelCount { get; private set; }

    public void Start(HostAudioRenderCallback in_render_callback)
    {
      Stop();

      m_wave_out = new WaveOut();
      m_wave_out.OnSampleRequest = in_buffer =>
      {
        in_render_callback?.Invoke(in_buffer, in_buffer.Length / ChannelCount);
      };

      m_wave_out.ChannelCount = ChannelCount;
      m_wave_out.SampleRate = SampleRate;
      m_wave_out.BufferCount = m_buffer_count;
      m_wave_out.BufferLength = m_buffer_sample_length;

      m_wave_out.Open(GetWaveOutDeviceId(m_audio_out_device));
      m_wave_out.Start();
    }

    public void Stop()
    {
      if (m_wave_out != null)
      {
        m_wave_out.Stop();
        m_wave_out.Dispose();
        m_wave_out = null;
      }
    }

    public void Dispose()
    {
      Stop();
    }

    private static int GetWaveOutDeviceId(int in_audio_out_device)
    {
      if (in_audio_out_device == 0)
        return WaveNative.WAVE_MAPPER;

      return in_audio_out_device - 1;
    }
  }
}
