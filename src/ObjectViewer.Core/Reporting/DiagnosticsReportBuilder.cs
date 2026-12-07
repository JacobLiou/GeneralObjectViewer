using System.Text;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Metadata;

namespace ObjectViewer.Core.Reporting;

/// <summary>
/// Diagnostic report for a live inspection session: summary counters plus
/// top-N statistic tables (slowest reads, most changes, most errors) and the
/// loaded tree. Consumes display text and <see cref="NodeStatistics"/> only —
/// masked text and timings carry no raw values (NFR-023).
/// </summary>
public static class DiagnosticsReportBuilder
{
    private const int TopCount = 10;

    /// <summary>Markdown report for the currently loaded tree.</summary>
    public static string BuildMarkdown(string title, ObjectNode root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var nodes = new List<ObjectNode>();
        Collect(root, nodes);

        var errors = nodes.Count(n => n.Error is not null || n.Kind == ObjectNodeKind.Error);
        var masked = nodes.Count(n => n.IsSensitive);
        var references = nodes.Count(n => n.ValueKind == ObjectValueKind.Reference);
        var reads = nodes.Sum(n => n.Stats.ReadCount);
        var readMs = nodes.Sum(n => n.Stats.TotalReadMs);
        var refreshes = nodes.Sum(n => n.Stats.RefreshCount);
        var changes = nodes.Sum(n => n.Stats.ChangeCount);
        var readErrors = nodes.Sum(n => n.Stats.ErrorCount);

        var sb = new StringBuilder();
        sb.AppendLine($"# 会话诊断报告: {title}");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"- 已加载节点: {nodes.Count}(错误 {errors},脱敏 {masked},引用 {references})");
        sb.AppendLine($"- 观测累计: getter 重读 {reads} 次 / {readMs:F1} ms;刷新 {refreshes} 次;"
            + $" 变化 {changes} 次;读取错误 {readErrors} 次");
        sb.AppendLine("- 敏感信息已脱敏:报告仅含掩码文本与统计计数,不含原始值");
        sb.AppendLine();

        AppendSlowestReads(sb, nodes);
        AppendMostChanged(sb, nodes);
        AppendMostErrors(sb, nodes);
        AppendTree(sb, root);
        return sb.ToString();
    }

    private static void AppendSlowestReads(StringBuilder sb, List<ObjectNode> nodes)
    {
        var top = nodes
            .Where(n => n.Stats.ReadCount > 0)
            .OrderByDescending(n => n.Stats.MaxReadMs)
            .Take(TopCount)
            .ToArray();
        if (top.Length == 0)
            return;

        sb.AppendLine("## 最耗时的读取(按最大单次耗时)");
        sb.AppendLine();
        sb.AppendLine("| 路径 | 平均 ms | 最大 ms | 最近 ms | 次数 |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var node in top)
        {
            var s = node.Stats;
            sb.AppendLine($"| `{EscapeCell(PathOf(node))}` | {s.AverageReadMs:F1} | {s.MaxReadMs:F1}"
                + $" | {s.LastReadMs:F1} | {s.ReadCount} |");
        }
        sb.AppendLine();
    }

    private static void AppendMostChanged(StringBuilder sb, List<ObjectNode> nodes)
    {
        var top = nodes
            .Where(n => n.Stats.ChangeCount > 0)
            .OrderByDescending(n => n.Stats.ChangeCount)
            .Take(TopCount)
            .ToArray();
        if (top.Length == 0)
            return;

        sb.AppendLine("## 变化最多的节点");
        sb.AppendLine();
        sb.AppendLine("| 路径 | 变化次数 | 刷新次数 |");
        sb.AppendLine("|---|---|---|");
        foreach (var node in top)
            sb.AppendLine($"| `{EscapeCell(PathOf(node))}` | {node.Stats.ChangeCount} | {node.Stats.RefreshCount} |");
        sb.AppendLine();
    }

    private static void AppendMostErrors(StringBuilder sb, List<ObjectNode> nodes)
    {
        var top = nodes
            .Where(n => n.Stats.ErrorCount > 0)
            .OrderByDescending(n => n.Stats.ErrorCount)
            .Take(TopCount)
            .ToArray();
        if (top.Length == 0)
            return;

        sb.AppendLine("## 错误最多的节点");
        sb.AppendLine();
        sb.AppendLine("| 路径 | 错误次数 |");
        sb.AppendLine("|---|---|");
        foreach (var node in top)
            sb.AppendLine($"| `{EscapeCell(PathOf(node))}` | {node.Stats.ErrorCount} |");
        sb.AppendLine();
    }

    private static void AppendTree(StringBuilder sb, ObjectNode root)
    {
        sb.AppendLine("## 对象树(仅含已加载节点)");
        sb.AppendLine();
        sb.AppendLine("```");
        AppendNode(sb, root, 0);
        sb.AppendLine("```");
    }

    private static void AppendNode(StringBuilder sb, ObjectNode node, int depth)
    {
        var indent = new string(' ', depth * 2);
        var markers = (node.IsSensitive ? " [掩码]" : string.Empty)
            + (node.Error is not null || node.Kind == ObjectNodeKind.Error ? " [错误]" : string.Empty)
            + (node.ValueKind == ObjectValueKind.Reference ? " [引用]" : string.Empty)
            + (node.HasChanged ? " [变化]" : string.Empty);
        var typeName = TypeNames.Get(node.RuntimeType);
        var type = string.IsNullOrEmpty(typeName) ? string.Empty : $"  ({typeName})";
        sb.AppendLine($"{indent}- {node.Name} = {node.Display.Text}{type}{markers}");

        foreach (var child in node.Children)
        {
            if (child.Kind is not (ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading))
                AppendNode(sb, child, depth + 1);
        }
    }

    private static void Collect(ObjectNode node, List<ObjectNode> into)
    {
        into.Add(node);
        foreach (var child in node.Children)
        {
            if (child.Kind is not (ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading))
                Collect(child, into);
        }
    }

    private static string PathOf(ObjectNode node) => node.Path.ToDisplayPath();

    private static string EscapeCell(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        return text
            .Replace("|", "\\|")
            .Replace("\r", " ")
            .Replace("\n", " ");
    }
}
