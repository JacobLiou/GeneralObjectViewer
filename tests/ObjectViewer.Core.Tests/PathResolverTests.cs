using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Paths;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class PathResolverTests
{
    private static Order NewOrder()
        => new()
        {
            Customer = new Customer { Name = "ACME", Address = new Address() },
            Items = [new OrderItem { ItemId = 1, SerialNumber = "SN-1" }],
        };

    // ---------- Resolve (FR-071/074: the read primitive for Watch / diff navigation) ----------

    [Fact]
    public async Task Resolve_MemberChain()
    {
        await using var session = Viewer.Start(NewOrder());
        var path = ObjectPath.RootPath
            .Append(new MemberSegment("Customer"))
            .Append(new MemberSegment("Name"));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Resolved, result.Status);
        Assert.Null(result.InvalidReason);
        Assert.Contains("ACME", result.FormattedValue);
    }

    [Fact]
    public async Task Resolve_CollectionIndex()
    {
        await using var session = Viewer.Start(NewOrder());
        var path = ObjectPath.RootPath
            .Append(new MemberSegment("Items"))
            .Append(new IndexSegment([0]))
            .Append(new MemberSegment("SerialNumber"));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Resolved, result.Status);
        Assert.Contains("SN-1", result.FormattedValue);
    }

    [Fact]
    public async Task Resolve_MultidimensionalArrayIndex()
    {
        var grid = new int[2, 3];
        grid[1, 2] = 7;
        await using var session = Viewer.Start(grid);
        var path = ObjectPath.RootPath.Append(new IndexSegment([1, 2]));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Resolved, result.Status);
        Assert.Equal("7", result.FormattedValue);
    }

    [Fact]
    public async Task Resolve_DictionaryKey()
    {
        var dictionary = new Dictionary<string, object> { ["alpha"] = 42, ["beta"] = "x" };
        await using var session = Viewer.Start(dictionary);

        var alpha = ObjectPathResolver.Resolve(session, ObjectPath.RootPath.Append(new DictionaryKeySegment("alpha")));
        Assert.Equal(ObjectPathResolutionStatus.Resolved, alpha.Status);
        Assert.Equal("42", alpha.FormattedValue);

        var beta = ObjectPathResolver.Resolve(session, ObjectPath.RootPath.Append(new DictionaryKeySegment("beta")));
        Assert.Equal(ObjectPathResolutionStatus.Resolved, beta.Status);
        Assert.Contains("x", beta.FormattedValue);
    }

    [Fact]
    public async Task Resolve_RootPath()
    {
        await using var session = Viewer.Start(NewOrder());

        var result = ObjectPathResolver.Resolve(session, ObjectPath.RootPath);

        Assert.Equal(ObjectPathResolutionStatus.Resolved, result.Status);
        Assert.Null(result.InvalidReason);
    }

    [Fact]
    public async Task Resolve_SensitiveMember_ReturnsMaskNeverRawValue()
    {
        await using var session = Viewer.Start(new Credentials());
        var path = ObjectPath.RootPath.Append(new MemberSegment("Password"));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Resolved, result.Status);
        Assert.True(result.IsSensitive);
        Assert.Equal(Formatting.ValueDisplay.MaskedText, result.FormattedValue);
        Assert.DoesNotContain("P@ssw0rd", result.FormattedValue ?? string.Empty);
    }

    // ---------- Invalid reasons (Watch 必须能解释路径失效) ----------

    [Fact]
    public async Task Resolve_MissingMember_Explains()
    {
        await using var session = Viewer.Start(new Order());
        var path = ObjectPath.RootPath.Append(new MemberSegment("DoesNotExist"));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Invalid, result.Status);
        Assert.NotNull(result.InvalidReason);
        Assert.Contains("DoesNotExist", result.InvalidReason);
    }

    [Fact]
    public async Task Resolve_IndexOutOfRange_Explains()
    {
        await using var session = Viewer.Start(NewOrder());
        var path = ObjectPath.RootPath.Append(new MemberSegment("Items")).Append(new IndexSegment([5]));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Invalid, result.Status);
        Assert.Contains("超出范围", result.InvalidReason);
    }

    [Fact]
    public async Task Resolve_DictionaryKeyRemoved_Explains()
    {
        var dictionary = new Dictionary<string, int> { ["a"] = 1 };
        await using var session = Viewer.Start(dictionary);
        var path = ObjectPath.RootPath.Append(new DictionaryKeySegment("a"));

        Assert.Equal(ObjectPathResolutionStatus.Resolved, ObjectPathResolver.Resolve(session, path).Status);

        dictionary.Remove("a");

        var result = ObjectPathResolver.Resolve(session, path);
        Assert.Equal(ObjectPathResolutionStatus.Invalid, result.Status);
        Assert.NotNull(result.InvalidReason);
    }

    [Fact]
    public async Task Resolve_NullIntermediate_Explains()
    {
        await using var session = Viewer.Start(new Order()); // Customer is null
        var path = ObjectPath.RootPath.Append(new MemberSegment("Customer")).Append(new MemberSegment("Name"));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Invalid, result.Status);
        Assert.Contains("null", result.InvalidReason);
    }

    [Fact]
    public async Task Resolve_ThrowingGetter_Explains()
    {
        await using var session = Viewer.Start(new Device());
        var path = ObjectPath.RootPath.Append(new MemberSegment("ThrowingProp"));

        var result = ObjectPathResolver.Resolve(session, path);

        Assert.Equal(ObjectPathResolutionStatus.Invalid, result.Status);
        Assert.Contains("ThrowingProp", result.InvalidReason);
    }

    // ---------- Stable path round trip (FR-074) ----------

    [Fact]
    public async Task TryParseStablePath_RoundTripsMembersIndexesAndKeys()
    {
        var path = ObjectPath.RootPath
            .Append(new MemberSegment("Items"))
            .Append(new IndexSegment([12]))
            .Append(new MemberSegment("SerialNumber"));

        Assert.True(ObjectPathResolver.TryParseStablePath(path.ToStablePath(), out var parsed));
        Assert.Equal(path.ToStablePath(), parsed.ToStablePath());
    }

    [Fact]
    public async Task TryParseStablePath_RootAndMalformedInputs()
    {
        Assert.True(ObjectPathResolver.TryParseStablePath("ovp1:/root", out var root));
        Assert.Equal(ObjectPath.RootPath.ToStablePath(), root.ToStablePath());

        Assert.False(ObjectPathResolver.TryParseStablePath("$.Items[0]", out _)); // display path, not stable
        Assert.False(ObjectPathResolver.TryParseStablePath(null, out _));
        Assert.False(ObjectPathResolver.TryParseStablePath("ovp1:/root/member:", out _)); // empty content
        Assert.False(ObjectPathResolver.TryParseStablePath("ovp2:/root", out _)); // unknown version
    }

    [Fact]
    public async Task TryParseStablePath_MultidimensionalIndexAndSynthetic()
    {
        var index2d = ObjectPath.RootPath.Append(new IndexSegment([1, 2]));
        Assert.True(ObjectPathResolver.TryParseStablePath(index2d.ToStablePath(), out var parsed2d));
        Assert.Equal(index2d.ToStablePath(), parsed2d.ToStablePath());

        var synthetic = ObjectPath.RootPath.Append(new SyntheticSegment("loadmore", "17"));
        Assert.True(ObjectPathResolver.TryParseStablePath(synthetic.ToStablePath(), out var parsedSynthetic));
        Assert.Equal(synthetic.ToStablePath(), parsedSynthetic.ToStablePath());
    }

}
