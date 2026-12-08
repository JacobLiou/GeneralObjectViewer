using Microsoft.Data.Sqlite;
using ObjectViewer.Core.DataSources;
using ObjectViewer.Core.Graph;
using ObjectViewer.Extensions;
using Xunit;

namespace ObjectViewer.Extensions.Tests;

public sealed class DatabaseImportTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"ov-import-{Guid.NewGuid():N}.db");

    public DatabaseImportTests()
    {
        Seed();
    }

    public void Dispose()
    {
        try { File.Delete(_dbPath); }
        catch { /* best-effort cleanup */ }
    }

    private string ConnectionString => $"Data Source={_dbPath}";

    private void Seed()
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE devices (
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                temperature REAL,
                apiKey TEXT,
                payload BLOB,
                note TEXT
            );
            INSERT INTO devices (name, temperature, apiKey, payload, note) VALUES
                ('gripper', 42.5, 'sk-live-123', X'0102FF', 'ok'),
                ('scanner', -3.25, 'sk-live-456', X'AA', NULL),
                ('camera', NULL, NULL, NULL, 'idle');
            CREATE TABLE logs (id INTEGER PRIMARY KEY, message TEXT);
            """;
        command.ExecuteNonQuery();
    }

    private DatabaseQueryRequest Query(string sql, string? rootName = null,
        IReadOnlyDictionary<string, object?>? parameters = null, bool requireReadOnly = true)
        => new("sqlite", ConnectionString, sql, rootName, parameters, RequireReadOnlyQuery: requireReadOnly);

    [Fact]
    public async Task Sqlite_Query_MaterializesRowsWithNativeTypes()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(Query("select * from devices order by id", "devices"));

        Assert.Equal("DB:sqlite", result.Origin.Format);
        var payload = Assert.IsType<DatabaseQueryResult>(result.Value);
        Assert.Equal("sqlite", payload.Provider);
        Assert.Equal(3, payload.RowCount);
        Assert.False(payload.Truncated);
        Assert.Equal(6, payload.Columns.Count);

        var first = payload.Rows[0];
        Assert.Equal(1L, first["id"]);
        Assert.Equal("gripper", first["name"]);
        Assert.Equal(42.5, first["temperature"]);
        Assert.Equal("sk-live-123", first["apiKey"]);
        Assert.Equal(new byte[] { 0x01, 0x02, 0xFF }, Assert.IsType<byte[]>(first["payload"]));

        // NULL materializes as null; REAL NULL stays null.
        Assert.Null(payload.Rows[1]["note"]);
        Assert.Null(payload.Rows[2]["temperature"]);
    }

    [Fact]
    public async Task Sqlite_Parameters_AreBound()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(Query(
            "select name from devices where id = @id",
            parameters: new Dictionary<string, object?> { ["@id"] = 2 }));

        var payload = Assert.IsType<DatabaseQueryResult>(result.Value);
        Assert.Single(payload.Rows);
        Assert.Equal("scanner", payload.Rows[0]["name"]);
    }

    [Fact]
    public async Task Sqlite_RowBudget_Truncates()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(
            Query("select * from devices order by id"),
            new DataSourceLoadOptions(MaximumItems: 2));

        var payload = Assert.IsType<DatabaseQueryResult>(result.Value);
        Assert.Equal(2, payload.RowCount);
        Assert.True(payload.Truncated);
    }

    [Fact]
    public async Task Sqlite_DuplicateColumns_AreDeduplicated()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(Query("select 1 as x, 2 as x, 3 as X"));

        var payload = Assert.IsType<DatabaseQueryResult>(result.Value);
        var row = Assert.Single(payload.Rows);
        Assert.Equal(1L, row["x"]);
        Assert.Equal(2L, row["x#2"]);
        Assert.Equal(3L, row["X"]);
    }

    [Theory]
    [InlineData("delete from devices")]
    [InlineData("update devices set name = 'x'")]
    [InlineData("insert into devices (name) values ('x')")]
    [InlineData("drop table devices")]
    [InlineData("select 1; delete from devices")]
    [InlineData("-- harmless comment\ndelete from devices")]
    [InlineData("select ';' as semi; update devices set name = 'x'")]
    public async Task ReadOnlyGuard_RejectsNonQueryStatements(string sql)
    {
        var service = new DataSourceImportService();
        var ex = await Assert.ThrowsAsync<DataSourceException>(() => service.ImportQueryAsync(Query(sql)));
        Assert.Contains("只读", ex.Message);
        Assert.Equal(3, CountDevices()); // seed table untouched
    }

    [Theory]
    [InlineData("select 1")]
    [InlineData("select 'it''s ok'")]
    [InlineData("select \"quoted;ident\" from devices")]
    [InlineData("with t as (select 1) select * from t")]
    [InlineData("explain select * from devices")]
    [InlineData("pragma table_info(devices)")]
    [InlineData("values (1, 'a'), (2, 'b')")]
    public async Task ReadOnlyGuard_AllowsReadQueries(string sql)
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(Query(sql));
        Assert.IsType<DatabaseQueryResult>(result.Value);
    }

    [Fact]
    public async Task ReadOnlyGuard_CanBeBypassedExplicitly()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(
            Query("update devices set note = 'bumped' where id = 1; select note from devices where id = 1",
                requireReadOnly: false));
        Assert.IsType<DatabaseQueryResult>(result.Value);
    }

    [Fact]
    public async Task BadSql_Throws_WithoutLeakingConnectionString()
    {
        var service = new DataSourceImportService();
        var ex = await Assert.ThrowsAsync<DataSourceException>(
            () => service.ImportQueryAsync(Query("select * from missing_table")));
        Assert.Contains("查询执行失败", ex.Message);
        Assert.DoesNotContain(_dbPath, ex.Message);
        Assert.DoesNotContain("Data Source", ex.Message);
    }

    [Fact]
    public async Task Origin_Location_NeverContainsConnectionString()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(Query("select 1"));
        Assert.Equal("dbquery://sqlite", result.Origin.Location);
        Assert.DoesNotContain(_dbPath, result.Origin.Location);
        Assert.DoesNotContain("Data Source", result.Origin.Location);
    }

    [Fact]
    public async Task UnknownProvider_Throws()
    {
        var service = new DataSourceImportService();
        var ex = await Assert.ThrowsAsync<DataSourceException>(
            () => service.ImportQueryAsync(new DatabaseQueryRequest("db2", "x", "select 1")));
        Assert.Contains("db2", ex.Message);
    }

    [Fact]
    public async Task ImportedResult_Session_MasksSensitiveColumns()
    {
        var service = new DataSourceImportService();
        var result = await service.ImportQueryAsync(Query("select id, apiKey from devices where id = 1", "devices"));

        await using var session = ImportHarness.Start(result.Value);
        var root = await ImportHarness.Expand(session, session.Root!);

        var rows = root.Children.Single(c => c.Name == nameof(DatabaseQueryResult.Rows));
        var expandedRows = await ImportHarness.Expand(session, rows);
        var row0 = expandedRows.Children.Single(c => c.Kind == ObjectNodeKind.CollectionItem);
        var expandedRow = await ImportHarness.Expand(session, row0);

        var apiKey = expandedRow.Children.Single(c => c.Name == "['apiKey']");
        Assert.True(apiKey.IsSensitive);
        Assert.True(apiKey.Display.IsMasked);
        Assert.DoesNotContain("sk-live-123", apiKey.Display.Text);
    }

    private int CountDevices()
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from devices";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
