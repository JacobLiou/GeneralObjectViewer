using System.Globalization;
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

/// <summary>
/// A path the caller wants to observe; owned by the host, not the service.
/// <paramref name="Threshold"/>/<paramref name="AlertBelow"/> configure an
/// optional numeric alert: the entry is flagged when the current value goes
/// above (default) or below the threshold. Thresholds are metadata only.
/// </summary>
public sealed record WatchTarget(
    string StablePath,
    string DisplayPath,
    string Name,
    double? Threshold = null,
    bool AlertBelow = false);

/// <summary>One timestamped observation; values are masked display text only.</summary>
public sealed record WatchSample(DateTimeOffset TimestampUtc, string Value);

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
    string? InvalidReason,
    int ChangeCount = 0,
    DateTimeOffset? LastChangedUtc = null,
    string? ThresholdSpec = null,
    bool IsAlert = false,
    string? AlertText = null);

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
    /// <summary>Max samples kept per target in <see cref="GetHistory"/>; oldest drop first.</summary>
    public const int HistoryCapacity = 200;

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _lastValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _changeCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastChangedUtc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<WatchSample>> _history = new(StringComparer.Ordinal);

    /// <summary>
    /// Resolves every target and compares with the previous refresh. Never throws:
    /// resolution failures become Invalid entries with a user-presentable reason.
    /// </summary>
    public IReadOnlyList<WatchEntry> Refresh(IReadOnlyList<WatchTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        lock (_gate)
        {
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

                var now = DateTimeOffset.UtcNow;
                if (changed)
                {
                    _changeCounts[target.StablePath] = _changeCounts.TryGetValue(target.StablePath, out var count) ? count + 1 : 1;
                    _lastChangedUtc[target.StablePath] = now;
                }
                RecordSample(target.StablePath, new WatchSample(now, value));

                var (isAlert, alertText) = EvaluateAlert(target, value);

                entries.Add(new WatchEntry(
                    target.StablePath,
                    target.DisplayPath,
                    target.Name,
                    resolution.TypeName ?? string.Empty,
                    value,
                    resolution.IsSensitive,
                    changed ? WatchStatus.Changed : WatchStatus.Stable,
                    InvalidReason: null,
                    ChangeCount: _changeCounts.TryGetValue(target.StablePath, out var changes) ? changes : 0,
                    LastChangedUtc: _lastChangedUtc.TryGetValue(target.StablePath, out var at) ? at : null,
                    ThresholdSpec: FormatThresholdSpec(target.Threshold, target.AlertBelow),
                    IsAlert: isAlert,
                    AlertText: alertText));
            }

            return entries;
        }
    }

    /// <summary>
    /// Timestamped samples recorded by this service for a target, oldest first
    /// (max <see cref="HistoryCapacity"/>). Feeds trend views; masked text only.
    /// </summary>
    public IReadOnlyList<WatchSample> GetHistory(string stablePath)
    {
        lock (_gate)
        {
            return _history.TryGetValue(stablePath, out var samples) ? samples.ToArray() : [];
        }
    }

    /// <summary>
    /// Parses a threshold spec like "&gt;100" or "&lt;50" (no prefix means "&gt;").
    /// Empty/null disables alerting (<paramref name="threshold"/> = null).
    /// </summary>
    public static bool TryParseThresholdSpec(string? spec, out double? threshold, out bool alertBelow)
    {
        threshold = null;
        alertBelow = false;
        var text = spec?.Trim();
        if (string.IsNullOrEmpty(text))
            return true;

        if (text[0] is '>' or '<')
        {
            alertBelow = text[0] == '<';
            text = text[1..].Trim();
        }

        if (!TryParseNumber(text, out var value))
            return false;

        threshold = value;
        return true;
    }

    /// <summary>Echo string for a configured threshold, e.g. "&gt;100"; null when unset.</summary>
    public static string? FormatThresholdSpec(double? threshold, bool alertBelow)
        => threshold is { } t ? $"{(alertBelow ? "<" : ">")}{t:g}" : null;

    /// <summary>Masked/sensitive values never parse, so alerts can only fire on visible numerics.</summary>
    private static (bool IsAlert, string? AlertText) EvaluateAlert(WatchTarget target, string value)
    {
        if (target.Threshold is not { } threshold || !TryParseNumber(value, out var current))
            return (false, null);

        var breached = target.AlertBelow ? current < threshold : current > threshold;
        return breached
            ? (true, $"当前 {current:g} {(target.AlertBelow ? "<" : ">")} 阈值 {threshold:g}")
            : (false, null);
    }

    private static bool TryParseNumber(string text, out double value)
        => double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value)
            || double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value);

    private void RecordSample(string stablePath, WatchSample sample)
    {
        if (!_history.TryGetValue(stablePath, out var samples))
            _history[stablePath] = samples = [];
        if (samples.Count >= HistoryCapacity)
            samples.RemoveAt(0);
        samples.Add(sample);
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
            InvalidReason: reason,
            ThresholdSpec: FormatThresholdSpec(target.Threshold, target.AlertBelow));
}
