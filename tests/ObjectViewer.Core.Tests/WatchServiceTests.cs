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

    [Fact]
    public async Task Refresh_ChangeCountAndLastChanged_TrackTransitions()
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

        var first = service.Refresh(targets)[0];
        Assert.Equal(0, first.ChangeCount);
        Assert.Null(first.LastChangedUtc);

        order.Customer!.Name = "NEWCO";
        var changed = service.Refresh(targets)[0];
        Assert.Equal(1, changed.ChangeCount);
        Assert.NotNull(changed.LastChangedUtc);

        var stable = service.Refresh(targets)[0]; // same value: count holds
        Assert.Equal(WatchStatus.Stable, stable.Status);
        Assert.Equal(1, stable.ChangeCount);
        Assert.Equal(changed.LastChangedUtc, stable.LastChangedUtc);

        order.Customer!.Name = "THIRD";
        var again = service.Refresh(targets)[0];
        Assert.Equal(2, again.ChangeCount);
    }

    [Fact]
    public async Task GetHistory_RecordsMaskedSamples_RespectsCapacity()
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

        Assert.Empty(service.GetHistory(targets[0].StablePath)); // nothing before first refresh

        order.Customer!.Name = "V0";
        service.Refresh(targets);
        order.Customer!.Name = "V1";
        service.Refresh(targets);
        order.Customer!.Name = "V2";
        service.Refresh(targets);

        var history = service.GetHistory(targets[0].StablePath);
        Assert.Equal(3, history.Count);
        Assert.True(history[0].TimestampUtc <= history[2].TimestampUtc);
        Assert.Contains("V0", history[0].Value);
        Assert.Contains("V2", history[2].Value);

        for (var i = 0; i < WatchService.HistoryCapacity + 5; i++)
            service.Refresh(targets);
        Assert.Equal(WatchService.HistoryCapacity, service.GetHistory(targets[0].StablePath).Count);

        // Invalid paths add no samples but keep prior history for trend display.
        order.Customer = null;
        service.Refresh(targets);
        Assert.Equal(WatchService.HistoryCapacity, service.GetHistory(targets[0].StablePath).Count);
    }

    [Fact]
    public async Task GetHistory_SensitiveTarget_StoresMaskNeverRawValue()
    {
        await using var session = Viewer.Start(new Credentials());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var password = Viewer.Child(root, "Password");

        var target = TargetOf(password);
        var service = new WatchService(session);
        service.Refresh([target]);
        service.Refresh([target]);

        var history = service.GetHistory(target.StablePath);
        Assert.Equal(2, history.Count);
        Assert.All(history, s => Assert.Equal(ValueDisplay.MaskedText, s.Value));
    }

    [Fact]
    public void WatchListJson_RoundTrip_SkipsBadEntries()
    {
        var targets = new[]
        {
            new WatchTarget("$.Customer.Name", "Customer.Name", "Name"),
            new WatchTarget("$.Items[0].Quantity", "Items[0].Quantity", "Quantity"),
        };

        var json = WatchListJson.Serialize(targets);
        var restored = WatchListJson.Deserialize(json);

        Assert.NotNull(restored);
        Assert.Equal(2, restored.Count);
        Assert.Equal("$.Items[0].Quantity", restored[1].StablePath);
        Assert.Equal("Quantity", restored[1].Name);
    }

    [Fact]
    public void WatchListJson_InvalidPayload_ReturnsNull()
    {
        Assert.Null(WatchListJson.Deserialize("not json"));
        Assert.Null(WatchListJson.Deserialize("   "));
        Assert.Empty(WatchListJson.Deserialize("[{\"StablePath\":\"\"}]")!);
    }

    [Fact]
    public void WatchListJson_RoundTrip_PreservesThreshold()
    {
        var targets = new[]
        {
            new WatchTarget("$.Items[0].Quantity", "Items[0].Quantity", "Quantity", Threshold: 100, AlertBelow: true),
        };

        var restored = WatchListJson.Deserialize(WatchListJson.Serialize(targets));

        Assert.NotNull(restored);
        var target = Assert.Single(restored);
        Assert.Equal(100, target.Threshold);
        Assert.True(target.AlertBelow);
    }

    [Fact]
    public async Task Refresh_ThresholdAbove_AlertsOnlyWhenExceeded()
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

        var target = TargetOf(quantity) with { Threshold = 100 };
        var service = new WatchService(session);

        var first = service.Refresh([target]);
        Assert.False(first[0].IsAlert);
        Assert.Equal(">100", first[0].ThresholdSpec);

        order.Items[0].Quantity = 250;
        var second = service.Refresh([target]);
        Assert.True(second[0].IsAlert);
        Assert.Contains("250", second[0].AlertText!);
        Assert.Contains("> 阈值 100", second[0].AlertText!);
    }

    [Fact]
    public async Task Refresh_ThresholdBelow_AlertsOnlyWhenDropped()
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

        var target = TargetOf(quantity) with { Threshold = 0, AlertBelow = true };
        var service = new WatchService(session);

        var first = service.Refresh([target]);
        Assert.False(first[0].IsAlert);
        Assert.Equal("<0", first[0].ThresholdSpec);

        order.Items[0].Quantity = -5;
        var second = service.Refresh([target]);
        Assert.True(second[0].IsAlert);
        Assert.Contains("< 阈值 0", second[0].AlertText!);
    }

    [Fact]
    public async Task Refresh_Threshold_NonNumericOrMasked_NeverAlerts()
    {
        var order = NewOrder();
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var customer = Viewer.Child(root, "Customer");
        await Viewer.Expand(session, customer);
        var name = Viewer.Child(customer, "Name");

        await using var credentials = Viewer.Start(new Credentials());
        var credRoot = credentials.Root!;
        await Viewer.Expand(credentials, credRoot);
        var password = Viewer.Child(credRoot, "Password");

        var service = new WatchService(session);
        var credService = new WatchService(credentials);

        var text = service.Refresh([TargetOf(name) with { Threshold = 1 }]);
        Assert.False(text[0].IsAlert); // "ACME" is not numeric

        var masked = credService.Refresh([TargetOf(password) with { Threshold = 1 }]);
        Assert.False(masked[0].IsAlert); // mask text never parses → masked targets can't alert
    }

    [Fact]
    public async Task Refresh_InvalidTarget_KeepsSpecButNeverAlerts()
    {
        await using var session = Viewer.Start(new Order());
        var target = new WatchTarget("not-a-path", "X", "X", Threshold: 5);
        var service = new WatchService(session);

        var entries = service.Refresh([target]);

        Assert.Equal(WatchStatus.Invalid, entries[0].Status);
        Assert.Equal(">5", entries[0].ThresholdSpec);
        Assert.False(entries[0].IsAlert);
    }

    [Theory]
    [InlineData(">100", 100.0, false)]
    [InlineData("<50", 50.0, true)]
    [InlineData("10", 10.0, false)]
    [InlineData("  >  2.5 ", 2.5, false)]
    [InlineData("", null, false)]
    [InlineData(null, null, false)]
    public void TryParseThresholdSpec_ParsesDirectionAndValue(string? spec, double? expected, bool below)
    {
        Assert.True(WatchService.TryParseThresholdSpec(spec, out var threshold, out var alertBelow));
        Assert.Equal(expected, threshold);
        Assert.Equal(below, alertBelow);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData(">")]
    [InlineData(">1x")]
    public void TryParseThresholdSpec_RejectsBadInput(string? spec)
        => Assert.False(WatchService.TryParseThresholdSpec(spec, out _, out _));
}
