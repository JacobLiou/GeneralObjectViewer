using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using ObjectViewer.Core.DataSources;

namespace ObjectViewer.Extensions;

/// <summary>
/// A user-submitted database query to import (PRD FR-146). The connection string is
/// sensitive: it travels inside the descriptor payload only — it is never copied into
/// <see cref="DataSourceOrigin.Location"/>, exceptions or display text.
/// </summary>
public sealed record DatabaseQueryRequest(
    string ProviderName,
    string ConnectionString,
    string QueryText,
    string? RootName = null,
    IReadOnlyDictionary<string, object?>? Parameters = null,
    bool RequireReadOnlyQuery = true,
    int CommandTimeoutSeconds = 30)
{
    internal const string SourceKind = "dbquery";

    /// <summary>Safe display label: carries the provider name only, never the connection string.</summary>
    internal string SafeLocation => $"dbquery://{ProviderName}";
}

/// <summary>Column metadata captured alongside the materialized rows.</summary>
public sealed record DbColumnInfo(string Name, string DataTypeName);

/// <summary>
/// One-shot materialized query result (FR-142): rows become string-keyed dictionaries
/// consumed by the existing dictionary adapter, so masking, paging and snapshot rules
/// apply unchanged (FR-145). Each row is a fresh dictionary — no live DB ties.
/// </summary>
public sealed class DatabaseQueryResult
{
    public required string Provider { get; init; }
    public required string Query { get; init; }
    public required IReadOnlyList<DbColumnInfo> Columns { get; init; }
    public required IReadOnlyList<Dictionary<string, object?>> Rows { get; init; }
    public required int RowCount { get; init; }
    public required bool Truncated { get; init; }
    public required TimeSpan Elapsed { get; init; }
    public required DateTimeOffset LoadedAtUtc { get; init; }
}

/// <summary>
/// Generic ADO.NET query provider: executes the user-submitted query through a
/// <see cref="DbProviderFactory"/> and materializes the first result set. Register one
/// instance per database engine — the DB matrix is "any ADO.NET factory + this type"
/// rather than a fixed enum (PRD §13.10).
/// </summary>
public class AdoNetDataSourceProvider : IObjectDataSourceProvider
{
    private readonly DbProviderFactory _factory;
    private readonly IReadOnlyList<string> _names;

    /// <param name="providerName">Primary name matched against <see cref="DatabaseQueryRequest.ProviderName"/> (case-insensitive).</param>
    /// <param name="factory">ADO.NET provider factory, e.g. <c>SqliteFactory.Instance</c> or <c>SqlClientFactory.Instance</c>.</param>
    /// <param name="aliases">Optional additional accepted provider names.</param>
    public AdoNetDataSourceProvider(string providerName, DbProviderFactory factory, params string[] aliases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        ProviderName = providerName;
        _names = [providerName, .. aliases];
    }

    public string ProviderName { get; }

    public string Name => $"DB:{ProviderName}";

    /// <summary>Query imports have no file extensions.</summary>
    public IReadOnlyList<string> SupportedExtensions => [];

    public bool CanHandle(DataSourceDescriptor descriptor)
        => descriptor.SourceKind == DatabaseQueryRequest.SourceKind
           && descriptor.Payload is DatabaseQueryRequest request
           && _names.Contains(request.ProviderName, StringComparer.OrdinalIgnoreCase);

    public async Task<DataSourceLoadResult> LoadAsync(
        DataSourceDescriptor descriptor,
        DataSourceLoadOptions options,
        CancellationToken cancellationToken)
    {
        if (descriptor.Payload is not DatabaseQueryRequest request)
            throw new DataSourceException("数据库查询数据源需要 DatabaseQueryRequest 载荷");
        if (string.IsNullOrWhiteSpace(request.QueryText))
            throw new DataSourceException("查询语句为空");
        if (request.RequireReadOnlyQuery)
            ReadOnlyQueryGuard.Ensure(request.QueryText);

        await using var connection = _factory.CreateConnection()
            ?? throw new DataSourceException($"{ProviderName} 驱动无法创建连接");
        connection.ConnectionString = request.ConnectionString;
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Deliberately generic: never echo the connection string into the message (FR-146).
            throw new DataSourceException($"无法连接数据库 ({ProviderName}): {ex.Message}", ex);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = request.QueryText;
        if (request.CommandTimeoutSeconds > 0)
            command.CommandTimeout = request.CommandTimeoutSeconds;
        if (request.Parameters is { } parameters)
        {
            foreach (var (name, value) in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
        }

        var started = Stopwatch.GetTimestamp();
        DbDataReader reader;
        try
        {
            reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DataSourceException($"查询执行失败: {ex.Message}", ex);
        }

        IReadOnlyList<DbColumnInfo> columns;
        var rows = new List<Dictionary<string, object?>>();
        var truncated = false;
        await using (reader.ConfigureAwait(false))
        {
            columns = ReadColumns(reader);
            var names = DeduplicateNames(columns);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count >= options.MaximumItems)
                {
                    truncated = true;
                    break;
                }

                var row = new Dictionary<string, object?>(names.Length, StringComparer.Ordinal);
                for (var i = 0; i < names.Length; i++)
                    row[names[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
        }

        var result = new DatabaseQueryResult
        {
            Provider = ProviderName,
            Query = request.QueryText,
            Columns = columns,
            Rows = rows,
            RowCount = rows.Count,
            Truncated = truncated,
            Elapsed = Stopwatch.GetElapsedTime(started),
            LoadedAtUtc = DateTimeOffset.UtcNow,
        };

        return new DataSourceLoadResult(
            request.RootName ?? "query",
            result,
            typeof(DatabaseQueryResult),
            new DataSourceOrigin(Name, descriptor.Location, SizeBytes: 0, DateTimeOffset.UtcNow));
    }

    private static IReadOnlyList<DbColumnInfo> ReadColumns(DbDataReader reader)
    {
        var columns = new DbColumnInfo[reader.FieldCount];
        for (var i = 0; i < columns.Length; i++)
        {
            string typeName;
            try
            {
                typeName = reader.GetDataTypeName(i);
            }
            catch
            {
                try { typeName = reader.GetFieldType(i)?.Name ?? "?"; }
                catch { typeName = "?"; }
            }
            columns[i] = new DbColumnInfo(reader.GetName(i), typeName);
        }
        return columns;
    }

    /// <summary>SELECT can emit duplicate column names; suffix repeats so row keys stay unique.</summary>
    private static string[] DeduplicateNames(IReadOnlyList<DbColumnInfo> columns)
    {
        var names = new string[columns.Count];
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < names.Length; i++)
        {
            var name = columns[i].Name;
            if (seen.TryGetValue(name, out var count))
            {
                count++;
                seen[name] = count;
                name = $"{name}#{count}";
            }
            else
            {
                seen[name] = 1;
            }
            names[i] = name;
        }
        return names;
    }
}

/// <summary>Built-in SQLite provider backed by <see cref="SqliteFactory"/>.</summary>
public sealed class SqliteDataSourceProvider : AdoNetDataSourceProvider
{
    public SqliteDataSourceProvider()
        : base("sqlite", SqliteFactory.Instance, "sqlite3", "microsoft.data.sqlite")
    {
    }
}
