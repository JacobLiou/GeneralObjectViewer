using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Reporting;
using ObjectViewer.Core.Snapshots;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class ReportBuilderTests
{
    private static async Task<ObjectSnapshot> CaptureCredentialsAsync()
    {
        await using var session = Viewer.Start(SampleData.CreateCredentials(), rootName: "credentials");
        var root = await Viewer.Expand(session, session.Root!);
        return SnapshotBuilder.Capture("diagnosis", root, session.Options);
    }

    [Fact]
    public async Task MarkdownReport_ContainsTreeButNeverRawSensitiveValues()
    {
        var snapshot = await CaptureCredentialsAsync();
        var report = SnapshotReportBuilder.BuildMarkdown(snapshot);

        // Structure and metadata are present…
        Assert.Contains("# 对象快照报告: diagnosis", report);
        Assert.Contains("- UserName =", report);
        Assert.Contains("敏感信息已脱敏", report);

        // …but raw sensitive values never appear (NFR-023).
        Assert.DoesNotContain("P@ssw0rd", report);
        Assert.DoesNotContain("eyJhbGci", report);
        Assert.DoesNotContain("Server=db", report);
        Assert.Contains("••••••", report); // the mask itself is the only representation
    }

    [Fact]
    public async Task MarkdownReport_CountsErrorsAndMaskedNodes()
    {
        var snapshot = await CaptureCredentialsAsync();
        var report = SnapshotReportBuilder.BuildMarkdown(snapshot);

        Assert.Contains("节点数: 6", report);        // root + 5 members
        Assert.Contains("脱敏节点 4", report);        // Password, ApiToken, ConnectionString, CustomSecret
    }

    [Fact]
    public async Task MarkdownDiffReport_TableAndSummary()
    {
        var order = new Order { OrderId = 20261112001, Customer = new Customer { Name = "ACME" } };
        await using var session = Viewer.Start(order);
        var root = await Viewer.Expand(session, session.Root!);
        var before = SnapshotBuilder.Capture("before", root, session.Options);

        order.OrderId = 99;
        await session.Explorer.RefreshAsync(root, RefreshScope.LoadedTree, CancellationToken.None);
        var after = SnapshotBuilder.Capture("after", root, session.Options);

        var diff = SnapshotDiffer.Diff(before, after);
        var report = SnapshotReportBuilder.BuildMarkdownDiff("before", "after", diff);

        Assert.Contains("# 快照对比报告", report);
        Assert.Contains("- 基准: before", report);
        Assert.Contains("- 目标: after", report);
        Assert.Contains("变化 1", report);
        Assert.Contains("| Changed |", report);
        Assert.Contains("20261112001", report);
        Assert.Contains("99", report);
    }

    [Fact]
    public async Task MarkdownDiffReport_NoDifferences()
    {
        var snapshot = await CaptureCredentialsAsync();
        var diff = SnapshotDiffer.Diff(snapshot, snapshot);

        var report = SnapshotReportBuilder.BuildMarkdownDiff("a", "b", diff);

        Assert.Contains("无差异", report);
        Assert.DoesNotContain("| Changed |", report);
    }

    [Fact]
    public async Task MarkdownDiffReport_EscapesPipeCharactersInValues()
    {
        var holder = new ReportPipeHolder { Text = "a|b" };
        await using var session = Viewer.Start(holder);
        var root = await Viewer.Expand(session, session.Root!);
        var before = SnapshotBuilder.Capture("before", root, session.Options);

        holder.Text = "c|d";
        await session.Explorer.RefreshAsync(root, RefreshScope.LoadedTree, CancellationToken.None);
        var after = SnapshotBuilder.Capture("after", root, session.Options);

        var report = SnapshotReportBuilder.BuildMarkdownDiff("before", "after", SnapshotDiffer.Diff(before, after));

        // Pipes inside cell content must be escaped so the table stays well-formed.
        Assert.DoesNotContain("| a|b |", report);
        Assert.Contains("a\\|b", report);
        Assert.Contains("c\\|d", report);
    }

    private sealed class ReportPipeHolder
    {
        public string Text { get; set; } = "a|b";
    }
}
