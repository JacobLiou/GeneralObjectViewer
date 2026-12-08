using System.Net;
using ObjectViewer.Core.Graph;
using Xunit;

namespace ObjectViewer.Core.Tests;

/// <summary>
/// Regression: DateTime.Date is a self-typed member returning a *new* boxed instance
/// each call. Reference-identity cycle detection can never catch it (value types are
/// untracked per FR-063), so DateTime expanded as a plain object recursed until the
/// depth cap. Scalar types now render as leaves.
/// </summary>
public sealed class ScalarAdapterTests
{
    [Fact]
    public async Task DateTime_Root_IsLeaf()
    {
        await using var session = Viewer.Start(new DateTime(2026, 12, 8, 10, 30, 0, DateTimeKind.Utc));
        var root = session.Root!;

        Assert.False(root.CanExpand);
        Assert.Equal(ObjectValueKind.Primitive, root.ValueKind);
        Assert.Contains("2026-12-08", root.Display.Text);
        Assert.Contains("Utc", root.Display.Text);
    }

    [Fact]
    public async Task DateTime_Member_StaysLeaf_NoRecursion()
    {
        var holder = new { LastServiceAt = new DateTime(2026, 12, 8, 10, 30, 0, DateTimeKind.Local) };
        await using var session = Viewer.Start(holder);
        var root = await Viewer.Expand(session, session.Root!);

        var member = Viewer.Child(root, "LastServiceAt");
        Assert.False(member.CanExpand);
        Assert.Equal(ObjectValueKind.Primitive, member.ValueKind);
        Assert.Contains("2026-12-08", member.Display.Text);
    }

    [Fact]
    public async Task NullableDateTime_Member_StaysLeaf()
    {
        var holder = new { When = (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        await using var session = Viewer.Start(holder);
        var root = await Viewer.Expand(session, session.Root!);

        var member = Viewer.Child(root, "When");
        Assert.False(member.CanExpand);
        Assert.Contains("2026-01-01", member.Display.Text);
    }

    [Fact]
    public async Task DateTimeOffset_Date_DoesNotChainIntoDateTime()
    {
        // DateTimeOffset.Date / .DateTime are self-typed-adjacent members; as leaves
        // they cannot recurse at all.
        var holder = new { Timestamp = new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.FromHours(8)) };
        await using var session = Viewer.Start(holder);
        var root = await Viewer.Expand(session, session.Root!);

        var member = Viewer.Child(root, "Timestamp");
        Assert.False(member.CanExpand);
        Assert.Contains("+08:00", member.Display.Text);
    }

    [Theory]
    [InlineData(typeof(DateOnly))]
    [InlineData(typeof(TimeOnly))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(Uri))]
    [InlineData(typeof(Version))]
    [InlineData(typeof(IPAddress))]
    [InlineData(typeof(CancellationToken))]
    [InlineData(typeof(Type))]
    public async Task ScalarTypes_Members_AreLeaves(Type memberType)
    {
        object value = memberType.Name switch
        {
            nameof(DateOnly) => new DateOnly(2026, 12, 8),
            nameof(TimeOnly) => new TimeOnly(10, 30, 15),
            nameof(TimeSpan) => TimeSpan.FromMinutes(90),
            nameof(Guid) => Guid.Parse("11111111-2222-3333-4444-555555555555"),
            nameof(Uri) => new Uri("https://example.test/x"),
            nameof(Version) => new Version(2, 1, 0),
            nameof(IPAddress) => IPAddress.Parse("::1"),
            nameof(CancellationToken) => new CancellationToken(canceled: true),
            nameof(Type) => typeof(List<int>),
            _ => throw new InvalidOperationException(memberType.Name),
        };
        var holder = new { Value = value };
        await using var session = Viewer.Start(holder);
        var root = await Viewer.Expand(session, session.Root!);

        var member = Viewer.Child(root, "Value");
        Assert.False(member.CanExpand);
        Assert.Equal(ObjectValueKind.Primitive, member.ValueKind);
        Assert.NotEqual("{" + memberType.Name + "}", member.Display.Text);
    }

    [Fact]
    public async Task Type_Value_ShowsFriendlyTypeName()
    {
        await using var session = Viewer.Start(typeof(Dictionary<string, int>));
        var root = session.Root!;

        Assert.False(root.CanExpand);
        Assert.Contains("Dictionary", root.Display.Text);
    }

    [Fact]
    public async Task CancellationToken_ShowsState()
    {
        await using var session = Viewer.Start(new CancellationToken(canceled: true));
        Assert.Equal("Canceled", session.Root!.Display.Text);
    }
}
