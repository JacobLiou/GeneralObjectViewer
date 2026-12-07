using ObjectViewer.Core.Adapters;
using ObjectViewer.Core.Editing;
using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Viewers;

namespace ObjectViewer.Core.Plugins;

/// <summary>
/// Plugin contract (TODO 2.0 §1). A plugin assembly exports public,
/// non-abstract classes implementing this interface with a parameterless
/// constructor; the catalog instantiates them and eagerly materializes their
/// contributions (adapters / formatters / edit converters) into a session's
/// <see cref="Graph.InspectionRequest.CustomAdapters"/> chain.
/// </summary>
public interface IObjectViewerPlugin
{
    string Name { get; }

    string Version { get; }

    IEnumerable<IObjectAdapter> CreateAdapters() => Enumerable.Empty<IObjectAdapter>();

    IEnumerable<IObjectValueFormatter> CreateFormatters() => Enumerable.Empty<IObjectValueFormatter>();

    IEnumerable<IEditValueConverter> CreateEditConverters() => Enumerable.Empty<IEditValueConverter>();

    /// <summary>Custom value views for the specialized viewer (TODO 2.0 §2).</summary>
    IEnumerable<IValueViewProvider> CreateViewProviders() => Enumerable.Empty<IValueViewProvider>();
}

/// <summary>A successfully loaded plugin with its eagerly materialized contributions.</summary>
public sealed record LoadedPlugin(
    string Name,
    string Version,
    string AssemblyPath,
    IReadOnlyList<IObjectAdapter> Adapters,
    IReadOnlyList<IObjectValueFormatter> Formatters,
    IReadOnlyList<IEditValueConverter> EditConverters,
    IReadOnlyList<IValueViewProvider> ViewProviders);

/// <summary>One plugin load/contribution failure; discovery never throws on bad input.</summary>
public sealed record PluginLoadError(string Path, string Error);
