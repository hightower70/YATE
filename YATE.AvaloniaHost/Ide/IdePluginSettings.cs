using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using YATE.AvaloniaHost.Configuration;

namespace YATE.AvaloniaHost.Ide;

/// <summary>
/// Persists IDE tool plug-in settings (e.g. the sjasmplus path) as a small XML file next to the main
/// YATE config — the counterpart to the expansion settings, in a separate file. Keyed by plug-in id.
/// </summary>
public sealed class IdePluginSettings
{
    private static readonly Lazy<IdePluginSettings> LazyInstance = new(() => new IdePluginSettings(DefaultPath));

    private readonly string _path;
    private readonly Dictionary<string, Dictionary<string, string>> _byPlugin = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _activeIds = new();
    private bool _hasActiveSet;

    public IdePluginSettings(string path)
    {
        _path = path;
        Load();
    }

    public static IdePluginSettings Instance => LazyInstance.Value;

    public static string DefaultPath
    {
        get
        {
            string configFile = AvaloniaSettingsPathProvider.GetConfigFileName();
            string directory = Path.GetDirectoryName(configFile) ?? AppContext.BaseDirectory;
            return Path.Combine(directory, "IdePluginSettings.xml");
        }
    }

    /// <summary>Whether an active-plugin set has ever been saved. When false the host treats every
    /// discovered plug-in as active (first-run convenience); once the user configures the set it is honoured.</summary>
    public bool HasActiveSet => _hasActiveSet;

    /// <summary>The ids of the plug-ins the user has marked active.</summary>
    public IReadOnlyList<string> GetActivePluginIds() => _activeIds;

    /// <summary>Records the active-plugin set (call <see cref="Save"/> to persist).</summary>
    public void SetActivePluginIds(IEnumerable<string> ids)
    {
        _activeIds.Clear();
        _activeIds.AddRange(ids.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        _hasActiveSet = true;
    }

    /// <summary>All stored settings for a plug-in (empty if none).</summary>
    public IReadOnlyDictionary<string, string> GetAll(string pluginId) =>
        _byPlugin.TryGetValue(pluginId, out Dictionary<string, string>? values)
            ? values
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string Get(string pluginId, string key, string fallback = "") =>
        _byPlugin.TryGetValue(pluginId, out Dictionary<string, string>? values) &&
        values.TryGetValue(key, out string? value)
            ? value
            : fallback;

    public void Set(string pluginId, string key, string value)
    {
        if (!_byPlugin.TryGetValue(pluginId, out Dictionary<string, string>? values))
        {
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _byPlugin[pluginId] = values;
        }

        values[key] = value;
    }

    public void Save()
    {
        try
        {
            var document = new XDocument(
                new XElement("IdePlugins",
                    _hasActiveSet
                        ? new XElement("ActivePlugins",
                            _activeIds.Select(id => new XElement("Plugin", new XAttribute("id", id))))
                        : null,
                    _byPlugin.Select(plugin =>
                        new XElement("Plugin",
                            new XAttribute("id", plugin.Key),
                            plugin.Value.Select(kv =>
                                new XElement("Setting",
                                    new XAttribute("key", kv.Key),
                                    new XAttribute("value", kv.Value)))))));

            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            document.Save(_path);
        }
        catch
        {
            // Non-fatal: settings just won't persist this session.
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            XDocument document = XDocument.Load(_path);

            if (document.Root?.Element("ActivePlugins") is { } activeElement)
            {
                _hasActiveSet = true;
                foreach (XElement pluginElement in activeElement.Elements("Plugin"))
                {
                    if ((string?)pluginElement.Attribute("id") is { Length: > 0 } activeId)
                    {
                        _activeIds.Add(activeId);
                    }
                }
            }

            foreach (XElement plugin in document.Root?.Elements("Plugin") ?? Enumerable.Empty<XElement>())
            {
                if ((string?)plugin.Attribute("id") is not { Length: > 0 } id)
                {
                    continue;
                }

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (XElement setting in plugin.Elements("Setting"))
                {
                    if ((string?)setting.Attribute("key") is { Length: > 0 } key)
                    {
                        values[key] = (string?)setting.Attribute("value") ?? string.Empty;
                    }
                }

                _byPlugin[id] = values;
            }
        }
        catch
        {
            // Ignore a corrupt settings file; start fresh.
        }
    }
}
