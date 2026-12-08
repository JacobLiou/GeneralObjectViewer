using ObjectViewer.Core.DataSources;

namespace ObjectViewer.Extensions;

/// <summary>
/// Heuristic read-only guard (PRD FR-146): rejects queries whose statements do not
/// begin with a whitelisted keyword. This is a convenience rail, NOT a security
/// boundary — WITH can precede DML on some engines. Real write protection comes from
/// connecting with read-only credentials.
/// </summary>
internal static class ReadOnlyQueryGuard
{
    private static readonly HashSet<string> AllowedTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "with", "explain", "values", "pragma", "show", "describe", "table",
    };

    public static void Ensure(string sql)
    {
        var tokens = FirstTokenPerStatement(sql);
        if (tokens.Count == 0)
            throw new DataSourceException("查询语句为空");

        foreach (var token in tokens)
        {
            if (!AllowedTokens.Contains(token))
            {
                var detail = token.Length == 0 ? "非关键字开头的语句" : $"'{token}'";
                throw new DataSourceException(
                    $"只读模式仅允许 SELECT/WITH/EXPLAIN/VALUES/PRAGMA 查询(拒绝语句 {detail})。" +
                    "确需执行其他语句时,显式设置 RequireReadOnlyQuery = false。");
            }
        }
    }

    /// <summary>
    /// Returns the first keyword of each top-level statement, skipping comments and
    /// quoted literals; ';' starts a new statement. Statements not starting with a
    /// keyword yield "", which never matches the whitelist.
    /// </summary>
    private static List<string> FirstTokenPerStatement(string sql)
    {
        var tokens = new List<string>();
        var i = 0;
        var needToken = true;

        while (i < sql.Length)
        {
            var c = sql[i];

            // Comments
            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/'))
                    i++;
                i = Math.Min(i + 2, sql.Length);
                continue;
            }

            // Quoted literals / identifiers
            if (c is '\'' or '"' or '`' or '[')
            {
                i = SkipQuoted(sql, i, c);
                if (needToken)
                {
                    tokens.Add(string.Empty); // statement starts with a literal — not a keyword
                    needToken = false;
                }
                continue;
            }

            if (c == ';')
            {
                needToken = true;
                i++;
                continue;
            }

            if (needToken)
            {
                if (IsIdentifierStart(c))
                {
                    var start = i++;
                    while (i < sql.Length && IsIdentifierPart(sql[i]))
                        i++;
                    tokens.Add(sql[start..i]);
                    needToken = false;
                    continue;
                }
                if (!char.IsWhiteSpace(c))
                {
                    tokens.Add(string.Empty);
                    needToken = false;
                }
            }
            i++;
        }
        return tokens;

        static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_' || c == '#' || c == '@';
        static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#' or '@';
    }

    private static int SkipQuoted(string sql, int start, char opener)
    {
        var closer = opener == '[' ? ']' : opener;
        var i = start + 1;
        while (i < sql.Length)
        {
            if (sql[i] == closer)
            {
                if (i + 1 < sql.Length && sql[i + 1] == closer) // doubled-quote escape
                {
                    i += 2;
                    continue;
                }
                return i + 1;
            }
            i++;
        }
        return sql.Length;
    }
}
