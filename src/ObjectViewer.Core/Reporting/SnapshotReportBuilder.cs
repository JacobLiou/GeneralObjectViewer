using System.Text;
using ObjectViewer.Core.Snapshots;

namespace ObjectViewer.Core.Reporting;

/// <summary>
/// Human-readable diagnostic reports from snapshots (PRD FR-115, NFR-023).
/// Reports consume <see cref="ObjectSnapshot"/> only — snapshots carry masked
/// display data by construction, so an exported report can never leak raw
/// sensitive values. No live object graph is touched.
/// </summary>
public static class SnapshotReportBuilder
{
    /// <summary>Markdown report: metadata header, error/masked counts and an indented tree.</summary>
    public static string BuildMarkdown(ObjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var (total, errors, masked) = CountNodes(snapshot.Root);

        var sb = new StringBuilder();
        sb.AppendLine($"# 对象快照报告: {snapshot.Name}");
        sb.AppendLine();
        sb.AppendLine($"- 生成时间: {snapshot.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"- 快照选项: 文化 = {snapshot.Options.CultureName ?? "(default)"},"
            + $" 集合分页 = {snapshot.Options.CollectionPageSize},"
            + $" 字符串上限 = {snapshot.Options.MaximumStringLength}");
        sb.AppendLine($"- 节点数: {total}(错误节点 {errors},脱敏节点 {masked})");
        sb.AppendLine("- 敏感信息已脱敏:报告中仅包含掩码值,不含原始敏感数据");
        sb.AppendLine();
        sb.AppendLine("## 对象树(仅含快照时已加载的节点)");
        sb.AppendLine();
        sb.AppendLine("```");
        AppendNode(sb, snapshot.Root, 0);
        sb.AppendLine("```");
        return sb.ToString();
    }

    /// <summary>Markdown diff report: summary line plus a per-difference table.</summary>
    public static string BuildMarkdownDiff(string beforeName, string afterName, SnapshotDiffResult diff)
    {
        ArgumentNullException.ThrowIfNull(diff);

        var sb = new StringBuilder();
        sb.AppendLine("# 快照对比报告");
        sb.AppendLine();
        sb.AppendLine($"- 基准: {beforeName}");
        sb.AppendLine($"- 目标: {afterName}");
        sb.AppendLine($"- 汇总: 新增 {diff.Count(SnapshotNodeState.Added)} / 移除 {diff.Count(SnapshotNodeState.Removed)}"
            + $" / 变化 {diff.Count(SnapshotNodeState.Changed)} / 类型变化 {diff.Count(SnapshotNodeState.TypeChanged)}"
            + $" / 未变化 {diff.UnchangedCount}");
        sb.AppendLine("- 敏感信息已脱敏:差异仅基于掩码值比较");
        sb.AppendLine();

        if (diff.Differences.Count == 0)
        {
            sb.AppendLine("无差异。");
            return sb.ToString();
        }

        sb.AppendLine("| 状态 | 路径 | 之前 | 之后 |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var difference in diff.Differences)
        {
            sb.AppendLine($"| {difference.State} | `{EscapeCell(difference.DisplayPath)}`"
                + $" | {EscapeCell(difference.Before ?? "")} | {EscapeCell(difference.After ?? "")} |");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Markdown side-by-side comparison report: every aligned row with both
    /// masked values. Consumes <see cref="SnapshotComparisonResult"/> only, so
    /// the export can never bypass masking (NFR-023).
    /// </summary>
    public static string BuildMarkdownComparison(string nameA, string nameB, SnapshotComparisonResult comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);

        var sb = new StringBuilder();
        sb.AppendLine("# 双对象对比报告");
        sb.AppendLine();
        sb.AppendLine($"- 对象 A: {nameA}");
        sb.AppendLine($"- 对象 B: {nameB}");
        sb.AppendLine($"- 汇总: 新增 {comparison.Count(SnapshotNodeState.Added)} / 移除 {comparison.Count(SnapshotNodeState.Removed)}"
            + $" / 变化 {comparison.Count(SnapshotNodeState.Changed)} / 类型变化 {comparison.Count(SnapshotNodeState.TypeChanged)}"
            + $" / 未变化 {comparison.UnchangedCount}");
        sb.AppendLine("- 敏感信息已脱敏:对比仅基于掩码值");
        sb.AppendLine();

        if (comparison.Rows.Count == 0)
        {
            sb.AppendLine("没有可对比的节点。");
            return sb.ToString();
        }

        sb.AppendLine("| 状态 | 路径 | 对象 A | 对象 B |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var row in comparison.Rows)
        {
            sb.AppendLine($"| {row.State} | `{EscapeCell(row.DisplayPath)}`"
                + $" | {EscapeCell(row.ValueA ?? "—")} | {EscapeCell(row.ValueB ?? "—")} |");
        }

        return sb.ToString();
    }

    private static void AppendNode(StringBuilder sb, ObjectSnapshotNode node, int depth)
    {
        var indent = new string(' ', depth * 2);
        var value = node.IsError ? "<error>" : node.FormattedValue ?? "";
        var type = string.IsNullOrEmpty(node.TypeName) ? string.Empty : $"  ({node.TypeName})";
        var markers = (node.IsMasked ? " [掩码]" : string.Empty)
            + (node.IsError ? " [错误]" : string.Empty);
        sb.AppendLine($"{indent}- {node.Name} = {value}{type}{markers}");

        foreach (var child in node.Children)
            AppendNode(sb, child, depth + 1);
    }

    private static (int Total, int Errors, int Masked) CountNodes(ObjectSnapshotNode root)
    {
        var total = 0;
        var errors = 0;
        var masked = 0;
        Walk(root);
        return (total, errors, masked);

        void Walk(ObjectSnapshotNode node)
        {
            total++;
            if (node.IsError)
                errors++;
            if (node.IsMasked)
                masked++;
            foreach (var child in node.Children)
                Walk(child);
        }
    }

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
