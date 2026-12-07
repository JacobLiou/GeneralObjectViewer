using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Paths;

namespace ObjectViewer.Core.Watch;

public enum WatchStatus
{
    /// <summary>Resolved and unchanged since the previous refresh of this service.</summary>
    Stable,

    /// <summary>Resolved, but the value differs from the previous refresh.</summary>
    Changed,

    /// <summary>The path no longer resolves against the live object graph.</summary>
    Invalid,
}

/// <summary>A path the caller wants to observe; owned by the host, not the service.</summary>
public sealed record WatchTarget(string StablePath, string DisplayPath, string Name);

/// <summary>
/// One observed value after a refresh. Values are display text only — sensitive
/// targets carry their mask, never the raw value (NFR-023).
/// </summary>
public sealed record WatchEntry(
    string StablePath,
    string DisplayPath,
    string Name,
    string TypeName,
    string? Value,
    bool IsSensitive,
    WatchStatus Status,
    string? InvalidReason);

/// <summary>
/// Watch list evaluation for one session (PRD FR-074: stable paths survive refresh).
/// The host owns the target list (entries persist across sessions as Invalid until
/// they resolve again); this service owns the previous-values baseline, so "Changed"
/// means "changed since the previous refresh in the same session". Every refresh
/// resolves through <see cref="ObjectPathResolver"/>, i.e. the same member policy,
/// masking and formatting the tree shows (FR-071).
/// </summary>
public sealed class WatchService(InspectionSession session)
{
    private readonly Dictionary<string, string> _lastValues = new(StringComparer.Ordinal);

    /// <summary>
    /// Resolves every target and compares with the previous refresh. Never throws:
    /// resolution failures become Invalid entries with a user-presentable reason.
    /// </summary>
    public IReadOnlyList<WatchEntry> Refresh(IReadOnlyList<WatchTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var entries = new List<WatchEntry>(targets.Count);
        foreach (var target in targets)
        {
            if (!ObjectPathResolver.TryParseStablePath(target.StablePath, out var path))
            {
                entries.Add(Invalid(target, "稳定路径格式无法解析"));
                continue;
            }

            var resolution = ObjectPathResolver.Resolve(session, path);
            if (resolution.Status == ObjectPathResolutionStatus.Invalid)
            {
                entries.Add(Invalid(target, resolution.InvalidReason ?? "路径已失效"));
                continue;
            }

            var value = resolution.FormattedValue ?? "null";
            var changed = _lastValues.TryGetValue(target.StablePath, out var last)
                && !string.Equals(last, value, StringComparison.Ordinal);
            _lastValues[target.StablePath] = value;

            entries.Add(new WatchEntry(
                target.StablePath,
                target.DisplayPath,
                target.Name,
                resolution.TypeName ?? string.Empty,
                value,
                resolution.IsSensitive,
                changed ? WatchStatus.Changed : WatchStatus.Stable,
                InvalidReason: null));
        }

        return entries;
    }

    private static WatchEntry Invalid(WatchTarget target, string reason)
        => new(
            target.StablePath,
            target.DisplayPath,
            target.Name,
            TypeName: string.Empty,
            Value: null,
            IsSensitive: false,
            WatchStatus.Invalid,
            InvalidReason: reason);
}
