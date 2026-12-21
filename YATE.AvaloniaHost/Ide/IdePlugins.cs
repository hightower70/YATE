using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using YATE.Ide.Contracts;

namespace YATE.AvaloniaHost.Ide;

/// <summary>
/// Process-wide IDE plug-in manager and service locator — the counterpart to the emulator's expansion
/// manager. Discovers every plug-in in the <c>Plugins</c> folder (the <em>available</em> catalog), tracks
/// which are <em>active</em> (loaded/connected), and answers service-location queries (languages, project
/// types, and — at build time — which active plug-in provides a compiler). Active plug-ins are chosen the
/// same way as expansions: the user's saved set, or every discovered plug-in on first run.
/// </summary>
public sealed class IdePlugins
{
    private static readonly Lazy<IdePlugins> LazyInstance = new(() => new IdePlugins());

    private readonly IReadOnlyList<IdePluginDescriptor> _available;
    private readonly HashSet<string> _activated = new(StringComparer.OrdinalIgnoreCase);
    private IYateIdeHostServices? _host;

    private IdePlugins()
    {
        _available = new YateIdePluginCatalog(YateIdePluginCatalog.DefaultPluginDirectory).Discover();
    }

    public static IdePlugins Instance => LazyInstance.Value;

    /// <summary>Every plug-in discovered in the Plugins folder (the catalog shown in the config page).</summary>
    public IReadOnlyList<IdePluginDescriptor> AvailablePlugins => _available;

    /// <summary>The ids of the active plug-ins: the user's saved set, or all discovered on first run.</summary>
    public IReadOnlyList<string> ActivePluginIds =>
        IdePluginSettings.Instance.HasActiveSet
            ? IdePluginSettings.Instance.GetActivePluginIds()
            : _available.Select(descriptor => descriptor.Id).ToList();

    /// <summary>The descriptors of the active (loaded/connected) plug-ins.</summary>
    public IEnumerable<IdePluginDescriptor> ActiveDescriptors
    {
        get
        {
            var ids = new HashSet<string>(ActivePluginIds, StringComparer.OrdinalIgnoreCase);
            return _available.Where(descriptor => ids.Contains(descriptor.Id));
        }
    }

    /// <summary>The active plug-in instances.</summary>
    public IEnumerable<IYateToolPlugin> ActivePlugins => ActiveDescriptors.Select(descriptor => descriptor.Plugin);

    /// <summary>Back-compat alias: the plug-ins in effect (i.e. the active ones).</summary>
    public IEnumerable<IYateToolPlugin> Plugins => ActivePlugins;

    /// <summary>
    /// Connects the active plug-ins to the host (calls <see cref="IYateToolPlugin.Activate"/> once each).
    /// Called by the host at startup. Idempotent: a plug-in already activated is skipped.
    /// </summary>
    public void Initialize(IYateIdeHostServices host)
    {
        _host = host;
        foreach (IdePluginDescriptor descriptor in ActiveDescriptors)
        {
            Activate(descriptor);
        }
    }

    private void Activate(IdePluginDescriptor descriptor)
    {
        if (_host is null || !_activated.Add(descriptor.Id))
        {
            return;
        }

        try
        {
            descriptor.Plugin.Activate(_host);
        }
        catch
        {
            // A plug-in that fails to activate must not take the host down.
        }
    }

    /// <summary>Persists a new active-plugin set. Applied on the next start (like expansions).</summary>
    public void SetActivePlugins(IEnumerable<string> ids)
    {
        IdePluginSettings.Instance.SetActivePluginIds(ids);
        IdePluginSettings.Instance.Save();
    }

    // --- Service location (over the ACTIVE plug-ins) ------------------------------------------------

    public IEnumerable<ILanguage> Languages => ActivePlugins.SelectMany(plugin => plugin.Languages);

    public IEnumerable<IProjectType> ProjectTypes => ActivePlugins.SelectMany(plugin => plugin.ProjectTypes);

    /// <summary>The first active language owning the given file extension (including the dot), or <c>null</c>.</summary>
    public ILanguage? FindLanguageForExtension(string extension)
    {
        if (string.IsNullOrEmpty(extension))
        {
            return null;
        }

        return Languages.FirstOrDefault(language =>
            language.FileExtensions.Any(ext => string.Equals(ext, extension, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The active project type with the given id, or <c>null</c>.</summary>
    public IProjectType? FindProjectType(string id) =>
        ProjectTypes.FirstOrDefault(type => string.Equals(type.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The active plug-in that contributes the given project type, or <c>null</c>.</summary>
    public IYateToolPlugin? FindPluginForProjectType(string projectTypeId) =>
        ActivePlugins.FirstOrDefault(plugin =>
            plugin.ProjectTypes.Any(type => string.Equals(type.Id, projectTypeId, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Resolves the compiler (project type) for a build. Returns <c>false</c> with a user-facing
    /// <paramref name="error"/> when the required plug-in is not loaded — naming exactly which plug-in to
    /// add (no silent fallback to a different assembler, per the pinned-id rule).
    /// </summary>
    public bool TryResolveProjectType(string projectTypeId, [NotNullWhen(true)] out IProjectType? projectType, [NotNullWhen(false)] out string? error)
    {
        projectType = FindProjectType(projectTypeId);
        if (projectType is not null)
        {
            error = null;
            return true;
        }

        IdePluginDescriptor? owner = _available.FirstOrDefault(descriptor =>
            descriptor.Plugin.ProjectTypes.Any(type =>
                string.Equals(type.Id, projectTypeId, StringComparison.OrdinalIgnoreCase)));

        error = owner is not null
            ? $"This project needs the '{owner.DisplayName}' plug-in, which is not loaded. " +
              "Add it in Config ▸ Plug-in Configuration and restart YATE."
            : $"No installed plug-in provides project type '{projectTypeId}'.";
        return false;
    }
}
