using ObjectViewer.Core.Adapters;
using ObjectViewer.Core.Formatting;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Metadata;

namespace ObjectViewer.Core.Paths;

public enum ObjectPathResolutionStatus
{
    /// <summary>The path resolved; the formatted value is safe to display.</summary>
    Resolved,

    /// <summary>The path no longer matches the live object graph; InvalidReason explains why.</summary>
    Invalid,
}

/// <summary>
/// Result of resolving a path against the live object graph. Deliberately carries
/// no raw object reference: consumers get display-ready text only, and sensitive
/// targets come back masked (NFR-023). RawValue never leaves the Core boundary.
/// </summary>
public sealed record PathResolutionResult(
    ObjectPathResolutionStatus Status,
    string? TypeName,
    string? FormattedValue,
    bool IsSensitive,
    bool IsError,
    string? InvalidReason)
{
    public static PathResolutionResult Invalid(string reason)
        => new(ObjectPathResolutionStatus.Invalid, null, null, IsSensitive: false, IsError: false, InvalidReason: reason);
}

/// <summary>
/// Resolves an <see cref="ObjectPath"/> (or a stable-path string) against the live
/// object graph of a session: the read primitive behind Watch, diff navigation and
/// recording (PRD FR-071/074). Resolution reuses the session's member policy,
/// sensitive masking and adapter description, so what a path resolves to is exactly
/// what the tree shows. Every failure is reported with a user-presentable reason —
/// never an exception.
/// </summary>
public static class ObjectPathResolver
{
    private const string StableRootPrefix = "ovp1:/root";
    private static readonly string[] StableSegmentPrefixes = ["/member:", "/index:", "/dkey:", "/syn:"];

    /// <summary>
    /// Walks the live object graph from the session root along the path segments.
    /// Members resolve through the same policy-filtered metadata the tree uses;
    /// index and dictionary segments resolve with the same adapters' semantics.
    /// </summary>
    public static PathResolutionResult Resolve(InspectionSession session, ObjectPath path)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(path);

        var root = session.Root;
        if (session.IsDisposed || root is null)
            return PathResolutionResult.Invalid("会话不可用或已释放");

        var current = root.RawValue;
        var currentType = root.DeclaredType;
        var isSensitive = false;

        foreach (var segment in path.Segments)
        {
            if (current is null)
                return PathResolutionResult.Invalid("路径上一级的值为 null,无法继续解析");

            switch (segment)
            {
                case MemberSegment member:
                    var accessor = TypeMetadataCache.Shared.Get(current.GetType())
                        .Members.FirstOrDefault(m => string.Equals(m.Name, member.Name, StringComparison.Ordinal));
                    if (accessor is null)
                        return PathResolutionResult.Invalid($"成员 {member.Name} 不存在或不可见");

                    isSensitive = session.SensitivePolicy.IsSensitive(accessor.MemberInfo);
                    if (isSensitive)
                        return Describe(session, null, accessor.ValueType, isSensitive: true);

                    var (value, error) = MemberReader.Read(accessor, current, session);
                    if (error is not null)
                        return PathResolutionResult.Invalid($"读取 {member.Name} 失败: {NodeError.Unwrap(error).Message}");

                    current = value;
                    currentType = accessor.ValueType;
                    break;

                case IndexSegment index:
                    if (current is string)
                        return PathResolutionResult.Invalid("字符串不支持索引路径");
                    if (current is Array { Rank: > 1 } multidim)
                    {
                        if (index.Indices.Count != multidim.Rank)
                            return PathResolutionResult.Invalid($"索引维度不匹配(需要 {multidim.Rank} 个)");
                        var indices = index.Indices.ToArray();
                        for (var d = 0; d < indices.Length; d++)
                        {
                            if (indices[d] < 0 || indices[d] >= multidim.GetLength(d))
                                return PathResolutionResult.Invalid($"索引 [{string.Join(",", indices)}] 超出数组范围");
                        }
                        current = multidim.GetValue(indices);
                        currentType = multidim.GetType().GetElementType();
                        isSensitive = false;
                    }
                    else if (current is System.Collections.IList list)
                    {
                        if (index.Indices.Count != 1)
                            return PathResolutionResult.Invalid("多维索引仅支持多维数组");
                        var i = index.Indices[0];
                        if (i < 0 || i >= list.Count)
                            return PathResolutionResult.Invalid($"索引 {i} 超出范围(元素数量 = {list.Count})");
                        current = list[i];
                        currentType = current?.GetType();
                        isSensitive = false;
                    }
                    else
                    {
                        return PathResolutionResult.Invalid("当前值不是可索引的集合");
                    }
                    break;

                case DictionaryKeySegment key:
                    var entry = TryMatchDictionaryEntry(session, current, key.EncodedKey);
                    if (entry is null)
                        return PathResolutionResult.Invalid($"字典中不存在键 '{key.EncodedKey}'(可能已移除或超出枚举上限)");
                    if (entry.Value.IsSensitive)
                        return Describe(session, null, typeof(object), isSensitive: true);
                    current = entry.Value.Value;
                    currentType = current?.GetType();
                    isSensitive = false;
                    break;

                default:
                    return PathResolutionResult.Invalid("不支持的分段类型");
            }
        }

