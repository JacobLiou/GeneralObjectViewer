using System.Reflection;
using System.Runtime.Loader;
using ObjectViewer.Core.Adapters;
using ObjectViewer.Core.Editing;
using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Graph;

namespace ObjectViewer.Core.Plugins;

/// <summary>
/// Discovers plugin assemblies and loads each into its own collectible
/// <see cref="AssemblyLoadContext"/> (TODO 2.0 §1). Assemblies already loaded
/// by the host (ObjectViewer.Core and anything it pulls in) are shared with
/// the default context so plugin types implement the *same* contracts; all
/// other dependencies resolve from the plugin's own folder — that is the
/// isolation boundary.
/// <para>
/// Discovery is failure-isolated: corrupt assemblies, missing dependencies
/// and throwing plugin constructors/contribution factories land in
/// <see cref="Errors"/> and never abort the scan.
/// </para>
/// <para>
/// <see cref="Dispose"/> unloads the collectible contexts; actual collection
/// only happens once no session still references plugin-provided instances
/// (documented limitation of collectible unloading).
/// </para>
/// </summary>
public sealed class PluginCatalog : IDisposable
{
    private readonly List<PluginLoadContext> _contexts = [];
    private readonly List<LoadedPlugin> _plugins = [];
    private readonly List<PluginLoadError> _errors = [];

    /// <summary>Plugins loaded so far (name/version/contributions materialized).</summary>
    public IReadOnlyList<LoadedPlugin> Plugins => _plugins;

    /// <summary>Non-fatal load/contribution failures collected during discovery.</summary>
    public IReadOnlyList<PluginLoadError> Errors => _errors;

    /// <summary>Scans a directory for *.dll plugin assemblies; missing directory is a no-op.</summary>
    public void Discover(string pluginsDirectory)
    {
        ArgumentNullException.ThrowIfNull(pluginsDirectory);
        if (!Directory.Exists(pluginsDirectory))
            return;

        foreach (var path in Directory.EnumerateFiles(pluginsDirectory, "*.dll"))
            LoadFile(path);
    }

    /// <summary>Loads one assembly; each plugin type becomes a <see cref="LoadedPlugin"/>.</summary>
    public void LoadFile(string assemblyPath)
    {
        ArgumentNullException.ThrowIfNull(assemblyPath);

        PluginLoadContext context;
        Assembly assembly;
        try
        {
            context = new PluginLoadContext(assemblyPath);
            assembly = context.LoadFromAssemblyPath(assemblyPath);
        }
        catch (Exception ex)
        {
            _errors.Add(new PluginLoadError(assemblyPath, Describe(ex)));
            return;
        }

        _contexts.Add(context);

        Type[] pluginTypes;
        try
        {
            pluginTypes = assembly.GetExportedTypes()
                .Where(t => t is { IsAbstract: false, IsInterface: false }
                    && typeof(IObjectViewerPlugin).IsAssignableFrom(t))
                .ToArray();
        }
        catch (Exception ex)
        {
            _errors.Add(new PluginLoadError(assemblyPath, Describe(ex)));
            return;
        }

        foreach (var type in pluginTypes)
        {
            try
            {
                if (Activator.CreateInstance(type) is IObjectViewerPlugin plugin)
                    _plugins.Add(Materialize(plugin, assemblyPath));
            }
            catch (Exception ex)
            {
                _errors.Add(new PluginLoadError(assemblyPath, $"{type.FullName}: {Describe(ex)}"));
            }
        }
    }

    /// <summary>Eagerly materializes contributions so a throwing factory fails at load, not mid-session.</summary>
    private LoadedPlugin Materialize(IObjectViewerPlugin plugin, string path)
    {
        IReadOnlyList<T> Grab<T>(Func<IEnumerable<T>> factory)
        {
            try
            {
                return factory().ToArray();
            }
            catch (Exception ex)
            {
                _errors.Add(new PluginLoadError(path, $"{Name()}: {Describe(ex)}"));
                return [];
            }
        }

        string Name() => SafeString(() => plugin.Name) ?? Path.GetFileNameWithoutExtension(path);

        return new LoadedPlugin(
            Name(),
            SafeString(() => plugin.Version) ?? "0.0.0",
            path,
            Grab(plugin.CreateAdapters),
            Grab(plugin.CreateFormatters),
            Grab(plugin.CreateEditConverters),
            Grab(plugin.CreateViewProviders));
    }

    private static string? SafeString(Func<string> get)
    {
        try { return get(); } catch { return null; }
    }

    private static string Describe(Exception ex)
        => $"{ex.GetType().Name}: {ex.Message}";

    /// <summary>Drops plugin references and unloads the collectible contexts.</summary>
    public void Dispose()
    {
        _plugins.Clear();
        foreach (var context in _contexts)
            context.Unload();
        _contexts.Clear();
    }

    /// <summary>
    /// Per-plugin isolation context: assemblies already loaded in the default
    /// context are shared (preserves type identity for contracts and models);
    /// plugin-private dependencies resolve via the plugin's .deps.json / folder.
    /// </summary>
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string mainAssemblyPath)
            : base(isCollectible: true)
            => _resolver = new AssemblyDependencyResolver(mainAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is not null
                && Default.Assemblies.Any(a => a.GetName().Name == assemblyName.Name))
                return null; // host already loaded it — share for type identity

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is not null ? LoadFromAssemblyPath(path) : null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
        }
    }
}

/// <summary>Merges plugin contributions into an inspection request.</summary>
public static class PluginExtensions
{
    /// <summary>
    /// Returns <paramref name="request"/> with every loaded plugin's adapters,
    /// formatters and edit converters appended to the request's custom chains
    /// (session still merges them with the deterministic defaults).
    /// </summary>
    public static InspectionRequest WithPlugins(
        this InspectionRequest request,
        IEnumerable<LoadedPlugin> plugins)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plugins);

        var loaded = plugins as IReadOnlyList<LoadedPlugin> ?? plugins.ToArray();
        if (loaded.Count == 0)
            return request;

        return request with
        {
            CustomAdapters = Merge(request.CustomAdapters, loaded.SelectMany(p => p.Adapters)),
            CustomFormatters = Merge(request.CustomFormatters, loaded.SelectMany(p => p.Formatters)),
            CustomEditConverters = Merge(request.CustomEditConverters, loaded.SelectMany(p => p.EditConverters)),
        };
    }

    private static IReadOnlyList<T> Merge<T>(IReadOnlyList<T>? existing, IEnumerable<T> added)
        => (existing ?? []).Concat(added).ToArray();
}
