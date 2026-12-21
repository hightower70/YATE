using Microsoft.Win32;

namespace YATECommon.Settings
{
  public class WindowsSettingsPathProvider : ISettingsPathProvider
  {
    private const string SettingsFileValueName = "SettingsFile";

    private readonly DefaultSettingsPathProvider m_fallback_provider;
    private readonly string m_application_name;

    public WindowsSettingsPathProvider()
      : this(DefaultSettingsPathProvider.GetDefaultApplicationName())
    {
    }

    public WindowsSettingsPathProvider(string in_application_name)
    {
      m_application_name = in_application_name;
      m_fallback_provider = new DefaultSettingsPathProvider(in_application_name);
    }

    public string GetConfigFileName()
    {
      using (RegistryKey software = Registry.CurrentUser.OpenSubKey("Software"))
      {
        if (software != null)
        {
          using (RegistryKey application_key = software.OpenSubKey(m_application_name))
          {
            if (application_key != null && application_key.GetValue(SettingsFileValueName) != null)
            {
              return application_key.GetValue(SettingsFileValueName).ToString();
            }
          }
        }
      }

      return m_fallback_provider.GetConfigFileName();
    }
  }
}
