using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Watch;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class WatchServiceTests
{
    private static Order NewOrder()
        => new()
        {
            Customer = new Customer { Name = "ACME", Address = new Address() },
            Items = [new OrderItem { ItemId = 1, Quantity = 1 }],
        };

    private static WatchTarget TargetOf(ObjectNode node)
        => new(node.Path.ToStablePath(), node.Path.ToDisplayPath(), node.Name);

    [Fact]
    public async Task Refresh_FirstObservationIsStableThenDetectsChange()
    {
        var order = NewOrder();
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var customer = Viewer.Child(root, "Customer");
        await Viewer.Expand(session, customer);
        var name = Viewer.Child(customer, "Name");

        var targets = new[] { TargetOf(name) };
        var service = new WatchService(session);

        var first = service.Refresh(targets);
        Assert.Single(first);
        Assert.Equal(WatchStatus.Stable, first[0].Status); // no baseline yet → first observation is Stable
        Assert.Contains("ACME", first[0].Value);
        Assert.Null(first[0].InvalidReason);

        order.Customer!.Name = "NEWCO";
        var second = service.Refresh(targets);
        Assert.Equal(WatchStatus.Changed, second[0].Status);
        Assert.Contains("NEWCO", second[0].Value);

        var third = service.Refresh(targets);
        Assert.Equal(WatchStatus.Stable, third[0].Status); // baseline updated → Stable again
    }

    [Fact]
    public async Task Refresh_InvalidPath_ExplainsReason()
    {
        var order = NewOrder();
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var items = Viewer.Child(root, "Items");
        await Viewer.Expand(session, items);
        var item0 = Viewer.Item(items, 0);
        await Viewer.Expand(session, item0);
        var quantity = Viewer.Child(item0, "Quantity");

        var targets = new[] { TargetOf(quantity) };
        var service = new WatchService(session);
        Assert.Equal(WatchStatus.Stable, service.Refresh(targets)[0].Status);

        order.Items.Clear();
        var after = service.Refresh(targets);

        Assert.Equal(WatchStatus.Invalid, after[0].Status);
        Assert.Null(after[0].Value);
        Assert.NotNull(after[0].InvalidReason);
        Assert.Contains("超出范围", after[0].InvalidReason);
    }

    [Fact]
    public async Task Refresh_SensitiveTarget_ShowsMaskNeverRawValue()
    {
        await using var session = Viewer.Start(new Credentials());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var password = Viewer.Child(root, "Password");

        var targets = new[] { TargetOf(password) };
        var entries = new WatchService(session).Refresh(targets);

        Assert.Single(entries);
        Assert.Equal(WatchStatus.Stable, entries[0].Status);
        Assert.True(entries[0].IsSensitive);
        Assert.Equal(ValueDisplay.MaskedText, entries[0].Value);
        Assert.DoesNotContain("P@ssw0rd", entries[0].Value ?? string.Empty);
    }

    [Fact]
    public async Task Refresh_MalformedStablePath_IsInvalidNotCrash()
    {
        await using var session = Viewer.Start(new Order());
        var targets = new[] { new WatchTarget("not-a-stable-path", "$.X", "X") };

        var entries = new WatchService(session).Refresh(targets);

        Assert.Single(entries);
        Assert.Equal(WatchStatus.Invalid, entries[0].Status);
        Assert.NotNull(entries[0].InvalidReason);
    }
}
