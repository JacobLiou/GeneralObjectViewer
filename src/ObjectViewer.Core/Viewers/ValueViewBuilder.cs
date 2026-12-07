using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;
using ObjectViewer.Core.Graph;
using ObjectViewer.Core.Metadata;
using ObjectViewer.Core.Paths;

namespace ObjectViewer.Core.Viewers;

/// <summary>
/// Builds <see cref="ValueView"/> content for a node inside Core. Raw values stay on
/// this side of the boundary: sensitive nodes only ever produce masked display text,
/// so the viewer can never leak unmasked content to the UI (NFR-023).
/// </summary>
public static class ValueViewBuilder
{
    /// <summary>Max bytes rendered in the hex dump; the tail is summarized.</summary>
    public const int MaxHexBytes = 64 * 1024;

    /// <summary>Max image bytes offered for preview.</summary>
    public const int MaxImageBytes = 32 * 1024 * 1024;

    /// <summary>
    /// Returns a viewer for any value node; null for structural nodes (LoadMore etc.).
    /// Custom <paramref name="providers"/> are consulted first (priority order,
    /// per-call exception isolation); sensitive nodes never reach providers (NFR-023).
    /// </summary>
    public static ValueView? Build(ObjectNode node, IReadOnlyList<IValueViewProvider>? providers = null)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (node.Kind is ObjectNodeKind.LoadMore or ObjectNodeKind.Truncated or ObjectNodeKind.Loading)
            return null;

        if (!node.IsSensitive && providers is { Count: > 0 })
        {
            foreach (var provider in providers
                .OrderByDescending(p => p.Priority)
                .ThenBy(p => p.Name, StringComparer.Ordinal))
            {
                try
                {
                    if (provider.TryCreateView(node) is { } view)
                        return view;
                }
                catch
                {
                    // A failing provider must not break the viewer; try the next one.
                }
            }
        }

        var title = node.Path.ToDisplayPath();
        if (node.IsSensitive)
            return new ValueView(ValueViewKind.Text, title, $"此成员已标记敏感,仅显示掩码值:{node.Display.Text}", null, null, null);

