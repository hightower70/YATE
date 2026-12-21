using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using YATECommon.Files;

namespace YATE.Emulator.Files
{
  internal class TapeWavFile
  {


    private WavFile m_wav_file;
    private int m_sample_pos;



    public TapeWavFile()
    {
      m_wav_file = null;
      m_sample_pos = 0;
    }

    public string FileName { get; set; }

    public int SampleRate { get { return 44100; } }

    public void Rewind()
    {
      m_sample_pos = 0;
    }

    public void Close()
    {
      if(m_wav_file != null)
      {
        m_wav_file.Dispose();
        m_wav_file = null;
      }
    }


    /// <summary>
    /// Reads sample from the wav file
    /// </summary>
    /// <returns></returns>
    public int ReadSample()
    {
      short left, right;
      int sample = 0;

      // open wav file if it is not opened
      if (m_wav_file == null)
      {
        m_wav_file = new WavFile();
        m_wav_file.OpenInput(FileName);

        for(int i=0;i<m_sample_pos && i < m_wav_file.SampleCount; i++)
        {
          m_wav_file.ReadSample(out left, out right);
          sample = IIRFilter((left + right) / 2);
        }
      }

      // read sample
      if (m_wav_file != null && m_sample_pos < m_wav_file.SampleCount)
      {
        m_wav_file.ReadSample(out left, out right);
        //sample = IIRFilter((left + right) / 2);
        sample = (left + right) / 2;
        m_sample_pos++;
      }
      else
      {
        sample = 0;
      }

       return sample;
    }

    #region · Wav filter ·

    private const int NCoef = 4;
    private const int DCgain = 128;

    private long[] y = new long[NCoef + 1];
    private int[] x = new int[NCoef + 1]; //input samples

    private short[] ACoef = new short[NCoef + 1] { 10231, 0, -20462, 0, 10231 };
    private short[] BCoef = new short[NCoef + 1] { 4096, -14300, 19145, -11666, 2737 };

    private int IIRFilter(int NewSample)
    {
      int n;

      //shift the old samples
      for (n = NCoef; n > 0; n--)
      {
        x[n] = x[n - 1];
        y[n] = y[n - 1];
      }

      //Calculate the new output
      x[0] = NewSample;
      y[0] = (long)ACoef[0] * x[0];
      for (n = 1; n <= NCoef; n++)
        y[0] += (long)ACoef[n] * x[n] - BCoef[n] * y[n];

      y[0] /= BCoef[0];

      return (int)(y[0] / DCgain);
    }

    #endregion
  }
}
