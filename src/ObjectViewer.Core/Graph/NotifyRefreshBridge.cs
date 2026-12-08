using System.Collections.Specialized;
using System.ComponentModel;

namespace ObjectViewer.Core.Graph;

/// <summary>
/// One external change detected on a subscribed object (FR-103). The bridge never
/// mutates nodes itself — hosts decide when/how to refresh (e.g. the WPF layer
/// marshals onto the dispatcher and replays through the normal refresh pipeline).
/// </summary>
public sealed class ExternalChange
{
    /// <summary>The node whose <see cref="ObjectNode.RawValue"/> raised the event.</summary>
    public required ObjectNode Node { get; init; }

    /// <summary>
    /// Changed member names within the window; null means "all members changed"
    /// (INPC convention for a null/empty PropertyName).
    /// </summary>
    public IReadOnlyList<string>? MemberNames { get; init; }

    /// <summary>True when the source raised INotifyCollectionChanged for this node.</summary>
    public bool CollectionChanged { get; init; }
}

public sealed class ExternalChangesEventArgs(IReadOnlyList<ExternalChange> changes) : EventArgs
{
    public IReadOnlyList<ExternalChange> Changes { get; } = changes;
}

/// <summary>
/// Session-owned subscription bridge (FR-103): subscribes INotifyPropertyChanged /
/// INotifyCollectionChanged on node values, translates events into
/// <see cref="ExternalChange"/> batches and emits them via
/// <see cref="Changed"/> after a short debounce. Lifetime is bound to the session —
/// disposal unsubscribes every source so observed objects are never leaked.
/// </summary>
internal sealed class NotifyRefreshBridge : IDisposable
{
    private static readonly TimeSpan DebounceWindow = TimeSpan.FromMilliseconds(80);

    private readonly InspectionSession _session;
    private readonly object _gate = new();
    private readonly Dictionary<object, Entry> _sources = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, object?> _nodeSource = [];
    private readonly Dictionary<long, WeakReference<ObjectNode>> _nodes = [];
    private readonly Dictionary<long, HashSet<string>> _pendingMembers = [];
    private readonly HashSet<long> _pendingAllMembers = [];
    private readonly HashSet<long> _pendingCollections = [];
    private int _drainScheduled;
    private bool _disposed;

    private sealed class Entry
    {
        public INotifyPropertyChanged? Inpc;
        public PropertyChangedEventHandler? InpcHandler;
        public INotifyCollectionChanged? Incc;
        public NotifyCollectionChangedEventHandler? InccHandler;
        public readonly List<long> NodeIds = [];
    }

    public NotifyRefreshBridge(InspectionSession session)
        => _session = session;

    public event EventHandler<ExternalChangesEventArgs>? Changed;

    /// <summary>
    /// Aligns the node's subscription with its current <see cref="ObjectNode.RawValue"/>:
    /// subscribe when it newly implements the notify interfaces, re-subscribe when a
    /// refresh replaced the instance, do nothing while the instance is unchanged.
    /// Called from every describe/re-describe path (also on error/null/masked exits).
    /// </summary>
    public void Sync(ObjectNode node)
    {
        var value = node.RawValue;
        var observable = value is INotifyPropertyChanged or INotifyCollectionChanged;
        lock (_gate)
        {
            if (_disposed)
                return;

            if (_nodeSource.TryGetValue(node.NodeId, out var previous) && ReferenceEquals(previous, value))
            {
                _nodes[node.NodeId] = new WeakReference<ObjectNode>(node);
                return;
            }

            Detach(node.NodeId);

            if (!observable)
            {
                _nodeSource.Remove(node.NodeId);
                return;
            }

            if (!_sources.TryGetValue(value!, out var entry))
            {
                entry = new Entry
                {
                    Inpc = value as INotifyPropertyChanged,
                    Incc = value as INotifyCollectionChanged,
                };
                if (entry.Inpc is not null)
                {
                    entry.InpcHandler = (_, e) => OnPropertyChanged(value!, e);
                    entry.Inpc.PropertyChanged += entry.InpcHandler;
                }
                if (entry.Incc is not null)
                {
                    entry.InccHandler = (_, _) => OnCollectionChanged(value!);
                    entry.Incc.CollectionChanged += entry.InccHandler;
                }
                _sources[value!] = entry;
            }

            entry.NodeIds.Add(node.NodeId);
            _nodeSource[node.NodeId] = value;
            _nodes[node.NodeId] = new WeakReference<ObjectNode>(node);
        }
    }

