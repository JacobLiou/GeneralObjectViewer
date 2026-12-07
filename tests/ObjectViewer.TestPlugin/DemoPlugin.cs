using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Metadata;
using ObjectViewer.Core.Plugins;
using ObjectViewer.TestModels;

namespace ObjectViewer.TestPlugin;

/// <summary>
/// Fixture plugin for catalog tests: contributes a formatter that rewrites the
/// display of <see cref="int"/> values (and <see cref="LinkedNode"/>, proving
/// the plugin context shares the host's TestModels assembly — otherwise the
/// runtimeType check would never match host-side instances).
/// </summary>
public sealed class DemoPlugin : IObjectViewerPlugin
{
    public string Name => "demo-plugin";

    public string Version => "1.2.3";

    public IEnumerable<IObjectValueFormatter> CreateFormatters()
        => [new IntMarkerFormatter()];
}

public sealed class IntMarkerFormatter : IObjectValueFormatter
{
    public const string MarkerText = "PLUGIN-FORMATTED";

    // Above every built-in formatter (Numeric is 100) so the plugin deterministically wins.
    public int Priority => 1000;

    public string Name => "demo-int-formatter";

    public bool CanFormat(Type? declaredType, Type? runtimeType, object? value)
        => runtimeType == typeof(int) || runtimeType == typeof(LinkedNode);

    public ValueDisplay Format(Type? declaredType, object? value, ValueFormattingContext context)
        => new(MarkerText, TypeNames.Get(value?.GetType()));
}
