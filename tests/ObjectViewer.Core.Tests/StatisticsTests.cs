using ObjectViewer.Core.Graph;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class StatisticsTests
{
    [Fact]
    public async Task Refresh_RecordsReadAndRefreshCounts()
    {
        var order = new Order { Customer = new Customer { Name = "A" } };
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var customer = Viewer.Child(root, "Customer");
        await Viewer.Expand(session, customer);
        var name = Viewer.Child(customer, "Name");

        Assert.Equal(0, name.Stats.RefreshCount);

        await session.Explorer.RefreshAsync(name, RefreshScope.Node, CancellationToken.None);

        Assert.Equal(1, name.Stats.RefreshCount);
        Assert.Equal(1, name.Stats.ReadCount);
        Assert.True(name.Stats.MaxReadMs >= 0);
        Assert.Equal(0, name.Stats.ChangeCount);
    }

    [Fact]
    public async Task Refresh_ChangedValue_RecordsChange()
    {
        var order = new Order { Customer = new Customer { Name = "A" } };
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var customer = Viewer.Child(root, "Customer");
        await Viewer.Expand(session, customer);
        var name = Viewer.Child(customer, "Name");

        order.Customer.Name = "B";
        await session.Explorer.RefreshAsync(name, RefreshScope.Node, CancellationToken.None);

        Assert.Equal(1, name.Stats.ChangeCount);
        Assert.Equal(1, name.Stats.ReadCount);
    }

    [Fact]
    public async Task Refresh_ThrowingGetter_RecordsError()
    {
        await using var session = Viewer.Start(new Device());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var throwing = Viewer.Child(root, "ThrowingProp");
        Assert.NotNull(throwing.Error);

        await session.Explorer.RefreshAsync(throwing, RefreshScope.Node, CancellationToken.None);

        Assert.Equal(1, throwing.Stats.ErrorCount);
        Assert.Equal(1, throwing.Stats.ReadCount);
    }

    [Fact]
    public async Task Expand_RecordsChildrenLoadTiming()
    {
        var order = new Order { Customer = new Customer() };
        await using var session = Viewer.Start(order);
        var root = session.Root!;

        await Viewer.Expand(session, root);

        Assert.True(root.Stats.LastChildrenLoadMs >= 0);
        Assert.True(root.Stats.LastChildrenLoadCount > 0);
    }
}