        return Describe(session, current, currentType, isSensitive);
    }

    /// <summary>
    /// Parses a versioned stable path (<c>ovp1:/root/member:X/index:12/…</c>) back into
    /// an <see cref="ObjectPath"/>. Limitation: segment boundaries are found by the next
    /// known prefix, so a dictionary key that literally contains <c>/member:</c> (or the
    /// other prefixes) cannot round-trip — parse fails safely rather than mis-resolving.
    /// </summary>
    public static bool TryParseStablePath(string? stablePath, out ObjectPath path)
    {
        path = ObjectPath.RootPath;
        if (string.IsNullOrEmpty(stablePath))
            return false;

        if (!stablePath.StartsWith(StableRootPrefix, StringComparison.Ordinal))
            return false;

        var rest = stablePath[StableRootPrefix.Length..];
        if (rest.Length == 0)
            return true;
        if (rest[0] != '/')
            return false;

        var segments = new List<ObjectPathSegment>();
        var position = 0;
        while (position < rest.Length)
        {
            var prefixIndex = -1;
            var prefixStart = -1;
            for (var p = 0; p < StableSegmentPrefixes.Length; p++)
            {
                var found = rest.IndexOf(StableSegmentPrefixes[p], position, StringComparison.Ordinal);
                if (found >= 0 && (prefixStart < 0 || found < prefixStart))
                {
                    prefixStart = found;
                    prefixIndex = p;
                }
            }

            if (prefixStart < 0 || prefixStart != position)
                return false; // malformed: expected a known segment prefix here

            var contentStart = prefixStart + StableSegmentPrefixes[prefixIndex].Length;
            var nextStart = rest.Length;
            for (var p = 0; p < StableSegmentPrefixes.Length; p++)
            {
                var next = rest.IndexOf(StableSegmentPrefixes[p], contentStart, StringComparison.Ordinal);
                if (next >= 0 && next < nextStart)
                    nextStart = next;
            }
            var content = rest[contentStart..nextStart];
            if (content.Length == 0)
                return false;

            var segment = prefixIndex switch
            {
                0 => new MemberSegment(content),
                1 => ParseIndexSegment(content),
                2 => (ObjectPathSegment)new DictionaryKeySegment(content),
                _ => ParseSyntheticSegment(content),
            };
            if (segment is null)
                return false;
            segments.Add(segment);

            position = nextStart;
        }

        path = new ObjectPath(segments);
        return true;
    }

    private static ObjectPathSegment? ParseIndexSegment(string content)
    {
        var parts = content.Split(',');
        var indices = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out indices[i]))
                return null;
        }
        return new IndexSegment(indices);
    }

    private static ObjectPathSegment? ParseSyntheticSegment(string content)
    {
        var separator = content.IndexOf(':');
        if (separator <= 0 || separator == content.Length - 1)
            return null;
        return new SyntheticSegment(content[..separator], content[(separator + 1)..]);
    }

    /// <summary>Matches an escaped key by re-materializing entries with the adapter's exact encoding rules.</summary>
    private static (object? Value, bool IsSensitive)? TryMatchDictionaryEntry(
        InspectionSession session, object dictionary, string encodedKey)
    {
        try
        {
            var state = DictionaryAdapter.MaterializeEntries(dictionary, session.Options.MaximumEnumerableItems);
            foreach (var entry in state.Entries)
            {
                if (string.Equals(entry.EscapedKey, encodedKey, StringComparison.Ordinal))
                    return (entry.Value, session.SensitivePolicy.IsSensitive(entry.KeyText));
            }
            return null;
        }
        catch
        {
            return null; // a throwing dictionary enumerator is an unresolvable path, not a crash
        }
    }

    private static PathResolutionResult Describe(
        InspectionSession session, object? value, Type? declaredType, bool isSensitive)
    {
        if (isSensitive)
        {
            return new PathResolutionResult(
                ObjectPathResolutionStatus.Resolved,
                TypeNames.Get(declaredType),
                ValueDisplay.MaskedText,
                IsSensitive: true,
                IsError: false,
                InvalidReason: null);
        }

        if (value is null)
        {
            return new PathResolutionResult(
                ObjectPathResolutionStatus.Resolved,
                TypeNames.Get(declaredType),
                "null",
                IsSensitive: false,
                IsError: false,
                InvalidReason: null);
        }

        try
        {
            var context = new ObjectAdapterContext(value, declaredType, SourceMember: null);
            var adapter = session.Adapters.Resolve(context, session);
            var descriptor = adapter.Describe(context, session);
            return new PathResolutionResult(
                ObjectPathResolutionStatus.Resolved,
                descriptor.Display.TypeText,
                descriptor.Display.Text,
                IsSensitive: descriptor.Display.IsMasked,
                IsError: false,
                InvalidReason: null);
        }
        catch
        {
            var typeText = TypeNames.Get(value.GetType());
            return new PathResolutionResult(
                ObjectPathResolutionStatus.Resolved,
                typeText,
                "{" + typeText + "}",
                IsSensitive: false,
                IsError: true,
                InvalidReason: "描述值时失败");
        }
    }
}
