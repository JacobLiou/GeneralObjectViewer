using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Search;
using ObjectViewer.TestModels;
using Xunit;

namespace ObjectViewer.Core.Tests;

public sealed class SearchTests
{
    [Fact]
    public async Task LoadedSearch_FindsNamesWithoutTriggeringLoads()
    {
        await using var session = Viewer.Start(SampleData.CreateOrder(itemCount: 10));
        var root = await Viewer.Expand(session, session.Root!);

        // Only the root level is loaded at this point.
        var results = NodeSearch.SearchLoaded(root, new SearchQuery("Items"));
        Assert.Single(results);
        Assert.Equal("Items", results[0].Node.Name);
        Assert.Equal(SearchField.Name, results[0].MatchedField);
        Assert.Equal(NodeLoadState.NotLoaded, Viewer.Child(root, "Items").LoadState); // no getters triggered
    }

    [Fact]
    public async Task LoadedSearch_FindsValuesAndPaths()
    {
        await using var session = Viewer.Start(SampleData.CreateOrder(itemCount: 10));
        var root = await Viewer.Expand(session, session.Root!);

        var byValue = NodeSearch.SearchLoaded(root, new SearchQuery("20261112001"));
        Assert.Single(byValue);
        Assert.Equal("OrderId", byValue[0].Node.Name);

        var byPath = NodeSearch.SearchLoaded(root, new SearchQuery("$.Customer"));
        Assert.Contains(byPath, r => r.Node.Name == "Customer");
    }

    [Fact]
    public async Task LoadedSearch_MaskedValuesNeverMatchRawContent()
    {
        await using var session = Viewer.Start(SampleData.CreateCredentials());
        var root = await Viewer.Expand(session, session.Root!);

        Assert.Empty(NodeSearch.SearchLoaded(root, new SearchQuery("P@ssw0rd")));
        Assert.Empty(NodeSearch.SearchLoaded(root, new SearchQuery("eyJhbGci")));
        Assert.Single(NodeSearch.SearchLoaded(root, new SearchQuery("Password"))); // name is still searchable
    }

    [Fact]
    public async Task LoadedSearch_IgnoresPagingMarkers()
    {
        await using var session = Viewer.Start(Enumerable.Range(0, 150).ToList());
        var root = await Viewer.Expand(session, session.Root!);

        Assert.Equal(100, root.Children.Count(c => c.Kind == ObjectNodeKind.CollectionItem));
        var results = NodeSearch.SearchLoaded(root, new SearchQuery("[1")); // would match "[1xx]" items
        Assert.All(results, r => Assert.NotEqual(ObjectNodeKind.LoadMore, r.Node.Kind));
    }

    [Fact]
    public async Task DeepSearch_FindsUnloadedContent_WithoutLoadingTree()
    {
        await using var session = Viewer.Start(SampleData.CreateOrder(itemCount: 10));
        var root = await Viewer.Expand(session, session.Root!); // root only

        var service = new DeepSearchService(session);
        var result = await service.SearchAsync(new SearchQuery("SerialNumber"), DeepSearchOptions.Default, CancellationToken.None);

        Assert.NotEmpty(result.Matches);
        Assert.Contains(result.Matches, m => m.Name == "SerialNumber");
        Assert.All(result.Matches, m => Assert.StartsWith("$.Items", m.Path.ToDisplayPath()));

        // The live tree must stay untouched.
        Assert.Equal(NodeLoadState.NotLoaded, Viewer.Child(root, "Items").LoadState);
    }

    [Fact]
    public async Task DeepSearch_RespectsNodeBudgetAndReportsTruncation()
    {
        await using var session = Viewer.Start(SampleData.CreateOrder(itemCount: 500));
        _ = await Viewer.Expand(session, session.Root!);

        var service = new DeepSearchService(session);
        var options = new DeepSearchOptions(MaximumDepth: 8, MaximumNodes: 5, MaximumItemsPerCollection: 100);
        var result = await service.SearchAsync(new SearchQuery("a"), options, CancellationToken.None);

        Assert.True(result.Truncated);
        Assert.True(result.NodesVisited <= 6);
    }

    [Fact]
    public async Task DeepSearch_SensitiveValuesAreNotMatched()
    {
        await using var session = Viewer.Start(SampleData.CreateCredentials());
        _ = await Viewer.Expand(session, session.Root!);

        var service = new DeepSearchService(session);
        var result = await service.SearchAsync(new SearchQuery("P@ssw0rd"), DeepSearchOptions.Default, CancellationToken.None);
        Assert.DoesNotContain(result.Matches, m => m.ValueText.Contains("P@ssw0rd", StringComparison.Ordinal));

        result = await service.SearchAsync(new SearchQuery("Password"), DeepSearchOptions.Default, CancellationToken.None);
        Assert.Contains(result.Matches, m => m.Name == "Password"); // name matching is allowed
    }

    [Fact]
    public async Task DeepSearch_DoesNotRecurseInfinitelyOnCycles()
    {
        await using var session = Viewer.Start(SampleData.CreateDog());
        var service = new DeepSearchService(session);
        var result = await service.SearchAsync(new SearchQuery("Lucky"), DeepSearchOptions.Default, CancellationToken.None);

        Assert.NotEmpty(result.Matches);
        Assert.True(result.NodesVisited < 20); // dog <-> owner cycle terminates quickly
    }

