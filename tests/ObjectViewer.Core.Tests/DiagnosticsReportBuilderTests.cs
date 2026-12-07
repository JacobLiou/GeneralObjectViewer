using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Reporting;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class DiagnosticsReportBuilderTests
{
    [Fact]
    public async Task BuildMarkdown_ContainsTreeAndSummary()
    {
        var order = new Order { Customer = new Customer { Name = "ACME" } };
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        await Viewer.Expand(session, Viewer.Child(root, "Customer"));

        var report = DiagnosticsReportBuilder.BuildMarkdown("test-order", root);

        Assert.Contains("# 会话诊断报告: test-order", report);
        Assert.Contains("Customer", report);
        Assert.Contains("ACME", report);
        Assert.Contains("已加载节点", report);
        Assert.Contains("已脱敏", report);
    }

    [Fact]
    public async Task BuildMarkdown_StatsSectionsAppearAfterRefresh()
    {
        var order = new Order { Customer = new Customer { Name = "A" } };
        await using var session = Viewer.Start(order);
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var customer = Viewer.Child(root, "Customer");
        await Viewer.Expand(session, customer);
        var name = Viewer.Child(customer, "Name");

        order.Customer.Name = "B";
        await session.Explorer.RefreshAsync(name, RefreshScope.Node, CancellationToken.None);

        var report = DiagnosticsReportBuilder.BuildMarkdown("test", root);

        Assert.Contains("最耗时的读取", report);
        Assert.Contains("变化最多的节点", report);
        Assert.Contains("变化次数", report);
    }

    [Fact]
    public async Task BuildMarkdown_SensitiveNode_ShowsMaskNeverRawValue()
    {
        await using var session = Viewer.Start(new Credentials());
        var root = session.Root!;
        await Viewer.Expand(session, root);
        var password = Viewer.Child(root, "Password");
        Assert.Equal(ValueDisplay.MaskedText, password.Display.Text);

        var report = DiagnosticsReportBuilder.BuildMarkdown("secrets", root);

        Assert.Contains("[掩码]", report);
        Assert.DoesNotContain("P@ssw0rd", report); // raw secret must never reach the report
        Assert.DoesNotContain("masked-by-attribute", report);
    }
}
