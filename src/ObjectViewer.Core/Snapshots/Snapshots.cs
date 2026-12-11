using ObjectViewer.Core.Graph;

namespace ObjectViewer.Core.Snapshots;

public enum SnapshotNodeState
{
    Unchanged,
    Added,
    Removed,
    Changed,
    TypeChanged,
    Error,
}

/// <summary>Records the limits under which the snapshot was taken, so diffs are explainable (PRD FR-113).</summary>
public sealed record SnapshotOptions(
    string? CultureName,
    int CollectionPageSize,
    int MaximumStringLength);

public sealed record ObjectSnapshot(
    string Name,
    DateTimeOffset CreatedAt,
    SnapshotOptions Options,
    ObjectSnapshotNode Root);

/// <summary>
/// A snapshot node: descriptions and formatted (masked-safe) values only.
/// Raw object graphs are never serialized into a snapshot (PRD FR-111/114).
/// </summary>
public sealed record ObjectSnapshotNode(
    string StablePath,
    string DisplayPath,
    string Name,
    string TypeName,
    string? FormattedValue,
    bool IsMasked,
    bool IsError,
    IReadOnlyList<ObjectSnapshotNode> Children);

public sealed record SnapshotDifference(
    SnapshotNodeState State,
    string StablePath,
    string DisplayPath,
    string Name,
    string? Before,
    string? After,
    string? TypeName);

public sealed record SnapshotDiffResult(
    IReadOnlyList<SnapshotDifference> Differences,
    int UnchangedCount)
{
    public int Count(SnapshotNodeState state)
        => Differences.Count(d => d.State == state);
}

/// <summary>
/// One aligned row of a two-snapshot A/B comparison: both sides carry masked
/// display values only (NFR-023 — raw values never exist in snapshots).
/// </summary>
public sealed record AlignedSnapshotRow(
    SnapshotNodeState State,
    string StablePath,
    string DisplayPath,
    string Name,
    string? ValueA,
    string? ValueB,
    string? TypeNameA,
    string? TypeNameB);

/// <summary>
/// Full A/B alignment: every row (including unchanged ones) ordered by display
/// path. Unlike <see cref="SnapshotDiffResult"/> this keeps both values per row,
/// which is what a side-by-side view needs.
/// </summary>
public sealed record SnapshotComparisonResult(IReadOnlyList<AlignedSnapshotRow> Rows)
{
    public int Count(SnapshotNodeState state)
        => Rows.Count(r => r.State == state);

    public int UnchangedCount => Count(SnapshotNodeState.Unchanged);
}

public static class SnapshotBuilder
{
    /// <summary>
    /// Captures the currently loaded portion of the tree (Proposal §20.2): fast, side-effect
    /// free, and sensitive values only ever appear in their masked form. Synthetic paging
    /// markers (LoadMore/Truncated/Loading) are excluded because their ids are not stable
    /// across sessions.
    /// </summary>
    public static ObjectSnapshot Capture(string name, ObjectNode root, InspectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(root);
        var snapshotOptions = new SnapshotOptions(
            options.Culture.Name,
            options.CollectionPageSize,
            options.MaximumStringLength);

        return new ObjectSnapshot(name, DateTimeOffset.UtcNow, snapshotOptions, BuildNode(root));
    }

    private static ObjectSnapshotNode BuildNode(ObjectNode node)
    {
        var children = new List<ObjectSnapshotNode>(node.Children.Count);
        foreach (var child in node.Children)
        {
            if (child.Kind is ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading)
                continue;
            children.Add(BuildNode(child));
        }

        return new ObjectSnapshotNode(
            StablePath: node.Path.ToStablePath(),
            DisplayPath: node.Path.ToDisplayPath(),
            Name: node.Name,
            TypeName: node.Display.TypeText,
            // Masked nodes store the mask text only (PRD FR-114: masked marker + mask text,
            // never the raw value).
            FormattedValue: node.Display.Text,
            IsMasked: node.Display.IsMasked,
            IsError: node.Error is not null || node.Kind == ObjectNodeKind.Error,
            Children: children);
    }
}

