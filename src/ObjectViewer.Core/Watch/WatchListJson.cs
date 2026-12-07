using System.Text.Encodings.Web;
using System.Text.Json;

namespace ObjectViewer.Core.Watch;

/// <summary>
/// JSON persistence for watch target lists. Targets are stable paths plus
/// display metadata only — no observed values are ever stored, so the file is
/// mask-safe by construction (NFR-023).
/// </summary>
public static class WatchListJson
{
    private static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Suggested file extension for persisted watch lists.</summary>
    public const string FileExtension = ".ovwatch";

    public static string Serialize(IReadOnlyList<WatchTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return JsonSerializer.Serialize(targets, Options);
    }

    /// <summary>
    /// Returns null (never throws) when the payload is not a valid watch list;
    /// entries without a stable path are skipped.
    /// </summary>
    public static IReadOnlyList<WatchTarget>? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<List<WatchTarget>>(json, Options)
                ?.Where(t => !string.IsNullOrWhiteSpace(t.StablePath))
                .ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
