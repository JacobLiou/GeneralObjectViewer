using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ObjectViewer.Core.Graph;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class NotifyRefreshTests
{
    private static InspectionOptions AutoRefreshOptions
        => Viewer.Invariant(o => o with { AutoRefreshOnNotify = true });

    private static async Task<IReadOnlyList<ExternalChange>> NextBatchAsync(
        InspectionSession session, Action trigger)
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<ExternalChange>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.ExternalChangesDetected += Handler;
        trigger();
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(tcs.Task, completed); // event must arrive
        return await tcs.Task;

        void Handler(object? _, ExternalChangesEventArgs e)
            => tcs.TrySetResult(e.Changes);
    }

    [Fact]
    public async Task Inpc_PropertyChanged_RaisesBatchWithMemberName()
    {
        var machine = new NotifyMachine { Name = "a" };
        await using var session = Viewer.Start(machine, options: AutoRefreshOptions);
        await Viewer.Expand(session, session.Root!);

        var changes = await NextBatchAsync(session, () => machine.Name = "b");

        var change = Assert.Single(changes);
        Assert.Same(session.Root, change.Node);
        Assert.Equal(["Name"], change.MemberNames);
        Assert.False(change.CollectionChanged);
    }

    [Fact]
    public async Task Inpc_NullPropertyName_MeansAllMembers()
    {
        var machine = new NotifyMachine();
        await using var session = Viewer.Start(machine, options: AutoRefreshOptions);
        await Viewer.Expand(session, session.Root!);

        var changes = await NextBatchAsync(session, machine.RaiseAllMembersChanged);

        var change = Assert.Single(changes);
        Assert.Null(change.MemberNames);
    }

    [Fact]
    public async Task Inpc_BurstWithinWindow_MergesIntoSingleBatch()
    {
        var machine = new NotifyMachine();
        await using var session = Viewer.Start(machine, options: AutoRefreshOptions);
        await Viewer.Expand(session, session.Root!);

        var changes = await NextBatchAsync(session, () =>
        {
            machine.Name = "x";
            machine.Count = 7;
        });

        var change = Assert.Single(changes);
        Assert.Equal(2, change.MemberNames!.Count);
        Assert.Contains("Name", change.MemberNames);
        Assert.Contains("Count", change.MemberNames);
    }

    [Fact]
    public async Task Incc_CollectionChanged_FlagsCollectionChange()
    {
        var holder = new NotifyHolder { Items = ["seed"] };
        await using var session = Viewer.Start(holder, options: AutoRefreshOptions);
        var root = await Viewer.Expand(session, session.Root!);
        var itemsNode = Viewer.Child(root, "Items");
        await Viewer.Expand(session, itemsNode);

        var changes = await NextBatchAsync(session, () => holder.Items.Add("new"));

        var change = Assert.Single(changes);
        Assert.Same(itemsNode, change.Node);
        Assert.True(change.CollectionChanged);
    }

    [Fact]
    public async Task OptionOff_NoEventFires()
    {
        var machine = new NotifyMachine();
        await using var session = Viewer.Start(machine); // AutoRefreshOnNotify = false
        await Viewer.Expand(session, session.Root!);

        var fired = false;
        session.ExternalChangesDetected += (_, _) => fired = true;
        machine.Name = "b";
        await Task.Delay(300);

        Assert.False(fired);
    }

    [Fact]
    public async Task ReplacedInstance_ResubscribesToNewValue()
    {
        var holder = new NotifyHolder { Machine = new NotifyMachine { Name = "old" } };
        await using var session = Viewer.Start(holder, options: AutoRefreshOptions);
        var root = await Viewer.Expand(session, session.Root!);
        var oldMachine = holder.Machine;

        holder.Machine = new NotifyMachine { Name = "new" };
        await session.Explorer.RefreshAsync(root, RefreshScope.Subtree, CancellationToken.None);

        // Old instance is detached: its events must not surface.
        var fired = 0;
        session.ExternalChangesDetected += (_, _) => fired++;
        oldMachine!.Name = "stale";
        await Task.Delay(300);
        Assert.Equal(0, fired);

        var changes = await NextBatchAsync(session, () => holder.Machine.Name = "live");
        var machineNode = Viewer.Child(root, "Machine");
        var change = Assert.Single(changes);
        Assert.Same(machineNode, change.Node);
    }

    [Fact]
    public async Task SessionDispose_UnsubscribesSources()
    {
        var machine = new NotifyMachine();
        var session = Viewer.Start(machine, options: AutoRefreshOptions);
        await Viewer.Expand(session, session.Root!);
        var fired = false;
        session.ExternalChangesDetected += (_, _) => fired = true;

        await session.DisposeAsync();
        machine.Name = "b";
        await Task.Delay(300);

        Assert.False(fired);
    }

    [Fact]
    public async Task InvalidatedSubtree_UntracksChildSubscriptions()
    {
        var holder = new NotifyHolder { Machine = new NotifyMachine { Name = "a" } };
        await using var session = Viewer.Start(holder, options: AutoRefreshOptions);
        var root = await Viewer.Expand(session, session.Root!);
        var machineNode = Viewer.Child(root, "Machine");
        await Viewer.Expand(session, machineNode);
        var machine = holder.Machine!;

        // Invalidating the root drops the whole loaded subtree — the machine node's
        // subscription must be released with it.
        await session.Explorer.RefreshAsync(root, RefreshScope.Node, CancellationToken.None);
        Assert.Equal(NodeLoadState.NotLoaded, root.LoadState);

        var fired = false;
        session.ExternalChangesDetected += (_, _) => fired = true;
        machine.Name = "orphaned";
        await Task.Delay(300);
        Assert.False(fired);
    }
}

public sealed class NotifyMachine : INotifyPropertyChanged
{
    private string? _name;
    private int _count;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? Name
    {
        get => _name;
        set { _name = value; OnChanged(); }
    }

    public int Count
    {
        get => _count;
        set { _count = value; OnChanged(); }
    }

    public void RaiseAllMembersChanged() => OnChanged(null);

    private void OnChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class NotifyHolder
{
    public NotifyMachine? Machine { get; set; }
    public ObservableCollection<string> Items { get; set; } = [];
}
