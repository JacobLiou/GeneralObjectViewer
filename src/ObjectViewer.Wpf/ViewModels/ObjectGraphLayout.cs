using System.Windows.Media;
using ObjectViewer.Core.Graph;

namespace ObjectViewer.Wpf.ViewModels;

/// <summary>One rendered card in the graph view.</summary>
public sealed record GraphNodeVm(
    ObjectNode Node,
    string Title,
    string Subtitle,
    string? Glyph,
    double X,
    double Y,
    double Width,
    double Height,
    Brush Fill,
    Brush Stroke);

/// <summary>One line between two cards; reference edges render dashed.</summary>
public sealed record GraphEdgeVm(
    double X1,
    double Y1,
    double X2,
    double Y2,
    bool IsReference);

/// <summary>
/// Lays out the *loaded* object graph as a top-down tidy tree: leaves claim
/// consecutive x slots, parents center over their children. Back-references
/// (cycles and shared references) become dashed edges to the first-loaded node
/// holding the same instance. Layout covers loaded nodes only — budgets and
/// paging keep the tree itself bounded (TODO 1.2 §5).
/// </summary>
public static class ObjectGraphLayout
{
    /// <summary>Max cards placed; beyond this the graph reports truncation.</summary>
    public const int NodeBudget = 240;

    private const double NodeW = 176;
    private const double NodeH = 50;
    private const double GapX = 16;
    private const double GapY = 30;

    public sealed record Result(
        IReadOnlyList<GraphNodeVm> Nodes,
        IReadOnlyList<GraphEdgeVm> Edges,
        int TotalLoaded,
        int Placed,
        double Width,
        double Height);

    public static Result Layout(ObjectNode root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var nodes = new List<GraphNodeVm>();
        var edges = new List<GraphEdgeVm>();
        var byRef = new Dictionary<object, ObjectNode>(ReferenceEqualityComparer.Instance);
        var positions = new Dictionary<ObjectNode, GraphNodeVm>(ReferenceEqualityComparer.Instance);
        var cursor = 0;
        var truncated = false;

        double Walk(ObjectNode node, int depth)
        {
            if (truncated)
                return -1;
            if (nodes.Count >= NodeBudget)
            {
                truncated = true;
                return -1;
            }

            if (node.RawValue is { } raw)
                byRef.TryAdd(raw, node);

            var childXs = new List<double>();
            foreach (var child in node.Children)
            {
                if (child.Kind is ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading)
                    continue;
                var cx = Walk(child, depth + 1);
                if (cx >= 0)
                    childXs.Add(cx);
            }

            var x = childXs.Count == 0
                ? cursor++ * (NodeW + GapX)
                : (childXs[0] + childXs[^1]) / 2;
            var y = depth * (NodeH + GapY);

            var (fill, stroke, glyph) = StyleOf(node);
            var card = new GraphNodeVm(node, node.Name, node.Display.Text, glyph, x, y, NodeW, NodeH, fill, stroke);
            nodes.Add(card);
            positions[node] = card;

            foreach (var child in node.Children)
            {
                if (positions.TryGetValue(child, out var c))
                    edges.Add(new GraphEdgeVm(x + NodeW / 2, y + NodeH, c.X + NodeW / 2, c.Y, IsReference: false));
            }

            return x;
        }

        var total = CountLoaded(root);
        Walk(root, 0);

        // Dashed back-edges from reference cards to the first-loaded holder of
        // the same instance (DFS first-seen == the session's canonical target).
        foreach (var card in nodes)
        {
            if (card.Node.ValueKind == ObjectValueKind.Reference
                && card.Node.RawValue is { } target
                && byRef.TryGetValue(target, out var targetNode)
                && positions.TryGetValue(targetNode, out var targetCard)
                && !ReferenceEquals(targetCard, card))
            {
                edges.Add(new GraphEdgeVm(
                    card.X + NodeW / 2, card.Y + NodeH / 2,
                    targetCard.X + NodeW / 2, targetCard.Y + NodeH / 2,
                    IsReference: true));
            }
        }

        var width = Math.Max(1, cursor) * (NodeW + GapX) + GapX;
        var height = nodes.Count == 0
            ? NodeH + 2 * GapY
            : nodes.Max(n => n.Y) + NodeH + 2 * GapY;
        return new Result(nodes, edges, total, nodes.Count, width, height);
    }

    private static int CountLoaded(ObjectNode node)
    {
        var count = 1;
        foreach (var child in node.Children)
        {
            if (child.Kind is not (ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading))
                count += CountLoaded(child);
        }
        return count;
    }

    private static (Brush fill, Brush stroke, string? glyph) StyleOf(ObjectNode node)
    {
        if (node.Error is not null || node.Kind == ObjectNodeKind.Error)
            return (FrozenBrush("#FFFDE7E7"), FrozenBrush("#FFC42B1C"), "⚠");
        if (node.IsSensitive)
            return (FrozenBrush("#FFF4F4F4"), FrozenBrush("#FF9E9E9E"), "⊘");
        if (node.ValueKind == ObjectValueKind.Reference)
            return (FrozenBrush("#FFF3E8FD"), FrozenBrush("#FF7C3AED"), "↩");
        if (node.HasChanged)
            return (FrozenBrush("#FFE8F5E9"), FrozenBrush("#FF107C10"), "●");
        return node.ValueKind switch
        {
            ObjectValueKind.Collection => (FrozenBrush("#FFE8F0FE"), FrozenBrush("#FF3B82F6"), $"▦ {node.Children.Count}"),
            ObjectValueKind.Dictionary => (FrozenBrush("#FFE8F0FE"), FrozenBrush("#FF3B82F6"), $"▤ {node.Children.Count}"),
            _ => (Brushes.White, FrozenBrush("#FFBFBFBF"), null),
        };
    }

    private static SolidColorBrush FrozenBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
