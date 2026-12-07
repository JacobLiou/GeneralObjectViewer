using System.Text.Encodings.Web;
using System.Text.Json;

namespace ObjectViewer.Core.Snapshots;

/// <summary>
/// JSON persistence for snapshots (FR-115). Snapshots are already display-only,
/// masked-safe data (PRD FR-111/114), so the serialized form carries no raw values
/// by construction — persisting it can never bypass the masking pipeline (NFR-023).
/// </summary>
public static class SnapshotJson
{
    private static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        // Snapshot text is pre-masked display data, not raw user input.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Suggested file extension for persisted snapshots.</summary>
    public const string FileExtension = ".ovsnap";

    public static string Serialize(ObjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, Options);
    }

    /// <summary>Returns null (never throws) when the payload is not a valid snapshot.</summary>
    public static ObjectSnapshot? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<ObjectSnapshot>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task SaveAsync(ObjectSnapshot snapshot, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(stream);
        await JsonSerializer.SerializeAsync(stream, snapshot, Options).ConfigureAwait(false);
    }

    public static async Task<ObjectSnapshot?> LoadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            return await JsonSerializer.DeserializeAsync<ObjectSnapshot>(stream, Options).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
