using System.IO;
using Microsoft.Data.Sqlite;

namespace ObjectViewer.Demo;

/// <summary>
/// Builds a small seeded SQLite database under LocalAppData for the query-import demo.
/// Includes sensitive-looking columns (apiKey / connectionString) to show that imported
/// data passes through the same masking rules (FR-145).
/// </summary>
internal static class DemoDatabase
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ObjectViewer", "demo.db");

    public static string EnsureCreated()
    {
        var path = DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
            return path;

        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE devices (
                    id INTEGER PRIMARY KEY,
                    name TEXT NOT NULL,
                    status TEXT NOT NULL,
                    temperature REAL,
                    apiKey TEXT,
                    connectionString TEXT,
                    lastSeenUtc TEXT
                );
                INSERT INTO devices (name, status, temperature, apiKey, connectionString, lastSeenUtc) VALUES
                    ('gripper-01', 'Running', 42.5, 'sk-live-9f3a', 'Server=plc-01;Uid=sa;Pwd=demo', '2026-12-08T09:12:44Z'),
                    ('scanner-02', 'Running', -3.25, 'sk-live-77be', NULL, '2026-12-08T09:13:02Z'),
                    ('camera-03', 'Idle', NULL, NULL, NULL, '2026-12-07T22:01:10Z'),
                    ('conveyor-04', 'Faulted', 88.1, 'sk-live-zz09', 'Server=plc-04;Uid=sa;Pwd=demo', '2026-12-08T08:55:31Z'),
                    ('scale-05', 'Running', 12.0, NULL, NULL, '2026-12-08T09:14:20Z'),
                    ('arm-06', 'Maintenance', 31.7, 'sk-live-1c2d', NULL, NULL);
                CREATE TABLE metrics (
                    id INTEGER PRIMARY KEY,
                    deviceId INTEGER NOT NULL REFERENCES devices(id),
                    metric TEXT NOT NULL,
                    value REAL,
                    sampledAtUtc TEXT
                );
                CREATE TABLE notes (
                    id INTEGER PRIMARY KEY,
                    deviceId INTEGER NOT NULL REFERENCES devices(id),
                    author TEXT,
                    note TEXT
                );
                INSERT INTO notes (deviceId, author, note) VALUES
                    (4, 'field.eng', 'Bearing overheats under load; watch temperature.'),
                    (4, 'support', 'Ticket #4187 escalated.'),
                    (6, 'field.eng', 'Awaiting spare actuator.');
                """;
            command.ExecuteNonQuery();
        }

        // Enough metric rows to demo collection paging (100/page).
        using (var insert = connection.CreateCommand())
        {
            var values = new List<string>();
            var random = new Random(42);
            for (var i = 0; i < 240; i++)
            {
                var deviceId = 1 + random.Next(6);
                var metric = i % 3 == 0 ? "temperature" : i % 3 == 1 ? "vibration" : "throughput";
                var value = Math.Round(random.NextDouble() * 100, 2);
                values.Add($"({deviceId}, '{metric}', {value}, '2026-12-0{1 + i % 8}T{10 + i % 12}:{i % 60:D2}:00Z')");
            }
            insert.CommandText = "INSERT INTO metrics (deviceId, metric, value, sampledAtUtc) VALUES "
                + string.Join(", ", values);
            insert.ExecuteNonQuery();
        }

        return path;
    }
}
