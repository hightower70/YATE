using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using YATECommon.Platform;

namespace YATE.Platform
{
  internal sealed class WpfVideoSink : IHostVideoSink
  {
    private readonly Image m_image;
    private WriteableBitmap m_image_source;
    private Int32Rect m_refresh_rect;

    public WpfVideoSink(Image in_image)
    {
      m_image = in_image ?? throw new ArgumentNullException(nameof(in_image));
    }

    public void PresentFrame(HostVideoFrame in_frame)
    {
      if (in_frame == null || in_frame.PixelData == null)
        return;

      if (m_image.Dispatcher.CheckAccess())
      {
        PresentFrameOnUiThread(in_frame);
      }
      else
      {
        m_image.Dispatcher.BeginInvoke(new Action(() => PresentFrameOnUiThread(in_frame)));
      }
    }

    private void PresentFrameOnUiThread(HostVideoFrame in_frame)
    {
      if (in_frame.PixelFormat != HostVideoPixelFormat.Bgr32)
        throw new NotSupportedException("Unsupported video pixel format: " + in_frame.PixelFormat);

      if (m_image_source == null || in_frame.Width != m_image_source.PixelWidth || in_frame.Height != m_image_source.PixelHeight)
      {
        m_refresh_rect = new Int32Rect(0, 0, in_frame.Width, in_frame.Height);
        m_image_source = new WriteableBitmap(in_frame.Width, in_frame.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
        m_image.Width = in_frame.Width;
        m_image.Height = in_frame.Height;
        m_image.Source = m_image_source;
      }

      m_image_source.WritePixels(m_refresh_rect, in_frame.PixelData, in_frame.Stride, 0);
    }
  }
}
