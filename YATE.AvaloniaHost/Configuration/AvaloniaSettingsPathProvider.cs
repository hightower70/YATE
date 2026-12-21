using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace YATE.AvaloniaHost.Configuration;

internal static class AvaloniaSettingsPathProvider
{
    private const string ApplicationName = "YATE";
    private const string SettingsFileValueName = "SettingsFile";

    public static string GetConfigFileName()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string? registryPath = GetWindowsRegistryConfigFileName();
            if (!string.IsNullOrWhiteSpace(registryPath))
            {
                return registryPath;
            }
        }

        string configDirectory = GetDefaultConfigDirectory();
        Directory.CreateDirectory(configDirectory);
        return Path.Combine(configDirectory, ApplicationName + ".config");
    }

    private static string GetDefaultConfigDirectory()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ApplicationName);
        }

        string? xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdgConfigHome))
        {
            return Path.Combine(xdgConfigHome, ApplicationName);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config",
            ApplicationName);
    }

    [SupportedOSPlatform("windows")]
    private static string? GetWindowsRegistryConfigFileName()
    {
        using RegistryKey? software = Registry.CurrentUser.OpenSubKey("Software");
        using RegistryKey? applicationKey = software?.OpenSubKey(ApplicationName);
        return applicationKey?.GetValue(SettingsFileValueName) as string;
    }
}