    // ---------- Filter syntax (name:/value:/type:/path:/editable:/changed:/error:/sensitive:) ----------

    [Fact]
    public void Parser_KeyAndStateTokens()
    {
        var filter = SearchQueryParser.Parse("name:Temp type:DateTime editable:true");
        Assert.Equal("Temp", filter.Name);
        Assert.Equal("DateTime", filter.Type);
        Assert.True(filter.Editable);
        Assert.True(filter.HasStateFilter);
        Assert.True(filter.HasKeyFilter);
        Assert.Equal(string.Empty, filter.FreeText);
    }

    [Fact]
    public void Parser_FreeTextStaysCompatibleWithPlainQueries()
    {
        var plain = SearchQueryParser.Parse("hello world");
        Assert.Equal(new LoadedSearchFilter(FreeText: "hello world"), plain);

        var empty = SearchQueryParser.Parse("");
        Assert.True(empty.IsEmpty);

        var mixed = SearchQueryParser.Parse("loose name:Temp");
        Assert.Equal("Temp", mixed.Name);
        Assert.Equal("loose", mixed.FreeText);
    }

    [Fact]
    public void Parser_UnknownAndMalformedTokensFallBackToText()
    {
        var filter = SearchQueryParser.Parse("editable:maybe nonsense:1 name:ok");
        Assert.Null(filter.Editable);            // malformed boolean → not a filter
        Assert.Equal("ok", filter.Name);
        Assert.Equal("editable:maybe nonsense:1", filter.FreeText);
    }

    [Fact]
    public void Parser_BooleanAliases()
    {
        Assert.True(SearchQueryParser.Parse("changed:yes").Changed);
        Assert.False(SearchQueryParser.Parse("error:no").Error);
        Assert.True(SearchQueryParser.Parse("sensitive:TRUE").Sensitive); // case-insensitive
    }

    [Fact]
    public async Task LoadedSearch_StateFilters()
    {
        var machine = new EditableMachine();
        var options = Viewer.Invariant(o => o with { EditPolicy = EditPolicyMode.PublicSetters });
        await using var session = Viewer.Start(machine, options: options);
        var root = await Viewer.Expand(session, session.Root!);
        await session.Explorer.WriteAsync(Viewer.Child(root, "Speed"), "2400", CancellationToken.None);

        var editable = NodeSearch.SearchLoaded(root, SearchQueryParser.Parse("editable:true"));
        Assert.Contains(editable, r => r.Node.Name == "Speed");
        Assert.DoesNotContain(editable, r => r.Node.Name == "ReadOnlyLabel");

        var notEditable = NodeSearch.SearchLoaded(root, SearchQueryParser.Parse("editable:false"));
        Assert.Contains(notEditable, r => r.Node.Name == "ReadOnlyLabel");

        var changed = NodeSearch.SearchLoaded(root, SearchQueryParser.Parse("changed:true"));
        Assert.Contains(changed, r => r.Node.Name == "Speed");

        var sensitive = NodeSearch.SearchLoaded(root, SearchQueryParser.Parse("sensitive:true"));
        Assert.Contains(sensitive, r => r.Node.Name == "ApiKey");
        Assert.DoesNotContain(sensitive, r => r.Node.Name == "Speed");
    }

    [Fact]
    public async Task LoadedSearch_KeyFiltersCombineWithAnd()
    {
        await using var session = Viewer.Start(SampleData.CreateOrder(itemCount: 2));
        var root = await Viewer.Expand(session, session.Root!);

        var both = NodeSearch.SearchLoaded(root, SearchQueryParser.Parse("name:Items type:List"));
        Assert.Single(both);
        Assert.Equal("Items", both[0].Node.Name);

        // Name matches but the type text does not contain "Dictionary" → no results.
        var none = NodeSearch.SearchLoaded(root, SearchQueryParser.Parse("name:Items type:Dictionary"));
        Assert.Empty(none);
    }

    [Fact]
    public async Task DeepSearch_SupportsKeyAndSensitiveFilters()
    {
        await using var session = Viewer.Start(new Credentials());
        var service = new DeepSearchService(session);

        var byType = await service.SearchAsync(
            SearchQueryParser.Parse("type:String"), DeepSearchOptions.Default, CancellationToken.None);
        Assert.NotEmpty(byType.Matches);

        var sensitiveOnly = await service.SearchAsync(
            SearchQueryParser.Parse("sensitive:true"), DeepSearchOptions.Default, CancellationToken.None);
        Assert.NotEmpty(sensitiveOnly.Matches);
        Assert.All(sensitiveOnly.Matches, m => Assert.Equal("••••••", m.ValueText)); // masked, never raw

        var nonSensitive = await service.SearchAsync(
            SearchQueryParser.Parse("sensitive:false name:UserName"), DeepSearchOptions.Default, CancellationToken.None);
        Assert.Single(nonSensitive.Matches);
        Assert.Equal("UserName", nonSensitive.Matches[0].Name);
    }
}
