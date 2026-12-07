using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Plugins;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class PluginCatalogTests
{
    private static string PluginPath
        => Path.Combine(AppContext.BaseDirectory, "ObjectViewer.TestPlugin.dll");

    [Fact]
    public async Task LoadFile_PluginFormatter_AppliesInSession()
    {
        var catalog = new PluginCatalog();
        catalog.LoadFile(PluginPath);

        Assert.Empty(catalog.Errors);
        var plugin = Assert.Single(catalog.Plugins);
        Assert.Equal("demo-plugin", plugin.Name);
        Assert.Equal("1.2.3", plugin.Version);
        Assert.Single(plugin.Formatters);
        Assert.Single(plugin.ViewProviders);

        var request = new InspectionRequest
        {
            RootName = "root",
            Value = 42,
            Options = InspectionOptions.SafeDefault,
        }.WithPlugins(catalog.Plugins);

        await using var session = InspectionSessionFactory.Start(request);

        Assert.Equal("PLUGIN-FORMATTED", session.Root!.Display.Text);

        var view = Viewers.ValueViewBuilder.Build(session.Root, plugin.ViewProviders);
        Assert.StartsWith("PLUGIN-VIEW", view!.Title);
    }

    [Fact]
    public void LoadFile_CorruptAssembly_RecordsErrorNeverThrows()
    {
        var junk = Path.Combine(Path.GetTempPath(), $"not-a-plugin-{Guid.NewGuid():N}.dll");
        File.WriteAllText(junk, "this is not a managed assembly");
        try
        {
            var catalog = new PluginCatalog();
            catalog.LoadFile(junk);

            Assert.Empty(catalog.Plugins);
            var error = Assert.Single(catalog.Errors);
            Assert.Equal(junk, error.Path);
        }
        finally
        {
            File.Delete(junk);
        }
    }

    [Fact]
    public void LoadFile_NonPluginAssembly_LoadsCleanContributesNothing()
    {
        var catalog = new PluginCatalog();
        catalog.LoadFile(Path.Combine(AppContext.BaseDirectory, "ObjectViewer.TestModels.dll"));

        Assert.Empty(catalog.Errors);
        Assert.Empty(catalog.Plugins);
    }

    [Fact]
    public void Discover_Directory_FindsPluginDll()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ov-plugins-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.Copy(PluginPath, Path.Combine(dir, "ObjectViewer.TestPlugin.dll"));

        var catalog = new PluginCatalog();
        catalog.Discover(dir);

        var plugin = Assert.Single(catalog.Plugins);
        Assert.Equal("demo-plugin", plugin.Name);
        // The loaded assembly stays file-locked until the collectible context is
        // GC-collected; no reliable synchronous cleanup — the temp dir is left behind.
    }

    [Fact]
    public void Discover_MissingDirectory_IsNoOp()
    {
        var catalog = new PluginCatalog();
        catalog.Discover(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}"));

        Assert.Empty(catalog.Plugins);
        Assert.Empty(catalog.Errors);
    }

    [Fact]
    public void WithPlugins_EmptyList_ReturnsRequestUnchanged()
    {
        var request = new InspectionRequest { RootName = "root", Value = new object() };
        Assert.Same(request, request.WithPlugins([]));
    }
}
