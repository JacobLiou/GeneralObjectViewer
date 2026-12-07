using ObjectViewer.Core.Graph;

namespace ObjectViewer.Core.Search;

public enum SearchField
{
    Name = 1,
    Value = 2,
    Type = 4,
    Path = 8,
    All = Name | Value | Type | Path,
}

/// <summary>Search input; matching is a case-insensitive contains on the chosen fields.</summary>
public sealed record SearchQuery(
    string Text,
    SearchField Fields = SearchField.All,
    StringComparison Comparison = StringComparison.OrdinalIgnoreCase);

/// <summary>A match inside the live, loaded tree (PRD FR-090/091).</summary>
public sealed record SearchResult(ObjectNode Node, SearchField MatchedField);

public static class NodeSearch
{
    /// <summary>
    /// Searches only already-loaded nodes; never triggers getters, loads or enumeration
    /// (V0.2 acceptance #1). Matching consumes masked display data only (NFR-023).
    /// </summary>
    public static IReadOnlyList<SearchResult> SearchLoaded(ObjectNode root, SearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(root);
        var results = new List<SearchResult>();
        if (string.IsNullOrEmpty(query.Text))
            return results;

        Walk(root, query, results);
        return results;

        static void Walk(ObjectNode node, SearchQuery query, List<SearchResult> results)
        {
            foreach (var child in node.Children)
            {
                if (child.Kind is ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading)
                    continue;

                var field = Match(child, query);
                if (field is not null)
                    results.Add(new SearchResult(child, field.Value));

                Walk(child, query, results);
            }
        }
    }

    /// <summary>
    /// Filtered search over loaded nodes: text conditions (name:/value:/type:/path: plus
    /// free text) AND with state conditions (editable:/changed:/error:/sensitive:).
    /// State conditions observe the same lazy invariants — no getters are triggered.
    /// </summary>
    public static IReadOnlyList<SearchResult> SearchLoaded(ObjectNode root, LoadedSearchFilter filter)
    {
        ArgumentNullException.ThrowIfNull(root);
        var results = new List<SearchResult>();
        if (filter.IsEmpty)
            return results;

        Walk(root, filter, results);
        return results;

        static void Walk(ObjectNode node, LoadedSearchFilter filter, List<SearchResult> results)
        {
            foreach (var child in node.Children)
            {
                if (child.Kind is ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading)
                    continue;

                if (Matches(child, filter, out var field))
                    results.Add(new SearchResult(child, field));

                Walk(child, filter, results);
            }
        }
    }

    /// <summary>AND-combined matching; all text matching uses masked display data only (NFR-023).</summary>
    internal static bool Matches(ObjectNode node, LoadedSearchFilter filter, out SearchField matchedField)
    {
        matchedField = SearchField.Name;
        var comparison = StringComparison.OrdinalIgnoreCase;

        if (filter.Editable is not null && node.CanEdit != filter.Editable)
            return false;
        if (filter.Changed is not null && node.HasChanged != filter.Changed)
            return false;
        if (filter.Error is not null && (node.Error is not null || node.Kind == ObjectNodeKind.Error) != filter.Error)
            return false;
        if (filter.Sensitive is not null && node.IsSensitive != filter.Sensitive)
            return false;

        if (filter.Name is not null && !node.Name.Contains(filter.Name, comparison))
            return false;
        if (filter.Value is not null && !node.Display.Text.Contains(filter.Value, comparison))
            return false;
        if (filter.Type is not null && !node.Display.TypeText.Contains(filter.Type, comparison))
            return false;
        if (filter.Path is not null && !node.Path.ToDisplayPath().Contains(filter.Path, comparison))
            return false;

        if (filter.FreeText.Length > 0)
        {
            if (node.Name.Contains(filter.FreeText, comparison))
                matchedField = SearchField.Name;
            else if (node.Display.Text.Contains(filter.FreeText, comparison))
                matchedField = SearchField.Value;
            else if (node.Display.TypeText.Contains(filter.FreeText, comparison))
                matchedField = SearchField.Type;
            else if (node.Path.ToDisplayPath().Contains(filter.FreeText, comparison))
                matchedField = SearchField.Path;
            else
                return false;
        }
        else if (filter.Name is not null)
        {
            matchedField = SearchField.Name;
        }
        else if (filter.Value is not null)
        {
            matchedField = SearchField.Value;
        }
        else if (filter.Type is not null)
        {
            matchedField = SearchField.Type;
        }
        else if (filter.Path is not null)
        {
            matchedField = SearchField.Path;
        }

        return true;
    }

    private static SearchField? Match(ObjectNode node, SearchQuery query)
    {
        if (query.Fields.HasFlag(SearchField.Name)
            && node.Name.Contains(query.Text, query.Comparison))
            return SearchField.Name;

        if (query.Fields.HasFlag(SearchField.Value)
            && node.Display.Text.Contains(query.Text, query.Comparison))
            return SearchField.Value;

        if (query.Fields.HasFlag(SearchField.Type)
            && node.Display.TypeText.Contains(query.Text, query.Comparison))
            return SearchField.Type;

        if (query.Fields.HasFlag(SearchField.Path)
            && node.Path.ToDisplayPath().Contains(query.Text, query.Comparison))
            return SearchField.Path;

        return null;
    }
}
