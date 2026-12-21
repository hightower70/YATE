using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using YATE.AvaloniaExpansion;

namespace YATE.AvaloniaHost.Setup;

public sealed class AvaloniaExpansionPluginCatalog
{
    private readonly string _expansionDirectory;

    public AvaloniaExpansionPluginCatalog(string expansionDirectory)
    {
        _expansionDirectory = expansionDirectory;
    }

    public static string DefaultExpansionDirectory => Path.Combine(AppContext.BaseDirectory, "Expansions");

    public IReadOnlyList<AvaloniaExpansionPluginDescriptor> Discover()
    {
        if (!Directory.Exists(_expansionDirectory))
        {
            return Array.Empty<AvaloniaExpansionPluginDescriptor>();
        }

        List<AvaloniaExpansionPluginDescriptor> plugins = new();
        foreach (string fileName in Directory.EnumerateFiles(_expansionDirectory, "*.dll"))
        {
            DiscoverFromAssembly(fileName, plugins);
        }

        return plugins
            .GroupBy(plugin => plugin.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(plugin => plugin.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void DiscoverFromAssembly(string fileName, List<AvaloniaExpansionPluginDescriptor> plugins)
    {
        try
        {
            Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(fileName));
            foreach (Type type in assembly.GetTypes())
            {
                if (!type.IsClass || type.IsAbstract || !typeof(IAvaloniaTvcExpansionPlugin).IsAssignableFrom(type))
                {
                    continue;
                }

                if (Activator.CreateInstance(type) is IAvaloniaTvcExpansionPlugin plugin)
                {
                    plugins.Add(new AvaloniaExpansionPluginDescriptor(
                        plugin.Id,
                        plugin.DisplayName,
                        plugin.Version,
                        plugin.Kind,
                        -1,
                        fileName,
                        plugin));
                }
            }
        }
        catch
        {
        }
    }
}

public sealed record AvaloniaExpansionPluginDescriptor(
    string Id,
    string DisplayName,
    string Version,
    AvaloniaTvcExpansionKind Kind,
    int SlotIndex,
    string AssemblyPath,
    IAvaloniaTvcExpansionPlugin Plugin)
{
    public bool IsCard => Kind == AvaloniaTvcExpansionKind.Card;
    public bool IsCartridge => Kind == AvaloniaTvcExpansionKind.Cartridge;
    public bool IsHardware => Kind == AvaloniaTvcExpansionKind.Hardware;

    public override string ToString()
    {
        return DisplayName;
    }
}
