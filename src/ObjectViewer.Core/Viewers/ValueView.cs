using ObjectViewer.Core.Graph;

namespace ObjectViewer.Core.Viewers;

/// <summary>
/// Host/plugin-supplied custom value view (TODO 2.0 §2). Providers are consulted
/// before the built-in views in descending <see cref="Priority"/> order; a
/// returning null means "not mine, try next". The builder never calls providers
/// for sensitive nodes, so a renderer cannot bypass the mask boundary (NFR-023).
/// Providers produce <see cref="ValueView"/> content — the host renders it
/// generically (text/fields/enum rows); custom control-level UI is out of scope.
/// </summary>
public interface IValueViewProvider
{
    int Priority { get; }

    string Name { get; }

    /// <summary>Returns a view for the node, or null to defer to the next provider / built-in.</summary>
    ValueView? TryCreateView(ObjectNode node);
}

/// <summary>Which specialized view a <see cref="ValueView"/> represents.</summary>
public enum ValueViewKind
{
    /// <summary>Fallback: full display text plus node metadata.</summary>
    Text,

    /// <summary>String content parsed and re-indented as JSON.</summary>
    Json,

    /// <summary>String content parsed and re-indented as XML.</summary>
    Xml,

    /// <summary>byte[] rendered as a classic offset/hex/ascii dump.</summary>
    Hex,

    /// <summary>byte[] whose magic bytes identify a loadable image format.</summary>
    Image,

    /// <summary>Enum value: all declared members with the current one marked.</summary>
    Enum,

    /// <summary>Exception instance: metadata fields plus the stack trace in Body.</summary>
    Exception,

    /// <summary>System.Threading.Tasks.Task status fields.</summary>
    Task,

    /// <summary>CancellationToken state fields.</summary>
    CancellationToken,
}

/// <summary>A name/value row in a fields view (exception, task, generic metadata).</summary>
public sealed record ValueViewField(string Name, string Value);

/// <summary>One enum member row; <see cref="IsCurrent"/> marks the node's value.</summary>
public sealed record EnumMemberView(string Name, long Value, bool IsCurrent);

/// <summary>
/// Display-ready content for the value viewer. Produced entirely inside Core so the
/// masking boundary is enforced by construction: sensitive nodes get a masked-text
/// view and their raw content is never released (NFR-023).
/// </summary>
public sealed record ValueView(
    ValueViewKind Kind,
    /// <summary>Member display path, shown in the viewer title bar.</summary>
    string Title,
    /// <summary>Preformatted body text (text/json/xml/hex dump/stack trace); null when unused.</summary>
    string? Body,
    /// <summary>Key/value metadata rows; null when unused.</summary>
    IReadOnlyList<ValueViewField>? Fields,
    /// <summary>Enum member rows; non-null only for <see cref="ValueViewKind.Enum"/>.</summary>
    IReadOnlyList<EnumMemberView>? EnumMembers,
    /// <summary>Raw image bytes for the host to decode; non-null only for <see cref="ValueViewKind.Image"/>.</summary>
    byte[]? ImageBytes)
{
    public bool ShowsBody => Body is not null;

    public bool ShowsFields => Fields is { Count: > 0 };

    public bool ShowsEnumMembers => EnumMembers is not null;

    public bool ShowsImage => ImageBytes is not null;

    public string KindLabel => Kind switch
    {
        ValueViewKind.Json => "JSON",
        ValueViewKind.Xml => "XML",
        ValueViewKind.Hex => "Hex",
        ValueViewKind.Image => "图片",
        ValueViewKind.Enum => "枚举",
        ValueViewKind.Exception => "异常",
        ValueViewKind.Task => "Task",
        ValueViewKind.CancellationToken => "CancellationToken",
        _ => "文本",
    };
}