public static class SnapshotDiffer
{
    /// <summary>
    /// Matches nodes by stable path and reports Added/Removed/Changed/TypeChanged
    /// (Proposal §20.3). Masked values compare as equal masks — raw values are
    /// never stored, so they can never leak through a diff.
    /// </summary>
    public static SnapshotDiffResult Diff(ObjectSnapshot before, ObjectSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var comparison = Compare(before, after);
        var differences = new List<SnapshotDifference>();
        foreach (var row in comparison.Rows)
        {
            switch (row.State)
            {
                case SnapshotNodeState.Unchanged:
                    continue;
                case SnapshotNodeState.Added:
                    differences.Add(new SnapshotDifference(
                        row.State, row.StablePath, row.DisplayPath, row.Name,
                        Before: null, After: row.ValueB, row.TypeNameB));
                    break;
                case SnapshotNodeState.Removed:
                    differences.Add(new SnapshotDifference(
                        row.State, row.StablePath, row.DisplayPath, row.Name,
                        row.ValueA, After: null, row.TypeNameA));
                    break;
                default: // Changed / TypeChanged
                    differences.Add(new SnapshotDifference(
                        row.State, row.StablePath, row.DisplayPath, row.Name,
                        row.ValueA, row.ValueB, row.TypeNameB));
                    break;
            }
        }

        return new SnapshotDiffResult(differences, comparison.UnchangedCount);
    }

    /// <summary>
    /// Aligns two snapshots by stable path and returns every row — including
    /// unchanged ones — with both masked values, ordered by display path. This is
    /// the data source for a side-by-side A/B view of two objects. The stable path
    /// root segment is constant (<c>ovp1:/root</c>), so snapshots from two different
    /// sessions align naturally when the shapes match (FR-113).
    /// </summary>
    public static SnapshotComparisonResult Compare(ObjectSnapshot snapshotA, ObjectSnapshot snapshotB)
    {
        ArgumentNullException.ThrowIfNull(snapshotA);
        ArgumentNullException.ThrowIfNull(snapshotB);

        var indexA = IndexByPath(snapshotA.Root);
        var indexB = IndexByPath(snapshotB.Root);
        var rows = new List<AlignedSnapshotRow>(Math.Max(indexA.Count, indexB.Count));

        foreach (var (path, nodeB) in indexB)
        {
            if (!indexA.TryGetValue(path, out var nodeA))
            {
                rows.Add(new AlignedSnapshotRow(
                    SnapshotNodeState.Added, path, nodeB.DisplayPath, nodeB.Name,
                    ValueA: null, ValueB: Describe(nodeB),
                    TypeNameA: null, TypeNameB: nodeB.TypeName));
                continue;
            }

            var state = Classify(nodeA, nodeB);
            rows.Add(new AlignedSnapshotRow(
                state, path, nodeB.DisplayPath, nodeB.Name,
                Describe(nodeA), Describe(nodeB), nodeA.TypeName, nodeB.TypeName));
        }

        foreach (var (path, nodeA) in indexA)
        {
            if (indexB.ContainsKey(path))
                continue;

            rows.Add(new AlignedSnapshotRow(
                SnapshotNodeState.Removed, path, nodeA.DisplayPath, nodeA.Name,
                ValueA: Describe(nodeA), ValueB: null,
                TypeNameA: nodeA.TypeName, TypeNameB: null));
        }

        rows.Sort((x, y) => string.CompareOrdinal(x.DisplayPath, y.DisplayPath));
        return new SnapshotComparisonResult(rows);
    }

    private static SnapshotNodeState Classify(ObjectSnapshotNode nodeA, ObjectSnapshotNode nodeB)
        => nodeA.TypeName != nodeB.TypeName ? SnapshotNodeState.TypeChanged
            : IsDifferent(nodeA, nodeB) ? SnapshotNodeState.Changed
            : SnapshotNodeState.Unchanged;

    private static Dictionary<string, ObjectSnapshotNode> IndexByPath(ObjectSnapshotNode root)
    {
        var index = new Dictionary<string, ObjectSnapshotNode>(StringComparer.Ordinal);
        Walk(root, index);
        return index;

        static void Walk(ObjectSnapshotNode node, Dictionary<string, ObjectSnapshotNode> index)
        {
            index[node.StablePath] = node;
            foreach (var child in node.Children)
                Walk(child, index);
        }
    }

    private static bool IsDifferent(ObjectSnapshotNode before, ObjectSnapshotNode after)
        => before.FormattedValue != after.FormattedValue
            || before.IsError != after.IsError
            || before.IsMasked != after.IsMasked;

    private static string? Describe(ObjectSnapshotNode node)
        => node.IsError ? "<error>" : node.FormattedValue;
}
