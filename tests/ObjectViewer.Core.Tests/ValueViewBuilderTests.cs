using ObjectViewer.Core.Viewers;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class ValueViewBuilderTests
{
    [Fact]
    public async Task Build_JsonString_FormatsIndented()
    {
        await using var session = Viewer.Start("{\"a\":1,\"b\":[1,2]}");
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Json, view.Kind);
        Assert.Contains("\"a\": 1", view.Body);
        Assert.True(view.ShowsBody);
        Assert.False(view.ShowsEnumMembers);
    }

    [Fact]
    public async Task Build_XmlString_FormatsXml()
    {
        await using var session = Viewer.Start("<root><child attr=\"v\"/></root>");
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Xml, view.Kind);
        Assert.Contains("<child", view.Body);
    }

    [Fact]
    public async Task Build_BrokenJsonFallsBackToText()
    {
        await using var session = Viewer.Start("{broken json");
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Text, view.Kind);
        Assert.Equal("{broken json", view.Body);
    }

    [Fact]
    public async Task Build_PlainString_IsTextWithMetadata()
    {
        await using var session = Viewer.Start("hello world");
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Text, view.Kind);
        Assert.Equal("hello world", view.Body);
        Assert.Contains(view.Fields!, f => f.Name == "运行时类型" && f.Value == "string");
    }

    [Fact]
    public async Task Build_ByteArray_RendersHexDump()
    {
        var bytes = SampleData.CreateBytes(48);
        await using var session = Viewer.Start(bytes);
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Hex, view.Kind);
        Assert.Contains("00000000", view.Body);
        Assert.Contains("00000010", view.Body); // second row offset
        Assert.Contains(bytes[0].ToString("X2"), view.Body);
        Assert.Contains("|", view.Body); // ascii column
        Assert.DoesNotContain("已截断", view.Body);
    }

    [Fact]
    public async Task Build_HugeByteArray_TruncatesDump()
    {
        var bytes = SampleData.CreateBytes(ValueViewBuilder.MaxHexBytes + 128);
        await using var session = Viewer.Start(bytes);
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Hex, view.Kind);
        Assert.Contains("已截断", view.Body);
    }

    [Fact]
    public async Task Build_PngBytes_IsImageView()
    {
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        await using var session = Viewer.Start(pngHeader);
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Image, view.Kind);
        Assert.True(view.ShowsImage);
        Assert.Same(pngHeader, view.ImageBytes);
    }

    [Fact]
    public async Task Build_EnumValue_ListsMembersWithCurrent()
    {
        await using var session = Viewer.Start(BarkVolume.Loud);
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Enum, view.Kind);
        Assert.Equal(4, view.EnumMembers!.Count);
        Assert.Equal("Loud", view.EnumMembers.Single(m => m.IsCurrent).Name);
        Assert.Equal(2, view.EnumMembers.Single(m => m.Name == "Loud").Value);
    }

    [Fact]
    public async Task Build_Exception_ListsFieldsAndStack()
    {
        var exception = new InvalidOperationException("boom", new IOException("disk gone"));
        await using var session = Viewer.Start(exception);
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Exception, view.Kind);
        Assert.Contains(view.Fields!, f => f.Name == "Message" && f.Value == "boom");
        Assert.Contains(view.Fields!, f => f.Name == "内部异常" && f.Value.Contains("disk gone"));
        Assert.NotNull(view.Body); // unthrown exception → "(无堆栈信息)"
    }

    [Fact]
    public async Task Build_Task_ReportsStatus()
    {
        await using var session = Viewer.Start(Task.FromResult(42));
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Task, view.Kind);
        Assert.Contains(view.Fields!, f => f.Name == "Status" && f.Value == "RanToCompletion");
        Assert.Contains(view.Fields!, f => f.Name == "IsCompletedSuccessfully" && f.Value == "True");
    }

    [Fact]
    public async Task Build_CancellationToken_ReportsState()
    {
        await using var session = Viewer.Start(new CancellationToken(canceled: true));
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.CancellationToken, view.Kind);
        Assert.Contains(view.Fields!, f => f.Name == "IsCancellationRequested" && f.Value == "True");
    }

    [Fact]
    public async Task Build_SensitiveMember_NeverReleasesRawValue()
    {
        await using var session = Viewer.Start(new Credentials());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var password = Viewer.Child(root, "Password");
        Assert.True(password.IsSensitive);

        var view = ValueViewBuilder.Build(password);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Text, view.Kind);
        Assert.DoesNotContain("P@ssw0rd", view.Body);
        Assert.Contains("掩码", view.Body);
    }

    [Fact]
    public async Task Build_ComplexObject_FallsBackToGenericView()
    {
        await using var session = Viewer.Start(new Order());
        var view = ValueViewBuilder.Build(session.Root!);

        Assert.NotNull(view);
        Assert.Equal(ValueViewKind.Text, view.Kind);
        Assert.Contains(view.Fields!, f => f.Name == "运行时类型" && f.Value.Contains("Order"));
        Assert.Contains(view.Fields!, f => f.Name == "稳定路径");
    }

    // ---------- Custom view providers (TODO 2.0 §2) ----------

    private sealed class StubProvider(int priority, Func<Core.Graph.ObjectNode, ValueView?> create) : IValueViewProvider
    {
        public int Priority => priority;
        public string Name => "stub-" + priority;
        public ValueView? TryCreateView(Core.Graph.ObjectNode node) => create(node);
    }

    private static ValueView MarkerView(string marker)
        => new(ValueViewKind.Text, marker, "provider body", null, null, null);

    [Fact]
    public async Task Build_ProviderSuppliesView_ProviderWins()
    {
        await using var session = Viewer.Start("{\"a\":1}");
        var providers = new IValueViewProvider[] { new StubProvider(50, _ => MarkerView("CUSTOM")) };

        var view = ValueViewBuilder.Build(session.Root!, providers);

        Assert.NotNull(view);
        Assert.Equal("CUSTOM", view.Title);
        Assert.Equal("provider body", view.Body);
    }

    [Fact]
    public async Task Build_ProviderReturnsNull_FallsToNextThenBuiltIn()
    {
        await using var session = Viewer.Start("{\"a\":1}");
        var providers = new IValueViewProvider[]
        {
            new StubProvider(200, _ => null),           // declines
            new StubProvider(100, _ => MarkerView("P100")), // wins over built-in
        };

        var view = ValueViewBuilder.Build(session.Root!, providers);

        Assert.Equal("P100", view!.Title);
    }

    [Fact]
    public async Task Build_ThrowingProvider_IsolatedFallsToBuiltIn()
    {
        await using var session = Viewer.Start("{\"a\":1}");
        var providers = new IValueViewProvider[] { new StubProvider(500, _ => throw new InvalidOperationException("boom")) };

        var view = ValueViewBuilder.Build(session.Root!, providers);

        Assert.Equal(ValueViewKind.Json, view!.Kind); // built-in result, provider failure isolated
    }

    [Fact]
    public async Task Build_SensitiveNode_ProvidersAreNeverConsulted()
    {
        await using var session = Viewer.Start(new Credentials());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var password = Viewer.Child(root, "Password");

        var touched = false;
        var providers = new IValueViewProvider[]
        {
            new StubProvider(1000, _ =>
            {
                touched = true;
                return MarkerView("LEAKED");
            }),
        };

        var view = ValueViewBuilder.Build(password, providers);

        Assert.False(touched); // mask boundary: providers cannot see sensitive nodes (NFR-023)
        Assert.NotNull(view);
        Assert.Contains("掩码", view.Body);
        Assert.DoesNotContain("LEAKED", view.Title + view.Body);
    }
}
