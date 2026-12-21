using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Ide;

/// <summary>
/// Discovers IDE tool plug-ins (<see cref="IYateToolPlugin"/>) from the <c>Plugins</c> folder next to the
/// executable — the counterpart to <c>AvaloniaExpansionPluginCatalog</c> for the emulator expansions.
/// Plug-in DLLs are copied there as <c>&lt;name&gt;.plugin.dll</c> by the host build.
/// </summary>
public sealed class YateIdePluginCatalog
{
    private readonly string _pluginDirectory;

    public YateIdePluginCatalog(string pluginDirectory) => _pluginDirectory = pluginDirectory;

    public static string DefaultPluginDirectory => Path.Combine(AppContext.BaseDirectory, "Plugins");

    public IReadOnlyList<IdePluginDescriptor> Discover()
    {
        if (!Directory.Exists(_pluginDirectory))
        {
            return Array.Empty<IdePluginDescriptor>();
        }

        List<IdePluginDescriptor> plugins = new();
        foreach (string fileName in Directory.EnumerateFiles(_pluginDirectory, "*.dll"))
        {
            DiscoverFromAssembly(fileName, plugins);
        }

        return plugins
            .GroupBy(plugin => plugin.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(plugin => plugin.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void DiscoverFromAssembly(string fileName, List<IdePluginDescriptor> plugins)
    {
        try
        {
            Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(fileName));
            foreach (Type type in assembly.GetTypes())
            {
                if (!type.IsClass || type.IsAbstract || !typeof(IYateToolPlugin).IsAssignableFrom(type))
                {
                    continue;
                }

                if (Activator.CreateInstance(type) is IYateToolPlugin plugin)
                {
                    plugins.Add(new IdePluginDescriptor(
                        plugin.Id, plugin.DisplayName, plugin.Version, plugin.Categories,
                        Path.GetFullPath(fileName), plugin));
                }
            }
        }
        catch
        {
            // Ignore DLLs that fail to load or contain no valid plug-in.
        }
    }
}

/// <summary>Metadata about a discovered IDE plug-in (the counterpart to
/// <c>AvaloniaExpansionPluginDescriptor</c>). Carries the live plug-in instance for activation.</summary>
public sealed record IdePluginDescriptor(
    string Id,
    string DisplayName,
    string Version,
    PluginCategory Categories,
    string AssemblyPath,
    IYateToolPlugin Plugin)
{
    public bool IsCompiler => Categories.HasFlag(PluginCategory.Compiler);

    public override string ToString() => DisplayName;
}
