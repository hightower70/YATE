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

    /// <summary>The file of the <c>--config</c> option, or null.</summary>
    public static string? ChosenFile { get; private set; }

    /// <summary>Why the file of the option could not be used, or null.</summary>
    public static string? ChosenFileError { get; private set; }

    /// <summary>Call it once, before the settings are used.</summary>
    public static void Choose(string[] args)
    {
        try
        {
            ChosenFile = SettingsFileOption.GetFile(args, GetConfigFileName());
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ChosenFileError = exception.Message;
        }
    }

    public static string GetConfigFileName()
    {
        if (ChosenFile is not null)
        {
            return ChosenFile;
        }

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
