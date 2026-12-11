using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Reporting;
using ObjectViewer.Core.Snapshots;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

/// <summary>
/// Side-by-side comparison tests for <see cref="SnapshotDiffer.Compare"/> — the
/// aligned A/B rows behind the dual-object compare view (TODO Demo #3).
/// </summary>
public sealed class SnapshotCompareTests
{
    [Fact]
    public async Task Compare_IdenticalTreesFromDifferentSessions_AllRowsUnchanged()
    {
        await using var first = Viewer.Start(SampleData.CreateCredentials(), rootName: "a");
        var firstRoot = await Viewer.Expand(first, first.Root!);
        await using var second = Viewer.Start(SampleData.CreateCredentials(), rootName: "b");
        var secondRoot = await Viewer.Expand(second, second.Root!);

        var snapshotA = SnapshotBuilder.Capture("object-a", firstRoot, first.Options);
        var snapshotB = SnapshotBuilder.Capture("object-b", secondRoot, second.Options);
        var comparison = SnapshotDiffer.Compare(snapshotA, snapshotB);

        Assert.NotEmpty(comparison.Rows);
        Assert.All(comparison.Rows, row => Assert.Equal(SnapshotNodeState.Unchanged, row.State));
        // Both sides carry the (masked) value on every aligned row.
        Assert.All(comparison.Rows, row =>
        {
            Assert.Equal(row.ValueA, row.ValueB);
            Assert.NotNull(row.ValueB);
        });
        Assert.Equal(comparison.Rows.Count, comparison.UnchangedCount);
    }

    [Fact]
    public async Task Compare_ValueChanged_RowCarriesBothSides()
    {
        var orderA = SampleData.CreateOrder(itemCount: 2);
        var orderB = SampleData.CreateOrder(itemCount: 2);
        orderB.OrderId = 99;
        await using var sessionA = Viewer.Start(orderA);
        await using var sessionB = Viewer.Start(orderB);
        var rootA = await Viewer.Expand(sessionA, sessionA.Root!);
        var rootB = await Viewer.Expand(sessionB, sessionB.Root!);

        var comparison = SnapshotDiffer.Compare(
            SnapshotBuilder.Capture("a", rootA, sessionA.Options),
            SnapshotBuilder.Capture("b", rootB, sessionB.Options));

        var row = Assert.Single(comparison.Rows, r => r.State == SnapshotNodeState.Changed);
        Assert.EndsWith("OrderId", row.DisplayPath);
        Assert.Equal("20261112001", row.ValueA);
        Assert.Equal("99", row.ValueB);
    }

    [Fact]
    public async Task Compare_MissingSide_HasNullValueOnThatSideOnly()
    {
        var dictionaryA = new Dictionary<string, object> { ["a"] = 1, ["b"] = 2 };
        var dictionaryB = new Dictionary<string, object> { ["a"] = 1, ["c"] = 3 };
        await using var sessionA = Viewer.Start(dictionaryA);
        await using var sessionB = Viewer.Start(dictionaryB);
        var rootA = await Viewer.Expand(sessionA, sessionA.Root!);
        var rootB = await Viewer.Expand(sessionB, sessionB.Root!);

        var comparison = SnapshotDiffer.Compare(
            SnapshotBuilder.Capture("a", rootA, sessionA.Options),
            SnapshotBuilder.Capture("b", rootB, sessionB.Options));

        var removed = Assert.Single(comparison.Rows, r => r.State == SnapshotNodeState.Removed);
        Assert.EndsWith("['b']", removed.DisplayPath);
        Assert.Equal("Key = \"b\", Value = 2", removed.ValueA);
        Assert.Null(removed.ValueB);

        var added = Assert.Single(comparison.Rows, r => r.State == SnapshotNodeState.Added);
        Assert.EndsWith("['c']", added.DisplayPath);
        Assert.Null(added.ValueA);
        Assert.Equal("Key = \"c\", Value = 3", added.ValueB);
    }

