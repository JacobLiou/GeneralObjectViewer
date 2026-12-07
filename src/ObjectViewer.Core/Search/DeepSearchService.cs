using ObjectViewer.Core.Adapters;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Metadata;
using ObjectViewer.Core.Paths;

namespace ObjectViewer.Core.Search;

/// <summary>Explicit, bounded deep-search configuration (PRD FR-092, defaults from PRD §12).</summary>
public sealed record DeepSearchOptions(
    int MaximumDepth = 8,
    int MaximumNodes = 10_000,
    int MaximumItemsPerCollection = 100,
    TimeSpan? Timeout = null,
    int MaximumMatches = 500)
{
    public TimeSpan TimeoutValue => Timeout ?? TimeSpan.FromSeconds(10);

    public static DeepSearchOptions Default { get; } = new();
}

/// <summary>A match produced by a deep search; the live tree is untouched.</summary>
public sealed record DeepSearchMatch(
    ObjectPath Path,
    string Name,
    string TypeText,
    string ValueText);

public sealed record DeepSearchResult(
    IReadOnlyList<DeepSearchMatch> Matches,
    bool Truncated,
    int NodesVisited)
{
    public static DeepSearchResult Empty { get; } = new([], Truncated: false, NodesVisited: 0);
}

/// <summary>
/// Bounded graph traversal for deep search (PRD FR-092~095): reuses the session's
/// adapter pipeline so member policies, sensitive masking and paging rules apply to
/// imported formats exactly as to CLR objects. The live tree is never modified.
/// State filters that only exist on loaded nodes (editable/changed/error) are not
/// supported here by design; the caller decides how to surface that limitation.
/// </summary>
public sealed class DeepSearchService(InspectionSession session)
{
    public Task<DeepSearchResult> SearchAsync(SearchQuery query, DeepSearchOptions options, CancellationToken cancellationToken)
        => SearchAsync(ToFilter(query), options, cancellationToken);

    public async Task<DeepSearchResult> SearchAsync(LoadedSearchFilter filter, DeepSearchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.IsEmpty || session.Root?.RawValue is null)
            return DeepSearchResult.Empty;

        var matches = new List<DeepSearchMatch>();
        var visited = new HashSet<object>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var truncated = false;
        var nodesVisited = 0;

        var queue = new Queue<ObjectNode>();
        queue.Enqueue(CreateTransientNode(session.Root.Name, session.Root.RawValue, session.Root.DeclaredType, ObjectPath.RootPath, 0));

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (stopwatch.Elapsed > options.TimeoutValue || nodesVisited >= options.MaximumNodes)
            {
                truncated = true;
                break;
            }

            var node = queue.Dequeue();
            nodesVisited++;

            var value = node.RawValue;
            if (value is null)
                continue;
            if (ObjectIdentityMap.IsTrackable(value) && !visited.Add(value))
                continue; // cycle or already-visited shared object

            TryMatch(node, filter, matches, ref truncated, options);

            if (node.Depth >= options.MaximumDepth)
                continue;

            IReadOnlyList<ObjectMemberDescriptor> children;
            try
            {
                var adapterContext = new ObjectAdapterContext(value, node.DeclaredType, SourceMember: null);
                var adapter = session.Adapters.Resolve(adapterContext, session);
                var page = await adapter.GetChildrenAsync(node, session, cancellationToken).ConfigureAwait(false);
                children = page.Children;
            }
            catch (Exception ex)
            {
                session.Diagnostics.Record("DeepSearchChildLoadFailed", ex.GetType().Name);
                continue;
            }

            foreach (var descriptor in children.Take(options.MaximumItemsPerCollection))
            {
                var child = new ObjectNode(
                    nodeId: 0,
                    name: descriptor.Name,
                    kind: descriptor.Kind,
                    path: node.Path.Append(descriptor.PathSegment),
                    depth: node.Depth + 1)
                {
                    DeclaredType = descriptor.DeclaredType ?? descriptor.Value?.GetType(),
                    RawValue = descriptor.ReadError is null ? descriptor.Value : null,
                    IsSensitive = descriptor.IsSensitive,
                };

                TryMatch(child, filter, matches, ref truncated, options);

                if (IsExpandable(child, descriptor))
                    queue.Enqueue(child);
            }
        }

        return new DeepSearchResult(matches, truncated, nodesVisited);
    }

    private static LoadedSearchFilter ToFilter(SearchQuery query)
        => query.Fields switch
        {
            SearchField.Name => new LoadedSearchFilter(Name: query.Text),
            SearchField.Value => new LoadedSearchFilter(Value: query.Text),
            SearchField.Type => new LoadedSearchFilter(Type: query.Text),
            SearchField.Path => new LoadedSearchFilter(Path: query.Text),
            _ => new LoadedSearchFilter(FreeText: query.Text ?? string.Empty),
        };

    private static bool IsExpandable(ObjectNode child, ObjectMemberDescriptor descriptor)
        => descriptor.ReadError is null
            && child.RawValue is not null
            && !child.IsSensitive
            && child.RawValue is not string
            && !child.RawValue.GetType().IsValueType;

    private void TryMatch(ObjectNode node, LoadedSearchFilter filter, List<DeepSearchMatch> matches, ref bool truncated, DeepSearchOptions options)
    {
        var typeText = SafeTypeText(node);
        var valueText = node.IsSensitive ? Formatting.ValueDisplay.MaskedText : DescribeValueText(node);
        var displayPath = node.Path.ToDisplayPath();
        var comparison = StringComparison.OrdinalIgnoreCase;

        if (filter.Sensitive is not null && node.IsSensitive != filter.Sensitive)
            return;
        if (filter.Name is not null && !node.Name.Contains(filter.Name, comparison))
            return;
        if (filter.Value is not null && !valueText.Contains(filter.Value, comparison))
            return;
        if (filter.Type is not null && !typeText.Contains(filter.Type, comparison))
            return;
        if (filter.Path is not null && !displayPath.Contains(filter.Path, comparison))
            return;
        if (filter.FreeText.Length > 0
            && !node.Name.Contains(filter.FreeText, comparison)
            && !valueText.Contains(filter.FreeText, comparison)
            && !typeText.Contains(filter.FreeText, comparison)
            && !displayPath.Contains(filter.FreeText, comparison))
        {
            return;
        }

        if (matches.Count >= options.MaximumMatches)
        {
            truncated = true;
            return;
        }

        matches.Add(new DeepSearchMatch(node.Path, node.Name, typeText, valueText));
    }

    private string DescribeValueText(ObjectNode node)
    {
        var value = node.RawValue;
        if (value is null)
            return "null";
        try
        {
            var context = new ObjectAdapterContext(value, node.DeclaredType, SourceMember: null);
            var adapter = session.Adapters.Resolve(context, session);
            return adapter.Describe(context, session).Display.Text;
        }
        catch
        {
            return "{" + TypeNames.Get(value.GetType()) + "}";
        }
    }

    private static string SafeTypeText(ObjectNode node)
        => node.DeclaredType is null ? string.Empty : TypeNames.Get(node.DeclaredType);

    private static ObjectNode CreateTransientNode(string name, object? value, Type? declaredType, ObjectPath path, int depth)
        => new(0, name, ObjectNodeKind.Root, path, depth)
        {
            DeclaredType = declaredType,
            RawValue = value,
        };
}