    /// <summary>Drops a node's subscription (node detached from the loaded tree).</summary>
    public void Untrack(ObjectNode node)
    {
        lock (_gate)
        {
            Detach(node.NodeId);
            _nodes.Remove(node.NodeId);
            _pendingMembers.Remove(node.NodeId);
            _pendingAllMembers.Remove(node.NodeId);
            _pendingCollections.Remove(node.NodeId);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            foreach (var entry in _sources.Values)
            {
                if (entry.Inpc is not null && entry.InpcHandler is not null)
                    entry.Inpc.PropertyChanged -= entry.InpcHandler;
                if (entry.Incc is not null && entry.InccHandler is not null)
                    entry.Incc.CollectionChanged -= entry.InccHandler;
            }
            _sources.Clear();
            _nodeSource.Clear();
            _nodes.Clear();
            _pendingMembers.Clear();
            _pendingAllMembers.Clear();
            _pendingCollections.Clear();
        }
    }

    private void Detach(long nodeId)
    {
        if (!_nodeSource.TryGetValue(nodeId, out var previous) || previous is null)
            return;
        _nodeSource.Remove(nodeId);
        if (!_sources.TryGetValue(previous, out var entry))
            return;
        entry.NodeIds.Remove(nodeId);
        if (entry.NodeIds.Count == 0)
        {
            if (entry.Inpc is not null && entry.InpcHandler is not null)
                entry.Inpc.PropertyChanged -= entry.InpcHandler;
            if (entry.Incc is not null && entry.InccHandler is not null)
                entry.Incc.CollectionChanged -= entry.InccHandler;
            _sources.Remove(previous);
        }
    }

    private void OnPropertyChanged(object source, PropertyChangedEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed || !_sources.TryGetValue(source, out var entry))
                return;
            foreach (var nodeId in entry.NodeIds)
            {
                if (string.IsNullOrEmpty(args.PropertyName))
                {
                    _pendingAllMembers.Add(nodeId);
                    _pendingMembers.Remove(nodeId);
                }
                else if (!_pendingAllMembers.Contains(nodeId))
                {
                    (_pendingMembers.TryGetValue(nodeId, out var names)
                        ? names
                        : _pendingMembers[nodeId] = []).Add(args.PropertyName);
                }
            }
            ScheduleDrain();
        }
    }

    private void OnCollectionChanged(object source)
    {
        lock (_gate)
        {
            if (_disposed || !_sources.TryGetValue(source, out var entry))
                return;
            foreach (var nodeId in entry.NodeIds)
                _pendingCollections.Add(nodeId);
            ScheduleDrain();
        }
    }

    private void ScheduleDrain()
    {
        if (Interlocked.Exchange(ref _drainScheduled, 1) == 0)
            _ = DrainAfterDelayAsync();
    }

    private async Task DrainAfterDelayAsync()
    {
        try
        {
            await Task.Delay(DebounceWindow).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        List<ExternalChange> batch;
        lock (_gate)
        {
            Volatile.Write(ref _drainScheduled, 0);
            if (_disposed)
                return;

            batch = BuildBatch();
        }

        if (batch.Count > 0)
            Changed?.Invoke(this, new ExternalChangesEventArgs(batch));
    }

    /// <summary>Merges pending work per node: member names, all-members and collection flags.</summary>
    private List<ExternalChange> BuildBatch()
    {
        var merged = new Dictionary<long, (ObjectNode Node, HashSet<string>? Names, bool All, bool Collection)>();
        var dead = new List<long>();

        (ObjectNode Node, HashSet<string>? Names, bool All, bool Collection) Get(long nodeId)
        {
            if (merged.TryGetValue(nodeId, out var m))
                return m;
            if (!_nodes.TryGetValue(nodeId, out var weak) || !weak.TryGetTarget(out var node))
            {
                dead.Add(nodeId);
                return (null!, null, false, false);
            }
            return merged[nodeId] = (node, null, false, false);
        }

        foreach (var (nodeId, names) in _pendingMembers)
        {
            var m = Get(nodeId);
            if (m.Node is not null)
                merged[nodeId] = (m.Node, names, m.All, m.Collection);
        }
        foreach (var nodeId in _pendingAllMembers)
        {
            var m = Get(nodeId);
            if (m.Node is not null)
                merged[nodeId] = (m.Node, null, true, m.Collection);
        }
        foreach (var nodeId in _pendingCollections)
        {
            var m = Get(nodeId);
            if (m.Node is not null)
                merged[nodeId] = (m.Node, m.Names, m.All, true);
        }

        _pendingMembers.Clear();
        _pendingAllMembers.Clear();
        _pendingCollections.Clear();
        foreach (var nodeId in dead)
            _nodes.Remove(nodeId);

        return merged.Values
            .Select(m => new ExternalChange
            {
                Node = m.Node,
                MemberNames = m.All ? null : m.Names?.ToArray(),
                CollectionChanged = m.Collection,
            })
            .ToList();
    }
}