    [Fact]
    public async Task Compare_TypeChange_IsItsOwnState()
    {
        await using var sessionA = Viewer.Start(new RefreshTestHolder { Payload = "text" });
        await using var sessionB = Viewer.Start(new RefreshTestHolder { Payload = 42 });
        var rootA = await Viewer.Expand(sessionA, sessionA.Root!);
        var rootB = await Viewer.Expand(sessionB, sessionB.Root!);

        var comparison = SnapshotDiffer.Compare(
            SnapshotBuilder.Capture("a", rootA, sessionA.Options),
            SnapshotBuilder.Capture("b", rootB, sessionB.Options));

        var row = Assert.Single(comparison.Rows, r => r.State == SnapshotNodeState.TypeChanged);
        Assert.Equal("\"text\"", row.ValueA);
        Assert.Equal("42", row.ValueB);
    }

    [Fact]
    public async Task Compare_RowsAreOrderedByDisplayPath()
    {
        var dictionaryA = new Dictionary<string, object> { ["z"] = 1, ["a"] = 2, ["m"] = 3 };
        await using var sessionA = Viewer.Start(dictionaryA);
        await using var sessionB = Viewer.Start(new Dictionary<string, object> { ["z"] = 9, ["a"] = 2, ["m"] = 3 });
        var rootA = await Viewer.Expand(sessionA, sessionA.Root!);
        var rootB = await Viewer.Expand(sessionB, sessionB.Root!);

        var comparison = SnapshotDiffer.Compare(
            SnapshotBuilder.Capture("a", rootA, sessionA.Options),
            SnapshotBuilder.Capture("b", rootB, sessionB.Options));

        Assert.Equal(comparison.Rows.Select(r => r.DisplayPath).OrderBy(p => p, StringComparer.Ordinal),
            comparison.Rows.Select(r => r.DisplayPath));
    }

    [Fact]
    public async Task Compare_MaskedValues_NeverCarryRawSecrets()
    {
        var credentialsA = SampleData.CreateCredentials();
        var credentialsB = SampleData.CreateCredentials();
        credentialsB.Password = "Other-Secret-Value";
        await using var sessionA = Viewer.Start(credentialsA);
        await using var sessionB = Viewer.Start(credentialsB);
        var rootA = await Viewer.Expand(sessionA, sessionA.Root!);
        var rootB = await Viewer.Expand(sessionB, sessionB.Root!);

        var comparison = SnapshotDiffer.Compare(
            SnapshotBuilder.Capture("a", rootA, sessionA.Options),
            SnapshotBuilder.Capture("b", rootB, sessionB.Options));

        var password = Assert.Single(comparison.Rows, r => r.DisplayPath.EndsWith("Password"));
        Assert.Equal(SnapshotNodeState.Unchanged, password.State); // mask == mask
        Assert.DoesNotContain("P@ssw0rd", string.Join("|", comparison.Rows.Select(r => $"{r.ValueA}|{r.ValueB}")));
        Assert.DoesNotContain("Other-Secret-Value", string.Join("|", comparison.Rows.Select(r => $"{r.ValueA}|{r.ValueB}")));
        Assert.Contains(ValueDisplay.MaskedText, password.ValueA);
    }

    [Fact]
    public async Task CompareReport_MarkdownContainsBothSidesAndEscapesCells()
    {
        var dictionaryA = new Dictionary<string, object> { ["kept"] = "plain" };
        var dictionaryB = new Dictionary<string, object> { ["kept"] = "a|b", ["only-in-b"] = "x" };
        await using var sessionA = Viewer.Start(dictionaryA);
        await using var sessionB = Viewer.Start(dictionaryB);
        var rootA = await Viewer.Expand(sessionA, sessionA.Root!);
        var rootB = await Viewer.Expand(sessionB, sessionB.Root!);

        var comparison = SnapshotDiffer.Compare(
            SnapshotBuilder.Capture("doc-a", rootA, sessionA.Options),
            SnapshotBuilder.Capture("doc-b", rootB, sessionB.Options));

        var markdown = SnapshotReportBuilder.BuildMarkdownComparison("对象 A 名称", "对象 B 名称", comparison);

        Assert.Contains("# 双对象对比报告", markdown);
        Assert.Contains("对象 A 名称", markdown);
        Assert.Contains("对象 B 名称", markdown);
        Assert.Contains("a\\|b", markdown); // cell pipe escaped
        Assert.Contains("—", markdown);      // missing side rendered as dash
        Assert.Contains("Added", markdown);
    }
}
