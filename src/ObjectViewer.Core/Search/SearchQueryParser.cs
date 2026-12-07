namespace ObjectViewer.Core.Search;

/// <summary>
/// Parsed filter for the loaded-tree search. Text conditions (name:, value:, type:,
/// path:) combine with AND; state conditions (editable:/changed:/error:/sensitive:)
/// also AND in. Unprefixed tokens stay free text matched against any field, so plain
/// queries behave exactly like the classic search (FR-090~095).
/// </summary>
public sealed record LoadedSearchFilter(
    string? Name = null,
    string? Value = null,
    string? Type = null,
    string? Path = null,
    bool? Editable = null,
    bool? Changed = null,
    bool? Error = null,
    bool? Sensitive = null,
    string FreeText = "")
{
    public bool HasStateFilter
        => Editable is not null || Changed is not null || Error is not null || Sensitive is not null;

    public bool HasKeyFilter
        => Name is not null || Value is not null || Type is not null || Path is not null;

    public bool IsEmpty
        => !HasKeyFilter && !HasStateFilter && FreeText.Length == 0;
}

/// <summary>
/// Parses the simple diagnostic query syntax: <c>name:Temperature type:DateTime
/// editable:true changed:true error:true sensitive:true</c>. Unknown tokens and
/// malformed boolean values fall back to free text instead of failing, so the
/// parser can never make a query unsearchable. Deliberately not a full expression
/// evaluator (PRD non-goal: 任意 C# 表达式执行).
/// </summary>
public static class SearchQueryParser
{
    public static LoadedSearchFilter Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return new LoadedSearchFilter();

        string? name = null, value = null, type = null, path = null;
        bool? editable = null, changed = null, error = null, sensitive = null;
        var free = new List<string>();

        foreach (var token in input.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = token.IndexOf(':');
            if (separator > 0 && separator < token.Length - 1)
            {
                var key = token[..separator].ToLowerInvariant();
                var val = token[(separator + 1)..];
                switch (key)
                {
                    case "name":
                        name = val;
                        continue;
                    case "value":
                        value = val;
                        continue;
                    case "type":
                        type = val;
                        continue;
                    case "path":
                        path = val;
                        continue;
                    case "editable" when TryParseBoolean(val, out var parsedEditable):
                        editable = parsedEditable;
                        continue;
                    case "changed" when TryParseBoolean(val, out var parsedChanged):
                        changed = parsedChanged;
                        continue;
                    case "error" when TryParseBoolean(val, out var parsedError):
                        error = parsedError;
                        continue;
                    case "sensitive" when TryParseBoolean(val, out var parsedSensitive):
                        sensitive = parsedSensitive;
                        continue;
                }
            }

            // Unknown key or malformed boolean value: treat as free text.
            free.Add(token);
        }

        return new LoadedSearchFilter(
            name, value, type, path, editable, changed, error, sensitive,
            string.Join(" ", free));
    }

    private static bool TryParseBoolean(string text, out bool value)
    {
        switch (text.ToLowerInvariant())
        {
            case "true":
            case "yes":
                value = true;
                return true;
            case "false":
            case "no":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }
}
