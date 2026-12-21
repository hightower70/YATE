using System;
using System.IO;
using System.Reflection;

namespace YATECommon.Settings
{
  public class DefaultSettingsPathProvider : ISettingsPathProvider
  {
    private readonly string m_application_name;

    public DefaultSettingsPathProvider()
      : this(GetDefaultApplicationName())
    {
    }

    public DefaultSettingsPathProvider(string in_application_name)
    {
      m_application_name = in_application_name;
    }

    public string GetConfigFileName()
    {
      string application_directory = GetApplicationDataPath(m_application_name);
      return Path.Combine(application_directory, m_application_name + ".config");
    }

    public static string GetDefaultApplicationName()
    {
      Assembly entry_assembly = Assembly.GetEntryAssembly();
      string location = entry_assembly != null ? entry_assembly.Location : Assembly.GetExecutingAssembly().Location;
      return Path.GetFileNameWithoutExtension(location);
    }

    protected static string GetApplicationDataPath(string in_application_name)
    {
      string user_directory = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
      string application_data_path = Path.Combine(user_directory, in_application_name);

      if (!Directory.Exists(application_data_path))
      {
        Directory.CreateDirectory(application_data_path);
      }

      return application_data_path;
    }
  }
}