        return node.RawValue switch
        {
            byte[] bytes => BuildBytes(bytes, title),
            string text => BuildText(text, node, title),
            Enum enumValue => BuildEnum(enumValue, title),
            Exception exception => BuildException(exception, title),
            Task task => BuildTask(task, title),
            CancellationToken token => BuildToken(token, title),
            _ => BuildGeneric(node, title),
        };
    }

    // ---------- byte[] ----------

    private static ValueView BuildBytes(byte[] bytes, string title)
    {
        if (bytes.Length <= MaxImageBytes && SniffImageFormat(bytes))
            return new ValueView(ValueViewKind.Image, $"{title} — {bytes.Length:N0} 字节", null, null, null, bytes);

        return new ValueView(
            ValueViewKind.Hex,
            $"{title} — {bytes.Length:N0} 字节",
            BuildHexDump(bytes),
            null, null, null);
    }

    private static bool SniffImageFormat(byte[] bytes)
        => bytes.Length >= 4
            && ((bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)       // PNG
                || (bytes[0] == 0xFF && bytes[1] == 0xD8)                                          // JPEG
                || (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)                      // GIF
                || (bytes[0] == 0x42 && bytes[1] == 0x4D)                                          // BMP
                || (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00)  // ICO
                || (bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                    && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)));                               // WebP

    private static string BuildHexDump(byte[] bytes)
    {
        var shown = Math.Min(bytes.Length, MaxHexBytes);
        var sb = new StringBuilder((shown / 16 + 1) * 78);
        for (var offset = 0; offset < shown; offset += 16)
        {
            sb.Append(offset.ToString("X8")).Append("  ");
            var count = Math.Min(16, shown - offset);
            for (var i = 0; i < 16; i++)
                sb.Append(i < count ? bytes[offset + i].ToString("X2") + " " : "   ");
            sb.Append(" |");
            for (var i = 0; i < count; i++)
            {
                var b = bytes[offset + i];
                sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            }
            sb.Append('|').AppendLine();
        }

        if (shown < bytes.Length)
            sb.Append($"… 已截断,仅显示前 {shown:N0} / {bytes.Length:N0} 字节").AppendLine();
        return sb.ToString();
    }

    // ---------- string ----------

    private static ValueView BuildText(string text, ObjectNode node, string title)
    {
        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
        {
            if (TryFormatJson(text, out var json))
                return new ValueView(ValueViewKind.Json, title, json, null, null, null);
        }
        else if (trimmed.Length > 0 && trimmed[0] == '<' && TryFormatXml(text, out var xml))
        {
            return new ValueView(ValueViewKind.Xml, title, xml, null, null, null);
        }

        return new ValueView(ValueViewKind.Text, title, text, MetadataFields(node), null, null);
    }

    private static bool TryFormatJson(string text, out string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            json = JsonSerializer.Serialize(doc, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            return true;
        }
        catch (JsonException)
        {
            json = string.Empty;
            return false;
        }
    }

    private static bool TryFormatXml(string text, out string xml)
    {
        try
        {
            xml = XDocument.Parse(text).ToString();
            return true;
        }
        catch (System.Xml.XmlException)
        {
            xml = string.Empty;
            return false;
        }
    }

    // ---------- enum / exception / task / token ----------

    private static ValueView BuildEnum(Enum value, string title)
    {
        var type = value.GetType();
        var members = Enum.GetValues(type)
            .Cast<object>()
            .Select(m => new EnumMemberView(
                m.ToString()!,
                m is ulong ul ? unchecked((long)ul) : Convert.ToInt64(m, System.Globalization.CultureInfo.InvariantCulture),
                Equals(m, value)))
            .ToArray();

        var flags = type.IsDefined(typeof(FlagsAttribute), inherit: false) ? " · Flags" : string.Empty;
        return new ValueView(ValueViewKind.Enum, $"{title}{flags}", null, null, members, null);
    }

    private static ValueView BuildException(Exception exception, string title)
    {
        var fields = new List<ValueViewField>
        {
            new("类型", exception.GetType().FullName ?? exception.GetType().Name),
            new("Message", exception.Message),
            new("HResult", $"0x{exception.HResult:X8}"),
        };
        if (!string.IsNullOrEmpty(exception.Source))
            fields.Add(new("Source", exception.Source));

        var chain = new List<string>();
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
            chain.Add($"{inner.GetType().Name}: {inner.Message}");
        if (chain.Count > 0)
            fields.Add(new("内部异常", string.Join(" → ", chain)));

        return new ValueView(
            ValueViewKind.Exception,
            title,
            exception.StackTrace ?? "(无堆栈信息)",
            fields, null, null);
    }

    private static ValueView BuildTask(Task task, string title)
    {
        var fields = new List<ValueViewField>
        {
            new("Status", task.Status.ToString()),
            new("IsCompleted", task.IsCompleted.ToString()),
            new("IsCompletedSuccessfully", task.IsCompletedSuccessfully.ToString()),
            new("IsFaulted", task.IsFaulted.ToString()),
            new("IsCanceled", task.IsCanceled.ToString()),
            new("Id", task.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (task.Exception is { } error)
            fields.Add(new("Exception", error.GetBaseException().Message));
        if (task.AsyncState is not null)
            fields.Add(new("AsyncState", task.AsyncState.ToString() ?? string.Empty));

        return new ValueView(ValueViewKind.Task, title, null, fields, null, null);
    }

    private static ValueView BuildToken(CancellationToken token, string title)
        => new(
            ValueViewKind.CancellationToken,
            title,
            null,
            [
                new("CanBeCanceled", token.CanBeCanceled.ToString()),
                new("IsCancellationRequested", token.IsCancellationRequested.ToString()),
            ],
            null, null);

    // ---------- generic fallback ----------

    private static ValueView BuildGeneric(ObjectNode node, string title)
        => new(ValueViewKind.Text, title, node.Display.Text, MetadataFields(node), null, null);

    private static IReadOnlyList<ValueViewField> MetadataFields(ObjectNode node)
    {
        var fields = new List<ValueViewField>
        {
            new("运行时类型", TypeNames.Get(node.RuntimeType)),
            new("声明类型", TypeNames.Get(node.DeclaredType)),
            new("Kind", node.Kind.ToString()),
            new("稳定路径", node.Path.ToStablePath()),
            new("可编辑", node.CanEdit ? "是" : $"否{(node.EditBlockedReason is null ? string.Empty : $"({node.EditBlockedReason})")}"),
        };
        if (node.Error is not null)
            fields.Add(new("错误", node.Error.Message));

        var stats = node.Stats;
        if (stats.ReadCount > 0 || stats.RefreshCount > 0 || stats.LastChildrenLoadCount > 0)
        {
            fields.Add(new("统计", $"刷新 {stats.RefreshCount} · 变化 {stats.ChangeCount} · 错误 {stats.ErrorCount}"));
            if (stats.ReadCount > 0)
                fields.Add(new("读取耗时", $"平均 {stats.AverageReadMs:F2}ms · 最大 {stats.MaxReadMs:F2}ms · 最近 {stats.LastReadMs:F2}ms (×{stats.ReadCount})"));
            if (stats.LastChildrenLoadCount > 0)
                fields.Add(new("子级加载", $"{stats.LastChildrenLoadMs:F1}ms / {stats.LastChildrenLoadCount} 项"));
        }
        return fields;
    }
}
